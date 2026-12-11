Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.Text

Namespace Global.RfAnalyzer.Protocol
    ''' <summary>
    ''' Pure helpers for version 1 of the RF Analyzer serial protocol.
    ''' </summary>
    Public NotInheritable Class RfProtocolV1
        Private Sub New()
        End Sub

        Public Const ProtocolVersion As Integer = 1
        Public Const Header1 As Byte = &HFF
        Public Const Header2 As Byte = &H55
        Public Const HeaderLength As Integer = 2
        Public Const TransmitFrameLength As Integer = 7
        Public Const ReceiveFrameLength As Integer = 13
        Public Const CodeByteLength As Integer = 3
        Public Const CodeOffset As Integer = 2
        Public Const TransmitPulseLengthOffset As Integer = 5
        Public Const TransmitRepetitionsOffset As Integer = 6
        Public Const ReceiveFrameDurationOffset As Integer = 5
        Public Const ReceiveTimeBetweenSignalsOffset As Integer = 9
        Public Const DefaultBaudRate As Integer = 250000
        Public Const DefaultPulseLengthMilliseconds As Integer = 32
        Public Const DefaultRepetitions As Integer = 10
        Public Const MaximumRepetitions As Integer = 255
        Public Const MaximumCode24 As UInteger = &HFFFFFFUI

        ' Firmware with CapabilityFreeTiming accepts any value in this range;
        ' older firmware only accepted 16/32/48/64.
        Public Const MinimumFrameMilliseconds As Integer = 10
        Public Const MaximumFrameMilliseconds As Integer = 100

        ' Device-to-host frames that are not RF reports start with the device
        ' id "RFA" in the code position. Byte 12 of the device-info frame is a
        ' capability bit mask.
        Public Const DeviceIdHi As Byte = &H52
        Public Const DeviceIdMi As Byte = &H46
        Public Const DeviceIdLo As Byte = &H41
        Public Const TransmitAckMarker1 As Byte = &H54 ' "T"
        Public Const TransmitAckMarker2 As Byte = &H58 ' "X"
        Public Const CapabilityRfReceiveTransmit As Byte = &H1
        Public Const CapabilityTransmitAck As Byte = &H2
        Public Const CapabilityFreeTiming As Byte = &H4
        ' Firmware 1.4+: RF reception runs only while the host keeps sending
        ' commands; it stops SessionTimeoutMilliseconds after the last one.
        Public Const CapabilityRxSession As Byte = &H8
        ' Native-USB firmware: accepts EnterBootloaderCommand to update itself.
        Public Const CapabilityUsbUpdate As Byte = &H10
        Public Const SessionTimeoutMilliseconds As Integer = 5000
        ' The host repeats the identity query this often while it listens.
        Public Const SessionKeepAliveMilliseconds As Integer = 2000
        Public Const TransmitStatusOk As Byte = &H0
        Public Const TransmitStatusRejected As Byte = &H1

        ' Rows are D0..D7. Column 0 is the normal UI order and column 1 is
        ' the inverted UI order. This table is the single source of truth for
        ' both encoding and decoding.
        Private Shared ReadOnly EightChannelCodeTable As Byte(,) = New Byte(,) {
            {&HC0, &H3},
            {&H3F, &HC},
            {&H3C, &HF},
            {&H33, &H30},
            {&H30, &H33},
            {&HF, &H3C},
            {&HC, &H3F},
            {&H3, &HC0}
        }

        Public Shared Function IsSupportedPulseLength(ByVal milliseconds As Integer) As Boolean
            Return milliseconds = 16 OrElse milliseconds = 32 OrElse milliseconds = 48 OrElse milliseconds = 64
        End Function

        ''' <summary>True for any frame time the current firmware accepts (presets included).</summary>
        Public Shared Function IsValidFrameMilliseconds(ByVal milliseconds As Integer) As Boolean
            Return milliseconds >= MinimumFrameMilliseconds AndAlso milliseconds <= MaximumFrameMilliseconds
        End Function

        ''' <summary>Measured frame duration rounded to whole milliseconds, as a transmit frame time.</summary>
        Public Shared Function FrameMillisecondsFromMicroseconds(ByVal microseconds As UInteger) As Integer
            Return CInt((CULng(microseconds) + 500UL) \ 1000UL)
        End Function

        ''' <summary>
        ''' Time the device spends transmitting one command: a leading sync
        ''' (a quarter of a frame) plus the repeated frames.
        ''' </summary>
        Public Shared Function EstimateTransmitMilliseconds(ByVal frameMilliseconds As Integer,
                                                            ByVal repetitions As Integer) As Integer
            If frameMilliseconds < 0 Then
                Throw New ArgumentOutOfRangeException("frameMilliseconds")
            End If
            If repetitions < 0 Then
                Throw New ArgumentOutOfRangeException("repetitions")
            End If
            Return frameMilliseconds * repetitions + (frameMilliseconds + 3) \ 4
        End Function

        ''' <summary>Readable list of the RfProtocolV1.Capability* bits.</summary>
        Public Shared Function DescribeCapabilities(ByVal capabilities As Byte) As String
            Dim names As New List(Of String)()
            If (capabilities And CapabilityRfReceiveTransmit) <> 0 Then names.Add("RF receive/transmit")
            If (capabilities And CapabilityTransmitAck) <> 0 Then names.Add("TX acknowledgement")
            If (capabilities And CapabilityFreeTiming) <> 0 Then names.Add("frame time 10-100 ms")
            If (capabilities And CapabilityRxSession) <> 0 Then names.Add("RX only while connected")
            If (capabilities And CapabilityUsbUpdate) <> 0 Then names.Add("firmware update over USB")
            Dim unknown As Integer = capabilities And Not (CapabilityRfReceiveTransmit Or CapabilityTransmitAck Or CapabilityFreeTiming Or CapabilityRxSession Or CapabilityUsbUpdate)
            If unknown <> 0 Then names.Add("unknown 0x" & unknown.ToString("X2", CultureInfo.InvariantCulture))
            If names.Count = 0 Then Return "none"
            Return String.Join(", ", names)
        End Function

        Public Shared Function BuildTransmitFrame(ByVal code24 As UInteger,
                                                  ByVal pulseLengthMilliseconds As Integer,
                                                  ByVal repetitions As Integer) As Byte()
            ValidateCode24(code24)

            If Not IsValidFrameMilliseconds(pulseLengthMilliseconds) Then
                Throw New ArgumentOutOfRangeException("pulseLengthMilliseconds", "Frame time must be between 10 and 100 milliseconds.")
            End If

            If repetitions < 1 OrElse repetitions > MaximumRepetitions Then
                Throw New ArgumentOutOfRangeException("repetitions", "Repetitions must be between 1 and 255.")
            End If

            Return New Byte() {
                Header1,
                Header2,
                CByte((code24 >> 16) And &HFFUI),
                CByte((code24 >> 8) And &HFFUI),
                CByte(code24 And &HFFUI),
                CByte(pulseLengthMilliseconds),
                CByte(repetitions)
            }
        End Function

        Public Shared Function ParseCode24(ByVal value As String) As UInteger
            Dim parsed As UInteger
            If Not TryParseCode24(value, parsed) Then
                Throw New FormatException("A 24-bit code must contain exactly six hexadecimal digits.")
            End If
            Return parsed
        End Function

        Public Shared Function TryParseCode24(ByVal value As String, ByRef code24 As UInteger) As Boolean
            code24 = 0UI
            If value Is Nothing Then
                Return False
            End If

            Dim normalized As String = NormalizeHex(value)
            If normalized.Length <> CodeByteLength * 2 Then
                Return False
            End If

            Return UInteger.TryParse(normalized,
                                     NumberStyles.AllowHexSpecifier,
                                     CultureInfo.InvariantCulture,
                                     code24)
        End Function

        Public Shared Function FormatCode24(ByVal code24 As UInteger) As String
            Return FormatCode24(code24, String.Empty)
        End Function

        Public Shared Function FormatCode24(ByVal code24 As UInteger, ByVal separator As String) As String
            ValidateCode24(code24)
            Dim compact As String = code24.ToString("X6", CultureInfo.InvariantCulture)
            If String.IsNullOrEmpty(separator) Then
                Return compact
            End If

            Return compact.Substring(0, 2) & separator &
                   compact.Substring(2, 2) & separator &
                   compact.Substring(4, 2)
        End Function

        Public Shared Function ParseHexBytes(ByVal value As String) As Byte()
            If value Is Nothing Then
                Throw New ArgumentNullException("value")
            End If

            Dim normalized As String = NormalizeHex(value)
            If normalized.Length = 0 OrElse (normalized.Length Mod 2) <> 0 Then
                Throw New FormatException("Hexadecimal byte input must contain a non-zero, even number of digits.")
            End If

            Dim result((normalized.Length \ 2) - 1) As Byte
            For index As Integer = 0 To result.Length - 1
                Dim parsed As Byte
                If Not Byte.TryParse(normalized.Substring(index * 2, 2),
                                     NumberStyles.AllowHexSpecifier,
                                     CultureInfo.InvariantCulture,
                                     parsed) Then
                    Throw New FormatException("Input contains a non-hexadecimal character.")
                End If
                result(index) = parsed
            Next
            Return result
        End Function

        Public Shared Function FormatBytes(ByVal value As Byte()) As String
            Return FormatBytes(value, " ")
        End Function

        Public Shared Function FormatBytes(ByVal value As Byte(), ByVal separator As String) As String
            If value Is Nothing Then
                Throw New ArgumentNullException("value")
            End If

            Dim builder As New StringBuilder(value.Length * 3)
            For index As Integer = 0 To value.Length - 1
                If index > 0 AndAlso Not String.IsNullOrEmpty(separator) Then
                    builder.Append(separator)
                End If
                builder.Append(value(index).ToString("X2", CultureInfo.InvariantCulture))
            Next
            Return builder.ToString()
        End Function

        Public Shared Function ParseReceiveFrame(ByVal frame As Byte()) As RxReport
            Dim report As RxReport = Nothing
            Dim errorMessage As String = Nothing
            If Not TryParseReceiveFrame(frame, report, errorMessage) Then
                Throw New FormatException(errorMessage)
            End If
            Return report
        End Function

        Public Shared Function TryParseReceiveFrame(ByVal frame As Byte(),
                                                    ByRef report As RxReport,
                                                    ByRef errorMessage As String) As Boolean
            report = Nothing
            errorMessage = Nothing

            If frame Is Nothing Then
                errorMessage = "Receive frame cannot be null."
                Return False
            End If

            If frame.Length <> ReceiveFrameLength Then
                errorMessage = "A version 1 receive frame must contain exactly 13 bytes."
                Return False
            End If

            If frame(0) <> Header1 OrElse frame(1) <> Header2 Then
                errorMessage = "Receive frame header must be FF 55."
                Return False
            End If

            Dim code24 As UInteger = (CUInt(frame(CodeOffset)) << 16) Or
                                      (CUInt(frame(CodeOffset + 1)) << 8) Or
                                      CUInt(frame(CodeOffset + 2))
            Dim frameDuration As UInteger = ReadUInt32BigEndian(frame, ReceiveFrameDurationOffset)
            Dim timeBetweenSignals As UInteger = ReadUInt32BigEndian(frame, ReceiveTimeBetweenSignalsOffset)

            Dim hasDeviceId As Boolean = frame(2) = DeviceIdHi AndAlso frame(3) = DeviceIdMi AndAlso frame(4) = DeviceIdLo
            If hasDeviceId AndAlso frame(5) = DeviceIdHi AndAlso frame(6) = DeviceIdMi AndAlso frame(7) = DeviceIdLo Then
                ' FF 55 52 46 41 52 46 41 version 00 00 00 capabilities
                report = New RxReport(RxReportKind.DeviceInfo, code24, frameDuration, timeBetweenSignals, frame,
                                      frame(8), frame(12), 0, 0, 0)
                Return True
            End If

            If hasDeviceId AndAlso frame(5) = TransmitAckMarker1 AndAlso frame(6) = TransmitAckMarker2 Then
                ' FF 55 52 46 41 54 58 frame_ms reps Hi Mi Lo status
                Dim transmittedCode As UInteger = (CUInt(frame(9)) << 16) Or (CUInt(frame(10)) << 8) Or CUInt(frame(11))
                report = New RxReport(RxReportKind.TransmitAck, transmittedCode, frameDuration, timeBetweenSignals, frame,
                                      0, 0, frame(7), frame(8), frame(12))
                Return True
            End If

            report = New RxReport(RxReportKind.RfCode, code24, frameDuration, timeBetweenSignals, frame, 0, 0, 0, 0, 0)
            Return True
        End Function

        Public Shared Function Encode8ChannelButton(ByVal buttonIndex As Integer, ByVal inverted As Boolean) As Byte
            If buttonIndex < 0 OrElse buttonIndex > 7 Then
                Throw New ArgumentOutOfRangeException("buttonIndex", "Button index must be between 0 (D0) and 7 (D7).")
            End If

            Return EightChannelCodeTable(buttonIndex, If(inverted, 1, 0))
        End Function

        Public Shared Function Decode8ChannelButton(ByVal encodedValue As Byte, ByVal inverted As Boolean) As Integer
            Dim buttonIndex As Integer
            If Not TryDecode8ChannelButton(encodedValue, inverted, buttonIndex) Then
                Throw New FormatException("The byte is not a valid 8-channel button code.")
            End If
            Return buttonIndex
        End Function

        Public Shared Function TryDecode8ChannelButton(ByVal encodedValue As Byte,
                                                       ByVal inverted As Boolean,
                                                       ByRef buttonIndex As Integer) As Boolean
            Dim column As Integer = If(inverted, 1, 0)
            For index As Integer = 0 To 7
                If EightChannelCodeTable(index, column) = encodedValue Then
                    buttonIndex = index
                    Return True
                End If
            Next

            buttonIndex = -1
            Return False
        End Function

        Public Shared Function Parse8ChannelButton(ByVal value As String) As Integer
            If value Is Nothing Then
                Throw New ArgumentNullException("value")
            End If

            Dim normalized As String = value.Trim().ToUpperInvariant()
            If normalized.StartsWith("D", StringComparison.Ordinal) Then
                normalized = normalized.Substring(1)
            End If

            Dim buttonIndex As Integer
            If Not Integer.TryParse(normalized, NumberStyles.None, CultureInfo.InvariantCulture, buttonIndex) OrElse
               buttonIndex < 0 OrElse buttonIndex > 7 Then
                Throw New FormatException("An 8-channel button must be D0 through D7.")
            End If
            Return buttonIndex
        End Function

        Private Shared Sub ValidateCode24(ByVal code24 As UInteger)
            If code24 > MaximumCode24 Then
                Throw New ArgumentOutOfRangeException("code24", "Code must fit in 24 bits.")
            End If
        End Sub

        Private Shared Function NormalizeHex(ByVal value As String) As String
            Dim trimmed As String = value.Trim()
            If trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) Then
                trimmed = trimmed.Substring(2)
            End If

            Dim builder As New StringBuilder(trimmed.Length)
            For Each character As Char In trimmed
                If Char.IsWhiteSpace(character) OrElse character = "-"c OrElse character = ":"c OrElse character = "_"c Then
                    Continue For
                End If
                builder.Append(character)
            Next
            Return builder.ToString()
        End Function

        Private Shared Function ReadUInt32BigEndian(ByVal value As Byte(), ByVal offset As Integer) As UInteger
            Return (CUInt(value(offset)) << 24) Or
                   (CUInt(value(offset + 1)) << 16) Or
                   (CUInt(value(offset + 2)) << 8) Or
                   CUInt(value(offset + 3))
        End Function
    End Class

    Public Enum RxReportKind
        ''' <summary>A code received over RF.</summary>
        RfCode
        ''' <summary>Reply to the discovery probe.</summary>
        DeviceInfo
        ''' <summary>Sent by the device when a TX command has finished or was rejected.</summary>
        TransmitAck
    End Enum

    Public NotInheritable Class RxReport
        Private ReadOnly _kind As RxReportKind
        Private ReadOnly _code24 As UInteger
        Private ReadOnly _frameDurationMicroseconds As UInteger
        Private ReadOnly _timeBetweenSignalsMicroseconds As UInteger
        Private ReadOnly _rawFrame As Byte()
        Private ReadOnly _protocolVersion As Byte
        Private ReadOnly _capabilities As Byte
        Private ReadOnly _ackFrameMilliseconds As Byte
        Private ReadOnly _ackRepetitions As Byte
        Private ReadOnly _ackStatus As Byte

        Friend Sub New(ByVal kind As RxReportKind,
                       ByVal code24 As UInteger,
                       ByVal frameDurationMicroseconds As UInteger,
                       ByVal timeBetweenSignalsMicroseconds As UInteger,
                       ByVal rawFrame As Byte(),
                       ByVal protocolVersion As Byte,
                       ByVal capabilities As Byte,
                       ByVal ackFrameMilliseconds As Byte,
                       ByVal ackRepetitions As Byte,
                       ByVal ackStatus As Byte)
            _kind = kind
            _code24 = code24
            _frameDurationMicroseconds = frameDurationMicroseconds
            _timeBetweenSignalsMicroseconds = timeBetweenSignalsMicroseconds
            _rawFrame = CType(rawFrame.Clone(), Byte())
            _protocolVersion = protocolVersion
            _capabilities = capabilities
            _ackFrameMilliseconds = ackFrameMilliseconds
            _ackRepetitions = ackRepetitions
            _ackStatus = ackStatus
        End Sub

        Public ReadOnly Property Kind As RxReportKind
            Get
                Return _kind
            End Get
        End Property

        ''' <summary>DeviceInfo only.</summary>
        Public ReadOnly Property ProtocolVersion As Byte
            Get
                Return _protocolVersion
            End Get
        End Property

        ''' <summary>DeviceInfo only: RfProtocolV1.Capability* bit mask.</summary>
        Public ReadOnly Property Capabilities As Byte
            Get
                Return _capabilities
            End Get
        End Property

        ''' <summary>TransmitAck only: frame time echoed from the command.</summary>
        Public ReadOnly Property AckFrameMilliseconds As Byte
            Get
                Return _ackFrameMilliseconds
            End Get
        End Property

        ''' <summary>TransmitAck only: repetitions echoed from the command.</summary>
        Public ReadOnly Property AckRepetitions As Byte
            Get
                Return _ackRepetitions
            End Get
        End Property

        ''' <summary>TransmitAck only: RfProtocolV1.TransmitStatus* value.</summary>
        Public ReadOnly Property AckStatus As Byte
            Get
                Return _ackStatus
            End Get
        End Property

        Public ReadOnly Property Code24 As UInteger
            Get
                Return _code24
            End Get
        End Property

        Public ReadOnly Property FrameDurationMicroseconds As UInteger
            Get
                Return _frameDurationMicroseconds
            End Get
        End Property

        Public ReadOnly Property TimeBetweenSignalsMicroseconds As UInteger
            Get
                Return _timeBetweenSignalsMicroseconds
            End Get
        End Property

        Public ReadOnly Property RawFrame As Byte()
            Get
                Return CType(_rawFrame.Clone(), Byte())
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Incrementally aligns a byte stream on FF 55 and then consumes exactly
    ''' one 13-byte receive frame. Header-looking bytes inside an aligned frame
    ''' are data, not additional frames. Version 1 has no checksum or sequence,
    ''' so an insertion or deletion after a valid header cannot be detected and
    ''' may corrupt that frame and the following alignment.
    ''' </summary>
    Public NotInheritable Class RxFrameParser
        Private ReadOnly _candidate(RfProtocolV1.ReceiveFrameLength - 1) As Byte
        Private _position As Integer
        Private _discardedByteCount As Long
        Private _parsedFrameCount As Long

        Public ReadOnly Property DiscardedByteCount As Long
            Get
                Return _discardedByteCount
            End Get
        End Property

        Public ReadOnly Property ParsedFrameCount As Long
            Get
                Return _parsedFrameCount
            End Get
        End Property

        Public ReadOnly Property PendingByteCount As Integer
            Get
                Return _position
            End Get
        End Property

        Public Function Push(ByVal data As Byte()) As IList(Of RxReport)
            If data Is Nothing Then
                Throw New ArgumentNullException("data")
            End If
            Return Push(data, 0, data.Length)
        End Function

        Public Function Push(ByVal data As Byte(), ByVal offset As Integer, ByVal count As Integer) As IList(Of RxReport)
            If data Is Nothing Then
                Throw New ArgumentNullException("data")
            End If
            If offset < 0 OrElse count < 0 OrElse offset > data.Length - count Then
                Throw New ArgumentOutOfRangeException("offset", "Offset and count must describe a valid portion of the input array.")
            End If

            Dim reports As New List(Of RxReport)()
            For index As Integer = offset To offset + count - 1
                PushByte(data(index), reports)
            Next
            Return reports
        End Function

        Public Sub PushByte(ByVal value As Byte, ByVal output As ICollection(Of RxReport))
            If output Is Nothing Then
                Throw New ArgumentNullException("output")
            End If

            If _position = 0 Then
                If value = RfProtocolV1.Header1 Then
                    _candidate(0) = value
                    _position = 1
                Else
                    _discardedByteCount += 1
                End If
                Return
            End If

            If _position = 1 Then
                If value = RfProtocolV1.Header2 Then
                    _candidate(1) = value
                    _position = 2
                ElseIf value = RfProtocolV1.Header1 Then
                    ' Discard the previous FF but retain the current FF as a
                    ' possible start of the header.
                    _discardedByteCount += 1
                    _candidate(0) = value
                Else
                    _discardedByteCount += 2
                    _position = 0
                End If
                Return
            End If

            _candidate(_position) = value
            _position += 1

            If _position = RfProtocolV1.ReceiveFrameLength Then
                Dim completed(RfProtocolV1.ReceiveFrameLength - 1) As Byte
                Array.Copy(_candidate, completed, completed.Length)
                Dim report As RxReport = RfProtocolV1.ParseReceiveFrame(completed)
                ' Reset before invoking caller-owned code. If ICollection.Add
                ' throws, the parser remains usable for a later call.
                _position = 0
                output.Add(report)
                _parsedFrameCount += 1
            End If
        End Sub

        Public Function FlushIncomplete() As Integer
            Dim discarded As Integer = _position
            _discardedByteCount += discarded
            _position = 0
            Return discarded
        End Function

        Public Sub Reset()
            _position = 0
            _discardedByteCount = 0
            _parsedFrameCount = 0
        End Sub
    End Class

    ''' <summary>
    ''' Drops isolated RF codes: a code is accepted only once it has arrived
    ''' RequiredRepeats times in a row, each frame following the previous one
    ''' with a gap no longer than two frame durations (one lost frame allowed).
    ''' Receiver noise decodes as random one-off codes, while a real remote sends
    ''' the same frame back to back. Frames after the threshold pass straight
    ''' through, so a held button still produces a stream of reports.
    ''' </summary>
    Public NotInheritable Class RxRepeatFilter
        Private ReadOnly _requiredRepeats As Integer
        Private _lastCode As UInteger
        Private _run As Integer
        Private _filteredCount As Long

        Public Sub New(ByVal requiredRepeats As Integer)
            If requiredRepeats < 1 Then
                Throw New ArgumentOutOfRangeException("requiredRepeats", "At least one repeat is required.")
            End If
            _requiredRepeats = requiredRepeats
        End Sub

        Public ReadOnly Property RequiredRepeats As Integer
            Get
                Return _requiredRepeats
            End Get
        End Property

        ''' <summary>RF-code reports withheld so far.</summary>
        Public ReadOnly Property FilteredCount As Long
            Get
                Return _filteredCount
            End Get
        End Property

        ''' <summary>True if the RF-code report should be output.</summary>
        Public Function Accept(ByVal report As RxReport) As Boolean
            If report Is Nothing Then
                Throw New ArgumentNullException("report")
            End If

            Dim maximumGap As ULong = 2UL * CULng(report.FrameDurationMicroseconds)
            Dim continues As Boolean = _run > 0 AndAlso
                                       report.Code24 = _lastCode AndAlso
                                       CULng(report.TimeBetweenSignalsMicroseconds) <= maximumGap
            If continues Then
                If _run < Integer.MaxValue Then
                    _run += 1
                End If
            Else
                _lastCode = report.Code24
                _run = 1
            End If

            If _run >= _requiredRepeats Then
                Return True
            End If
            _filteredCount += 1
            Return False
        End Function

        Public Sub Reset()
            _run = 0
            _lastCode = 0UI
            _filteredCount = 0
        End Sub
    End Class
End Namespace
