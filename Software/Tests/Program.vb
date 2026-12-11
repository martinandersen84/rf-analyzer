Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports RfAnalyzer.Protocol
Imports RfAnalyzer.Updates

Namespace Global.RfAnalyzer.Protocol.Tests
    Public Module Program
        Private _passed As Integer
        Private _failed As Integer

        Public Function Main(ByVal args As String()) As Integer
            RunTest("TX golden vector", AddressOf TestTransmitGoldenVector)
            RunTest("Code parsing and formatting", AddressOf TestCodeParsingAndFormatting)
            RunTest("RX golden vector", AddressOf TestReceiveGoldenVector)
            RunTest("UInt32 big-endian boundaries", AddressOf TestUInt32Boundaries)
            RunTest("Incremental parser fragmentation, noise, and concatenation", AddressOf TestIncrementalParser)
            RunTest("Incremental parser incomplete flush", AddressOf TestIncompleteFlush)
            RunTest("Incremental parser survives a rejecting consumer", AddressOf TestRejectingConsumer)
            RunTest("8CH table round-trip", AddressOf TestEightChannelRoundTrip)
            RunTest("Protocol validation", AddressOf TestValidation)
            RunTest("Device frames: info and TX ack", AddressOf TestDeviceFrames)
            RunTest("Repeat filter drops isolated codes", AddressOf TestRepeatFilter)
            RunTest("Transmit timing helpers", AddressOf TestTimingHelpers)
            RunTest("HID reports of the native-USB analyzer", AddressOf TestHidReports)
            RunTest("Update check: software tags and newest release", AddressOf TestUpdateCheck)
            RunTest("Serial discovery policy and signature", AddressOf RfAnalyzer.Serial.Tests.SerialDeviceDiscoveryTests.RunAll)

            Console.WriteLine("RESULT passed=" & _passed.ToString(CultureInfo.InvariantCulture) &
                              " failed=" & _failed.ToString(CultureInfo.InvariantCulture))
            Return If(_failed = 0, 0, 1)
        End Function

        Private Sub TestTransmitGoldenVector()
            Dim actual As Byte() = RfProtocolV1.BuildTransmitFrame(&H123456UI, 32, 10)
            Dim expected As Byte() = New Byte() {&HFF, &H55, &H12, &H34, &H56, &H20, &HA}
            AssertBytes(expected, actual)
        End Sub

        Private Sub TestCodeParsingAndFormatting()
            AssertEqual(&HABCDEFUI, RfProtocolV1.ParseCode24("0xAB CD-EF"))
            AssertEqual(&H123UI, RfProtocolV1.ParseCode24("00:01:23"))
            AssertEqual("ABCDEF", RfProtocolV1.FormatCode24(&HABCDEFUI))
            AssertEqual("AB CD EF", RfProtocolV1.FormatCode24(&HABCDEFUI, " "))

            Dim parsed As UInteger
            AssertTrue(RfProtocolV1.TryParseCode24("12_34_56", parsed))
            AssertEqual(&H123456UI, parsed)
            AssertFalse(RfProtocolV1.TryParseCode24("12345", parsed))
            AssertFalse(RfProtocolV1.TryParseCode24("GG0000", parsed))
        End Sub

        Private Sub TestReceiveGoldenVector()
            Dim frame As Byte() = BuildReceiveFrame(&HAABBCCUI, &H10203UI, &H80000000UI)
            Dim report As RxReport = RfProtocolV1.ParseReceiveFrame(frame)

            AssertEqual(&HAABBCCUI, report.Code24)
            AssertEqual(&H10203UI, report.FrameDurationMicroseconds)
            AssertEqual(&H80000000UI, report.TimeBetweenSignalsMicroseconds)
            AssertBytes(frame, report.RawFrame)

            Dim copy As Byte() = report.RawFrame
            copy(2) = 0
            AssertEqual(CByte(&HAA), report.RawFrame(2), "RawFrame must return a defensive copy.")
        End Sub

        Private Sub TestUInt32Boundaries()
            Dim values As UInteger() = New UInteger() {
                0UI,
                &H7FFFFFFFUI,
                &H80000000UI,
                &HFFFFFFFFUI
            }

            For Each first As UInteger In values
                For Each second As UInteger In values
                    Dim report As RxReport = RfProtocolV1.ParseReceiveFrame(BuildReceiveFrame(&H10203UI, first, second))
                    AssertEqual(first, report.FrameDurationMicroseconds)
                    AssertEqual(second, report.TimeBetweenSignalsMicroseconds)
                Next
            Next
        End Sub

        Private Sub TestIncrementalParser()
            ' The first aligned frame deliberately contains FF 55 inside its
            ' 24-bit code. It must not create a phantom overlapping frame.
            Dim firstFrame As Byte() = BuildReceiveFrame(&HFF5501UI, &H1020304UI, &H5060708UI)
            Dim secondFrame As Byte() = BuildReceiveFrame(&HABCDEFUI, &HFFFFFFFFUI, &H80000000UI)
            Dim noise As Byte() = New Byte() {&H11, &HFF}
            Dim stream As Byte() = Concat(noise, firstFrame, secondFrame)
            Dim parser As New RxFrameParser()
            Dim reports As New List(Of RxReport)()
            Dim chunkSizes As Integer() = New Integer() {1, 2, 5, 3, 11, 4, 7, 9}
            Dim offset As Integer = 0
            Dim chunkIndex As Integer = 0

            While offset < stream.Length
                Dim count As Integer = Math.Min(chunkSizes(chunkIndex Mod chunkSizes.Length), stream.Length - offset)
                For Each report As RxReport In parser.Push(stream, offset, count)
                    reports.Add(report)
                Next
                offset += count
                chunkIndex += 1
            End While

            AssertEqual(2, reports.Count)
            AssertEqual(&HFF5501UI, reports(0).Code24)
            AssertEqual(&HABCDEFUI, reports(1).Code24)
            AssertEqual(2L, parser.ParsedFrameCount)
            AssertEqual(2L, parser.DiscardedByteCount)
            AssertEqual(0, parser.PendingByteCount)

            parser.Reset()
            reports.Clear()
            For Each value As Byte In Concat(firstFrame, secondFrame)
                parser.PushByte(value, reports)
            Next
            AssertEqual(2, reports.Count)
            AssertEqual(0L, parser.DiscardedByteCount)

            parser.Reset()
            Dim badHeader As Byte() = BuildReceiveFrame(0UI, 0UI, 0UI)
            badHeader(0) = 0
            reports = New List(Of RxReport)(parser.Push(Concat(badHeader, secondFrame)))
            AssertEqual(1, reports.Count)
            AssertEqual(&HABCDEFUI, reports(0).Code24)
            AssertEqual(13L, parser.DiscardedByteCount)
        End Sub

        Private Sub TestIncompleteFlush()
            Dim frame As Byte() = BuildReceiveFrame(&H123456UI, 1UI, 2UI)
            Dim parser As New RxFrameParser()
            Dim reports As IList(Of RxReport) = parser.Push(frame, 0, 5)

            AssertEqual(0, reports.Count)
            AssertEqual(5, parser.PendingByteCount)
            AssertEqual(5, parser.FlushIncomplete())
            AssertEqual(5L, parser.DiscardedByteCount)
            AssertEqual(0, parser.PendingByteCount)
        End Sub

        Private Sub TestRejectingConsumer()
            Dim firstFrame As Byte() = BuildReceiveFrame(&H111111UI, 1UI, 2UI)
            Dim secondFrame As Byte() = BuildReceiveFrame(&H222222UI, 3UI, 4UI)
            Dim parser As New RxFrameParser()
            Dim readOnlyOutput As ICollection(Of RxReport) = New List(Of RxReport)().AsReadOnly()

            AssertThrows(Of NotSupportedException)(
                Sub()
                    For Each value As Byte In firstFrame
                        parser.PushByte(value, readOnlyOutput)
                    Next
                End Sub)

            AssertEqual(0, parser.PendingByteCount)
            AssertEqual(0L, parser.ParsedFrameCount)
            Dim reports As IList(Of RxReport) = parser.Push(secondFrame)
            AssertEqual(1, reports.Count)
            AssertEqual(&H222222UI, reports(0).Code24)
        End Sub

        Private Sub TestEightChannelRoundTrip()
            Dim expectedNormal As Byte() = New Byte() {&HC0, &H3F, &H3C, &H33, &H30, &HF, &HC, &H3}
            Dim expectedInverted As Byte() = New Byte() {&H3, &HC, &HF, &H30, &H33, &H3C, &H3F, &HC0}

            For buttonIndex As Integer = 0 To 7
                Dim normal As Byte = RfProtocolV1.Encode8ChannelButton(buttonIndex, False)
                Dim inverted As Byte = RfProtocolV1.Encode8ChannelButton(buttonIndex, True)
                AssertEqual(expectedNormal(buttonIndex), normal)
                AssertEqual(expectedInverted(buttonIndex), inverted)
                AssertEqual(buttonIndex, RfProtocolV1.Decode8ChannelButton(normal, False))
                AssertEqual(buttonIndex, RfProtocolV1.Decode8ChannelButton(inverted, True))
                AssertEqual(buttonIndex, RfProtocolV1.Parse8ChannelButton("D" & buttonIndex.ToString(CultureInfo.InvariantCulture)))
            Next

            Dim decoded As Integer
            AssertFalse(RfProtocolV1.TryDecode8ChannelButton(&HAA, False, decoded))
            AssertEqual(-1, decoded)
        End Sub

        Private Sub TestDeviceFrames()
            ' Discovery reply from the new firmware (capabilities 0x07).
            Dim info As RxReport = RfProtocolV1.ParseReceiveFrame(
                New Byte() {&HFF, &H55, &H52, &H46, &H41, &H52, &H46, &H41, &H1, &H0, &H0, &H0, &H7})
            AssertTrue(info.Kind = RxReportKind.DeviceInfo)
            AssertEqual(1UI, CUInt(info.ProtocolVersion))
            AssertEqual(7UI, CUInt(info.Capabilities))

            ' TX ack: FF 55 52 46 41 54 58 frame_ms reps Hi Mi Lo status
            Dim ack As RxReport = RfProtocolV1.ParseReceiveFrame(
                New Byte() {&HFF, &H55, &H52, &H46, &H41, &H54, &H58, 59, 10, &H0, &H3B, &HEE, &H0})
            AssertTrue(ack.Kind = RxReportKind.TransmitAck)
            AssertEqual(&H3BEEUI, ack.Code24)
            AssertEqual(59UI, CUInt(ack.AckFrameMilliseconds))
            AssertEqual(10UI, CUInt(ack.AckRepetitions))
            AssertEqual(CUInt(RfProtocolV1.TransmitStatusOk), CUInt(ack.AckStatus))

            Dim rejected As RxReport = RfProtocolV1.ParseReceiveFrame(
                New Byte() {&HFF, &H55, &H52, &H46, &H41, &H54, &H58, 5, 10, &H0, &H3B, &HEE, &H1})
            AssertEqual(CUInt(RfProtocolV1.TransmitStatusRejected), CUInt(rejected.AckStatus))

            ' A real RX report stays an RF code, even with the device id as code.
            Dim rf As RxReport = RfProtocolV1.ParseReceiveFrame(BuildReceiveFrame(&H524641UI, 59000UI, 0UI))
            AssertTrue(rf.Kind = RxReportKind.RfCode)
            AssertTrue(RfProtocolV1.ParseReceiveFrame(BuildReceiveFrame(&H3BEEUI, 59000UI, 0UI)).Kind = RxReportKind.RfCode)

            ' The parser hands out all three kinds from one stream.
            Dim parser As New RxFrameParser()
            Dim stream As Byte() = Concat(Concat(info.RawFrame, BuildReceiveFrame(&H3BEEUI, 59000UI, 0UI)), ack.RawFrame)
            Dim reports As IList(Of RxReport) = parser.Push(stream)
            AssertEqual(3UI, CUInt(reports.Count))
            AssertTrue(reports(0).Kind = RxReportKind.DeviceInfo)
            AssertTrue(reports(1).Kind = RxReportKind.RfCode)
            AssertTrue(reports(2).Kind = RxReportKind.TransmitAck)
        End Sub

        Private Sub TestValidation()
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.BuildTransmitFrame(&H1000000UI, 32, 10))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.BuildTransmitFrame(0UI, 9, 10))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.BuildTransmitFrame(0UI, 101, 10))
            AssertBytes(New Byte() {&HFF, &H55, &H0, &H3B, &HEE, 59, 10}, RfProtocolV1.BuildTransmitFrame(&H3BEEUI, 59, 10))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.BuildTransmitFrame(0UI, 32, 0))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.BuildTransmitFrame(0UI, 32, 256))
            AssertThrows(Of FormatException)(Sub() RfProtocolV1.ParseCode24("1234"))
            AssertThrows(Of FormatException)(Sub() RfProtocolV1.ParseReceiveFrame(New Byte(12) {}))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.Encode8ChannelButton(8, False))
            AssertThrows(Of FormatException)(Sub() RfProtocolV1.Decode8ChannelButton(&HAA, False))
            AssertThrows(Of ArgumentNullException)(
                Sub()
                    Dim unused As IList(Of RxReport) = New RxFrameParser().Push(Nothing)
                End Sub)
            AssertThrows(Of ArgumentOutOfRangeException)(
                Sub()
                    Dim unused As IList(Of RxReport) = New RxFrameParser().Push(New Byte(2) {}, 2, 2)
                End Sub)

            Dim badHeader As Byte() = BuildReceiveFrame(0UI, 0UI, 0UI)
            badHeader(0) = 0
            AssertThrows(Of FormatException)(Sub() RfProtocolV1.ParseReceiveFrame(badHeader))

            Dim report As RxReport = Nothing
            Dim errorMessage As String = Nothing
            AssertFalse(RfProtocolV1.TryParseReceiveFrame(badHeader, report, errorMessage))
            AssertTrue(report Is Nothing)
            AssertTrue(Not String.IsNullOrEmpty(errorMessage))

            Dim original As Byte() = BuildReceiveFrame(&HABCDEFUI, 10UI, 20UI)
            report = RfProtocolV1.ParseReceiveFrame(original)
            original(2) = 0
            AssertEqual(&HABCDEFUI, report.Code24, "RxReport must clone the caller's frame.")
        End Sub

        Private Sub TestHidReports()
            ' Byte 0 = number of protocol bytes, then the bytes, padded to 64.
            Dim command As Byte() = RfProtocolV1.BuildTransmitFrame(&H123456UI, 32, 10)
            Dim reports As IList(Of Byte()) = RfAnalyzer.Serial.HidReportCodec.Pack(command)
            AssertEqual(1, reports.Count)
            AssertEqual(64, reports(0).Length)
            AssertEqual(CByte(7), reports(0)(0))
            AssertBytes(command, RfAnalyzer.Serial.HidReportCodec.Unpack(reports(0), 0, 64))
            AssertEqual(CByte(0), reports(0)(8))

            ' Longer writes are split into 63-byte pieces.
            Dim longData(99) As Byte
            For i As Integer = 0 To longData.Length - 1
                longData(i) = CByte(i)
            Next
            reports = RfAnalyzer.Serial.HidReportCodec.Pack(longData)
            AssertEqual(2, reports.Count)
            AssertEqual(CByte(63), reports(0)(0))
            AssertEqual(CByte(37), reports(1)(0))
            AssertEqual(CByte(63), reports(1)(1))

            ' A count larger than the report is clamped; an empty report gives nothing.
            Dim bogus(63) As Byte
            bogus(0) = 200
            AssertEqual(63, RfAnalyzer.Serial.HidReportCodec.Unpack(bogus, 0, 64).Length)
            AssertEqual(0, RfAnalyzer.Serial.HidReportCodec.Unpack(New Byte(63) {}, 0, 64).Length)
            AssertEqual(5, RfAnalyzer.Serial.HidReportCodec.Unpack(New Byte() {5, 1, 2, 3, 4, 5, 6}, 0, 7).Length)
            AssertEqual(2, RfAnalyzer.Serial.HidReportCodec.Unpack(New Byte() {5, 1, 2}, 0, 3).Length)
        End Sub

        Private Sub TestTimingHelpers()
            AssertEqual(59, RfProtocolV1.FrameMillisecondsFromMicroseconds(59200UI))
            AssertEqual(60, RfProtocolV1.FrameMillisecondsFromMicroseconds(59500UI))
            AssertEqual(16, RfProtocolV1.FrameMillisecondsFromMicroseconds(15940UI))
            AssertEqual(0, RfProtocolV1.FrameMillisecondsFromMicroseconds(0UI))
            AssertEqual(4294967, RfProtocolV1.FrameMillisecondsFromMicroseconds(UInteger.MaxValue))

            ' Leading sync is a quarter frame, rounded up.
            AssertEqual(328, RfProtocolV1.EstimateTransmitMilliseconds(32, 10))
            AssertEqual(25525, RfProtocolV1.EstimateTransmitMilliseconds(100, 255))
            AssertEqual(13, RfProtocolV1.EstimateTransmitMilliseconds(10, 1))
            AssertThrows(Of ArgumentOutOfRangeException)(Sub() RfProtocolV1.EstimateTransmitMilliseconds(-1, 1))

            AssertEqual("RF receive/transmit, TX acknowledgement, frame time 10-100 ms", RfProtocolV1.DescribeCapabilities(&H7))
            AssertEqual("RF receive/transmit, TX acknowledgement, frame time 10-100 ms, RX only while connected", RfProtocolV1.DescribeCapabilities(&HF))
            AssertEqual("RF receive/transmit, TX acknowledgement, frame time 10-100 ms, RX only while connected, firmware update over USB", RfProtocolV1.DescribeCapabilities(&H1F))
            AssertTrue(RfProtocolV1.SessionKeepAliveMilliseconds * 2 < RfProtocolV1.SessionTimeoutMilliseconds)   ' one lost keep-alive is tolerated
            AssertEqual("RF receive/transmit", RfProtocolV1.DescribeCapabilities(&H1))
            AssertEqual("none", RfProtocolV1.DescribeCapabilities(0))
            AssertEqual("RF receive/transmit, unknown 0x80", RfProtocolV1.DescribeCapabilities(&H81))
        End Sub

        Private Sub TestUpdateCheck()
            AssertEqual("1.2.0", UpdateCheck.ParseSoftwareTag("SOFT_v1.2").ToString())
            AssertEqual("1.10.3", UpdateCheck.ParseSoftwareTag("SOFT_v1.10.3").ToString())
            AssertTrue(UpdateCheck.ParseSoftwareTag("FIRM_v1.3") Is Nothing)
            AssertTrue(UpdateCheck.ParseSoftwareTag("SOFT_vbeta") Is Nothing)
            AssertTrue(UpdateCheck.ParseSoftwareTag(Nothing) Is Nothing)

            ' Shape of the GitHub API answer, newest first, with fields the check ignores.
            Dim json As String =
                "[{""tag_name"":""FIRM_v1.4"",""html_url"":""https://x/FIRM_v1.4"",""draft"":false,""prerelease"":false,""assets"":[]}," &
                "{""tag_name"":""SOFT_v1.4"",""html_url"":""https://x/SOFT_v1.4"",""draft"":false,""prerelease"":true}," &
                "{""tag_name"":""SOFT_v1.3.1"",""html_url"":""https://x/SOFT_v1.3.1"",""draft"":false,""prerelease"":false,""body"":""\u00b5s ok""}," &
                "{""tag_name"":""SOFT_v1.3"",""html_url"":null,""draft"":false,""prerelease"":false}," &
                "{""tag_name"":""SOFT_v1.2"",""html_url"":""https://x/SOFT_v1.2"",""draft"":false,""prerelease"":false}]"
            Dim releases = UpdateCheck.ParseReleases(json)
            AssertEqual(5, releases.Count)

            ' Prerelease 1.4 and firmware tags are skipped; the highest stable wins.
            Dim update = UpdateCheck.FindNewer(releases, New Version(1, 2, 0))
            AssertEqual("1.3.1", update.DisplayVersion)
            AssertEqual("https://x/SOFT_v1.3.1", update.Url)

            ' Same version, with or without the third part, is not an update.
            AssertTrue(UpdateCheck.FindNewer(releases, New Version(1, 3, 1)) Is Nothing)
            AssertTrue(UpdateCheck.FindNewer(releases, New Version(1, 3, 1, 0)) Is Nothing)
            AssertTrue(UpdateCheck.FindNewer(releases, New Version(2, 0)) Is Nothing)
            AssertTrue(UpdateCheck.FindNewer(UpdateCheck.ParseReleases("[]"), New Version(1, 0)) Is Nothing)

            ' A missing page link falls back to the releases list.
            Dim onlyOld = UpdateCheck.ParseReleases("[{""tag_name"":""SOFT_v1.3"",""html_url"":null}]")
            AssertEqual(UpdateCheck.ReleasesPageUrl, UpdateCheck.FindNewer(onlyOld, New Version(1, 2, 0)).Url)
        End Sub

        Private Function Rx(ByVal code24 As UInteger, ByVal gap As UInteger) As RxReport
            Return RfProtocolV1.ParseReceiveFrame(BuildReceiveFrame(code24, 58800UI, gap))
        End Function

        Private Sub TestRepeatFilter()
            ' Real capture: one corrupt frame, then a held button (gap ~70 us).
            Dim filter As New RxRepeatFilter(2)
            AssertFalse(filter.Accept(Rx(&H1813EEUI, 7417542UI)))   ' isolated noise
            AssertFalse(filter.Accept(Rx(&HC0BEEUI, 1873UI)))       ' first frame waits
            AssertTrue(filter.Accept(Rx(&HC0BEEUI, 76UI)))          ' confirmed
            AssertTrue(filter.Accept(Rx(&HC0BEEUI, 66UI)))          ' held: passes through
            AssertEqual(2L, filter.FilteredCount)

            ' Same code after a long pause is a new press: wait again.
            AssertFalse(filter.Accept(Rx(&HC0BEEUI, 900000UI)))
            AssertTrue(filter.Accept(Rx(&HC0BEEUI, 70UI)))

            ' One lost frame (gap about one frame) still counts as consecutive.
            AssertFalse(filter.Accept(Rx(&H300BEEUI, 2000000UI)))
            AssertTrue(filter.Accept(Rx(&H300BEEUI, 58900UI)))

            ' A different code in between breaks the run.
            AssertFalse(filter.Accept(Rx(&H30BEEUI, 2000000UI)))
            AssertFalse(filter.Accept(Rx(&H3BEEUI, 70UI)))
            AssertFalse(filter.Accept(Rx(&H30BEEUI, 70UI)))

            ' Noise never repeats: nothing passes.
            Dim noise As New RxRepeatFilter(2)
            For Each code As UInteger In New UInteger() {&HFCC53AUI, &H670A83UI, &H706CA0UI, &H85099UI}
                AssertFalse(noise.Accept(Rx(code, 400000UI)))
            Next
            AssertEqual(4L, noise.FilteredCount)

            ' 1 disables the filter; 3 needs three frames.
            Dim off As New RxRepeatFilter(1)
            AssertTrue(off.Accept(Rx(&HFCC53AUI, 400000UI)))
            Dim three As New RxRepeatFilter(3)
            AssertFalse(three.Accept(Rx(&HC00BEEUI, 900000UI)))
            AssertFalse(three.Accept(Rx(&HC00BEEUI, 70UI)))
            AssertTrue(three.Accept(Rx(&HC00BEEUI, 70UI)))

            AssertThrows(Of ArgumentOutOfRangeException)(Sub() Call New RxRepeatFilter(0).Reset())
        End Sub

        Private Function BuildReceiveFrame(ByVal code24 As UInteger,
                                           ByVal frameDuration As UInteger,
                                           ByVal gap As UInteger) As Byte()
            Dim result(RfProtocolV1.ReceiveFrameLength - 1) As Byte
            result(0) = RfProtocolV1.Header1
            result(1) = RfProtocolV1.Header2
            result(2) = CByte((code24 >> 16) And &HFFUI)
            result(3) = CByte((code24 >> 8) And &HFFUI)
            result(4) = CByte(code24 And &HFFUI)
            WriteUInt32BigEndian(result, 5, frameDuration)
            WriteUInt32BigEndian(result, 9, gap)
            Return result
        End Function

        Private Sub WriteUInt32BigEndian(ByVal target As Byte(), ByVal offset As Integer, ByVal value As UInteger)
            target(offset) = CByte((value >> 24) And &HFFUI)
            target(offset + 1) = CByte((value >> 16) And &HFFUI)
            target(offset + 2) = CByte((value >> 8) And &HFFUI)
            target(offset + 3) = CByte(value And &HFFUI)
        End Sub

        Private Function Concat(ParamArray ByVal arrays As Byte()()) As Byte()
            Dim total As Integer = 0
            For Each value As Byte() In arrays
                total += value.Length
            Next

            Dim result(total - 1) As Byte
            Dim offset As Integer = 0
            For Each value As Byte() In arrays
                Array.Copy(value, 0, result, offset, value.Length)
                offset += value.Length
            Next
            Return result
        End Function

        Private Sub RunTest(ByVal name As String, ByVal test As Action)
            Try
                test()
                _passed += 1
                Console.WriteLine("PASS " & name)
            Catch ex As Exception
                _failed += 1
                Console.WriteLine("FAIL " & name & ": " & ex.Message)
            End Try
        End Sub

        Private Sub AssertBytes(ByVal expected As Byte(), ByVal actual As Byte())
            If expected.Length <> actual.Length Then
                Throw New Exception("Expected " & expected.Length.ToString(CultureInfo.InvariantCulture) &
                                    " bytes but got " & actual.Length.ToString(CultureInfo.InvariantCulture) & ".")
            End If
            For index As Integer = 0 To expected.Length - 1
                If expected(index) <> actual(index) Then
                    Throw New Exception("Byte " & index.ToString(CultureInfo.InvariantCulture) &
                                        " expected " & expected(index).ToString("X2", CultureInfo.InvariantCulture) &
                                        " but got " & actual(index).ToString("X2", CultureInfo.InvariantCulture) & ".")
                End If
            Next
        End Sub

        Private Sub AssertEqual(ByVal expected As UInteger, ByVal actual As UInteger, Optional ByVal message As String = Nothing)
            If expected <> actual Then
                Throw New Exception(If(message, "Expected " & expected.ToString(CultureInfo.InvariantCulture) &
                                       " but got " & actual.ToString(CultureInfo.InvariantCulture) & "."))
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As Long, ByVal actual As Long, Optional ByVal message As String = Nothing)
            If expected <> actual Then
                Throw New Exception(If(message, "Expected " & expected.ToString(CultureInfo.InvariantCulture) &
                                       " but got " & actual.ToString(CultureInfo.InvariantCulture) & "."))
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As Integer, ByVal actual As Integer, Optional ByVal message As String = Nothing)
            If expected <> actual Then
                Throw New Exception(If(message, "Expected " & expected.ToString(CultureInfo.InvariantCulture) &
                                       " but got " & actual.ToString(CultureInfo.InvariantCulture) & "."))
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As Byte, ByVal actual As Byte, Optional ByVal message As String = Nothing)
            If expected <> actual Then
                Throw New Exception(If(message, "Expected " & expected.ToString("X2", CultureInfo.InvariantCulture) &
                                       " but got " & actual.ToString("X2", CultureInfo.InvariantCulture) & "."))
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As String, ByVal actual As String, Optional ByVal message As String = Nothing)
            If Not String.Equals(expected, actual, StringComparison.Ordinal) Then
                Throw New Exception(If(message, "Expected '" & expected & "' but got '" & actual & "'."))
            End If
        End Sub

        Private Sub AssertTrue(ByVal value As Boolean)
            If Not value Then
                Throw New Exception("Expected true but got false.")
            End If
        End Sub

        Private Sub AssertFalse(ByVal value As Boolean)
            If value Then
                Throw New Exception("Expected false but got true.")
            End If
        End Sub

        Private Sub AssertThrows(Of T As Exception)(ByVal action As Action)
            Try
                action()
            Catch ex As Exception
                If TypeOf ex Is T Then
                    Return
                End If
                Throw New Exception("Expected " & GetType(T).Name & " but got " & ex.GetType().Name & ".")
            End Try
            Throw New Exception("Expected " & GetType(T).Name & " but no exception was thrown.")
        End Sub
    End Module
End Namespace
