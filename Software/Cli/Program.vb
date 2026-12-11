Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.IO.Ports
Imports System.Text
Imports System.Threading
Imports RfAnalyzer.Protocol
Imports RfAnalyzer.Serial

Namespace Global.RfAnalyzer.Cli
    Public Module Program
        ' listen outputs a code only after this many identical consecutive frames.
        Private Const DefaultMinimumRepeats As Integer = 2

        Private _cancelRequested As Integer

        Public Function Main(ByVal args As String()) As Integer
            Try
                If args Is Nothing OrElse args.Length = 0 Then
                    PrintHelp()
                    Return 0
                End If

                Dim command As String = args(0).Trim().ToLowerInvariant()
                Dim options As CliOptions = CliOptions.Parse(args, 1)

                Select Case command
                    Case "help", "-h", "--help"
                        PrintHelp()
                    Case "version", "--version"
                        Console.WriteLine("RfAnalyzer.Cli " & GetType(CliUsageException).Assembly.GetName().Version.ToString(3))
                    Case "ports"
                        RunPorts(options)
                    Case "encode"
                        RunEncode(options)
                    Case "send", "press"
                        RunSend(options, command)
                    Case "listen"
                        RunListen(options)
                    Case "decode"
                        RunDecode(options)
                    Case Else
                        Throw New CliUsageException("Unknown command '" & args(0) & "'.")
                End Select

                Return 0
            Catch ex As CliUsageException
                Console.Error.WriteLine("error: " & ex.Message)
                Console.Error.WriteLine("Run 'RfAnalyzer.Cli help' for usage.")
                Return 2
            Catch ex As TransmitNotConfirmedException
                Console.Error.WriteLine("tx error: " & ex.Message)
                Return ex.ExitCode
            Catch ex As UnauthorizedAccessException
                Console.Error.WriteLine("serial error: " & ex.Message)
                Return 3
            Catch ex As TimeoutException
                Console.Error.WriteLine("serial error: " & ex.Message)
                Return 3
            Catch ex As IOException
                Console.Error.WriteLine("serial error: " & ex.Message)
                Return 3
            Catch ex As InvalidOperationException
                Console.Error.WriteLine("serial error: " & ex.Message)
                Return 3
            Catch ex As ArgumentException
                Console.Error.WriteLine("error: " & ex.Message)
                Return 2
            Catch ex As FormatException
                Console.Error.WriteLine("error: " & ex.Message)
                Return 2
            Catch ex As Exception
                Console.Error.WriteLine("unexpected error: " & ex.Message)
                Return 1
            End Try
        End Function

        Private Sub RunPorts(ByVal options As CliOptions)
            options.EnsureOnly("format", "help")
            If options.HasFlag("help") Then
                Console.WriteLine("Usage: RfAnalyzer.Cli ports [--format text|jsonl]")
                Return
            End If
            If options.Positionals.Count <> 0 Then
                Throw New CliUsageException("ports does not accept positional arguments.")
            End If

            Dim outputFormat As OutputFormat = ParseOutputFormat(options.GetValue("format", "text"))
            If outputFormat = OutputFormat.Hex Then
                Throw New CliUsageException("The ports command supports text or jsonl output, not hex.")
            End If

            Dim enumerationDiagnostic As String = Nothing
            Dim devices As IList(Of SerialDeviceInfo) = SerialDeviceDiscovery.EnumeratePorts(enumerationDiagnostic)
            If Not String.IsNullOrWhiteSpace(enumerationDiagnostic) Then
                Console.Error.WriteLine(enumerationDiagnostic)
            End If
            Dim hidCount As Integer = HidAnalyzerLink.FindDevices().Count

            If outputFormat = OutputFormat.JsonLines Then
                For Each device As SerialDeviceInfo In devices
                    Console.WriteLine("{""type"":""port"",""name"":""" & JsonEscape(device.Name) &
                                      """,""description"":""" & JsonEscape(device.Description) &
                                      """,""known_usb_candidate"":" & If(device.IsKnownUsbBridge, "true", "false") & "}")
                Next
                For i As Integer = 1 To hidCount
                    Console.WriteLine("{""type"":""hid"",""name"":""hid"",""description"":""RF Analyzer USB (HID) 04D8:003F"",""known_usb_candidate"":true}")
                Next
            ElseIf devices.Count = 0 AndAlso hidCount = 0 Then
                Console.WriteLine("No serial ports or HID analyzers found.")
            Else
                For i As Integer = 1 To hidCount
                    Console.WriteLine("hid [discovery candidate] - RF Analyzer USB (HID) 04D8:003F")
                Next
                For Each device As SerialDeviceInfo In devices
                    Dim candidate As String = If(device.IsKnownUsbBridge, " [discovery candidate]", String.Empty)
                    Dim description As String = If(String.IsNullOrWhiteSpace(device.Description),
                                                    String.Empty,
                                                    " - " & device.Description)
                    Console.WriteLine(device.Name & candidate & description)
                Next
            End If
        End Sub

        Private Sub RunEncode(ByVal options As CliOptions)
            options.EnsureOnly("code", "button", "address", "inverted", "frame-ms", "pulse", "reps", "hold-ms", "format", "help")
            If options.HasFlag("help") Then
                PrintEncodeHelp("encode")
                Return
            End If

            Dim code24 As UInteger = ResolveCode24(options)
            Dim pulse As Integer = ResolvePulseLength(options)
            Dim repetitions As Integer = ResolveRepetitions(options, pulse)
            Dim frame As Byte() = RfProtocolV1.BuildTransmitFrame(code24, pulse, repetitions)
            Dim outputFormat As OutputFormat = ParseOutputFormat(options.GetValue("format", "text"))

            WriteTransmitResult(frame, code24, pulse, repetitions, outputFormat, Nothing, False, Nothing)
        End Sub

        Private Sub RunSend(ByVal options As CliOptions, ByVal command As String)
            options.EnsureOnly("code", "button", "address", "inverted", "frame-ms", "pulse", "reps", "hold-ms", "format", "port", "baud", "write-timeout", "no-wait", "ack-timeout-ms", "help")
            If options.HasFlag("help") Then
                PrintEncodeHelp(command)
                Return
            End If

            Dim code24 As UInteger = ResolveCode24(options)
            Dim pulse As Integer = ResolvePulseLength(options)
            Dim repetitions As Integer = ResolveRepetitions(options, pulse)
            Dim frame As Byte() = RfProtocolV1.BuildTransmitFrame(code24, pulse, repetitions)
            Dim outputFormat As OutputFormat = ParseOutputFormat(options.GetValue("format", "text"))
            Dim portName As String = ResolvePortName(options)
            Dim baudRate As Integer = options.GetInteger("baud", RfProtocolV1.DefaultBaudRate, 1, Integer.MaxValue)
            Dim writeTimeout As Integer = options.GetInteger("write-timeout", 2000, 1, Integer.MaxValue)
            Dim waitForAck As Boolean = Not options.HasFlag("no-wait")
            ' The burst lasts about frame * (reps + 1) (leading sync included).
            Dim defaultAckTimeout As Integer = pulse * (repetitions + 1) + 1000
            Dim ackTimeout As Integer = options.GetInteger("ack-timeout-ms", defaultAckTimeout, 1, Integer.MaxValue)
            Dim ack As RxReport = Nothing

            Using link As IAnalyzerLink = CreateLink(portName, baudRate)
                Dim serial As SerialAnalyzerLink = TryCast(link, SerialAnalyzerLink)
                If serial IsNot Nothing Then serial.WriteTimeout = writeTimeout
                link.Open()
                link.DiscardInput()
                link.Write(frame)
                If waitForAck Then
                    ack = WaitForTransmitAck(link, code24, pulse, repetitions, ackTimeout)
                End If
                portName = link.Name
            End Using

            WriteTransmitResult(frame, code24, pulse, repetitions, outputFormat, portName, waitForAck, ack)

            If waitForAck Then
                If ack Is Nothing Then
                    Throw New TransmitNotConfirmedException(
                        "no TX ack within " & ackTimeout.ToString(CultureInfo.InvariantCulture) &
                        " ms. Firmware without TX ack (or a frame time it does not support)? Use --no-wait to skip the check.",
                        TransmitNotConfirmedException.NoAckExitCode)
                End If
                If ack.AckStatus <> RfProtocolV1.TransmitStatusOk Then
                    Throw New TransmitNotConfirmedException(
                        "the device rejected the command (status " & ack.AckStatus.ToString(CultureInfo.InvariantCulture) &
                        "): frame time or repetitions out of range. Nothing was transmitted.",
                        TransmitNotConfirmedException.RejectedExitCode)
                End If
            End If
        End Sub

        ''' <summary>
        ''' Reads until the device reports that this TX command finished (or was
        ''' rejected). RF reports that arrive meanwhile are ignored.
        ''' </summary>
        Private Function WaitForTransmitAck(ByVal link As IAnalyzerLink,
                                            ByVal code24 As UInteger,
                                            ByVal frameMilliseconds As Integer,
                                            ByVal repetitions As Integer,
                                            ByVal timeoutMilliseconds As Integer) As RxReport
            Dim parser As New RxFrameParser()
            Dim buffer(255) As Byte
            Dim timer As Stopwatch = Stopwatch.StartNew()

            While timer.ElapsedMilliseconds < timeoutMilliseconds
                Dim remaining As Long = timeoutMilliseconds - timer.ElapsedMilliseconds
                Dim bytesRead As Integer = link.Read(buffer, 0, buffer.Length, CInt(Math.Max(1L, Math.Min(100L, remaining))))
                If bytesRead <= 0 Then
                    Continue While
                End If

                For Each report As RxReport In parser.Push(buffer, 0, bytesRead)
                    If report.Kind = RxReportKind.TransmitAck AndAlso
                       report.Code24 = code24 AndAlso
                       report.AckFrameMilliseconds = frameMilliseconds AndAlso
                       report.AckRepetitions = repetitions Then
                        Return report
                    End If
                Next
            End While

            Return Nothing
        End Function

        Private Sub RunListen(ByVal options As CliOptions)
            options.EnsureOnly("port", "baud", "format", "count", "duration-ms", "read-timeout", "min-repeats", "no-stats", "help")
            If options.HasFlag("help") Then
                Console.WriteLine("Usage: RfAnalyzer.Cli listen [--port auto|COM3|hid] [--baud 250000]")
                Console.WriteLine("       [--count N] [--duration-ms N] [--format text|jsonl|hex] [--no-stats]")
                Console.WriteLine("       [--min-repeats N]  output a code only after N identical consecutive")
                Console.WriteLine("                          frames (default 2; 1 shows every frame, noise included)")
                Console.WriteLine("While listening, the identity query is repeated every 2 s: firmware 1.4")
                Console.WriteLine("receives only while a program keeps talking to it.")
                Return
            End If
            If options.Positionals.Count <> 0 Then
                Throw New CliUsageException("listen does not accept positional arguments.")
            End If

            Dim portName As String = ResolvePortName(options)
            Dim baudRate As Integer = options.GetInteger("baud", RfProtocolV1.DefaultBaudRate, 1, Integer.MaxValue)
            Dim outputFormat As OutputFormat = ParseOutputFormat(options.GetValue("format", "text"))
            Dim frameLimit As Integer = options.GetInteger("count", 0, 0, Integer.MaxValue)
            Dim durationMilliseconds As Integer = options.GetInteger("duration-ms", 0, 0, Integer.MaxValue)
            Dim readTimeout As Integer = options.GetInteger("read-timeout", 250, 1, Integer.MaxValue)
            Dim showStats As Boolean = Not options.HasFlag("no-stats")
            Dim repeatFilter As New RxRepeatFilter(options.GetInteger("min-repeats", DefaultMinimumRepeats, 1, 1000))

            Dim parser As New RxFrameParser()
            Dim receivedBytes As Long = 0
            Dim outputFrames As Long = 0
            Dim serialErrors As New SerialErrorCounters()
            Dim timer As New Stopwatch()
            Dim lastDataAtMilliseconds As Long = 0
            Dim buffer(4095) As Byte
            Dim cancelHandler As ConsoleCancelEventHandler = AddressOf OnCancelKeyPress

            Interlocked.Exchange(_cancelRequested, 0)
            AddHandler Console.CancelKeyPress, cancelHandler

            Try
                Using link As IAnalyzerLink = CreateLink(portName, baudRate)
                    Dim errorHandler As SerialErrorReceivedEventHandler =
                        Sub(sender As Object, eventArgs As SerialErrorReceivedEventArgs)
                            serialErrors.Record(eventArgs.EventType)
                        End Sub

                    Dim serial As SerialAnalyzerLink = TryCast(link, SerialAnalyzerLink)
                    If serial IsNot Nothing Then
                        AddHandler serial.ErrorReceived, errorHandler
                        serial.WriteTimeout = 1000
                    End If
                    Try
                        link.Open()
                        timer.Start()

                        ' Firmware 1.4+ receives only while the host keeps talking to
                        ' it: repeat the identity query. Older firmware just answers
                        ' it, and its reply is not an RF code.
                        Dim keepAliveAt As Long = 0
                        SendKeepAlive(link)

                        While Not IsCancellationRequested()
                            If timer.ElapsedMilliseconds - keepAliveAt >= RfProtocolV1.SessionKeepAliveMilliseconds Then
                                keepAliveAt = timer.ElapsedMilliseconds
                                SendKeepAlive(link)
                            End If
                            If durationMilliseconds > 0 AndAlso timer.ElapsedMilliseconds >= durationMilliseconds Then
                                Exit While
                            End If
                            If frameLimit > 0 AndAlso outputFrames >= frameLimit Then
                                Exit While
                            End If

                            Dim pollTimeout As Integer = CalculateReadPollTimeout(readTimeout,
                                                                                durationMilliseconds,
                                                                                timer.ElapsedMilliseconds)
                            If pollTimeout = 0 Then
                                Exit While
                            End If
                            Dim bytesRead As Integer = link.Read(buffer, 0, buffer.Length, pollTimeout)
                            If bytesRead <= 0 Then
                                ' Poll frequently so Ctrl+C and --duration-ms
                                ' remain responsive, but retain a partial frame
                                ' until the configured inter-byte timeout expires.
                                If parser.PendingByteCount > 0 AndAlso
                                   timer.ElapsedMilliseconds - lastDataAtMilliseconds >= readTimeout Then
                                    parser.FlushIncomplete()
                                End If
                                Continue While
                            End If

                            receivedBytes += bytesRead
                            lastDataAtMilliseconds = timer.ElapsedMilliseconds
                            Dim reports As IList(Of RxReport) = parser.Push(buffer, 0, bytesRead)
                            For Each report As RxReport In reports
                                If frameLimit > 0 AndAlso outputFrames >= frameLimit Then
                                    Exit For
                                End If
                                If report.Kind <> RxReportKind.RfCode Then
                                    Continue For    ' device info / TX ack are not RF codes
                                End If
                                If Not repeatFilter.Accept(report) Then
                                    Continue For    ' not yet confirmed by an identical frame
                                End If
                                WriteReceiveReport(report, outputFormat, DateTime.UtcNow, True)
                                outputFrames += 1
                            Next
                        End While
                    Finally
                        If serial IsNot Nothing Then RemoveHandler serial.ErrorReceived, errorHandler
                    End Try
                End Using
            Finally
                RemoveHandler Console.CancelKeyPress, cancelHandler
                parser.FlushIncomplete()
                timer.Stop()
                If showStats Then
                    WriteStatistics(receivedBytes,
                                    parser.ParsedFrameCount,
                                    outputFrames,
                                    repeatFilter.FilteredCount,
                                    parser.DiscardedByteCount,
                                    serialErrors,
                                    timer.ElapsedMilliseconds,
                                    outputFormat)
                End If
            End Try
        End Sub

        Private Sub RunDecode(ByVal options As CliOptions)
            options.EnsureOnly("code", "frame", "inverted", "format", "help")
            If options.HasFlag("help") Then
                Console.WriteLine("Usage: RfAnalyzer.Cli decode CODE24 [--inverted] [--format text|jsonl|hex]")
                Console.WriteLine("   or: RfAnalyzer.Cli decode --frame 'FF 55 ...' [--format text|jsonl|hex]")
                Return
            End If

            If options.Positionals.Count > 1 Then
                Throw New CliUsageException("decode accepts only one positional value.")
            End If

            Dim codeValue As String = options.GetOptionalValue("code")
            Dim frameValue As String = options.GetOptionalValue("frame")
            If options.Positionals.Count = 1 Then
                If codeValue IsNot Nothing OrElse frameValue IsNot Nothing Then
                    Throw New CliUsageException("Do not combine a positional value with --code or --frame.")
                End If
                Dim positionalBytes As Byte() = RfProtocolV1.ParseHexBytes(options.Positionals(0))
                If positionalBytes.Length = RfProtocolV1.CodeByteLength Then
                    codeValue = options.Positionals(0)
                ElseIf positionalBytes.Length = RfProtocolV1.ReceiveFrameLength Then
                    frameValue = options.Positionals(0)
                Else
                    Throw New CliUsageException("decode input must contain either 3 code bytes or a 13-byte receive frame.")
                End If
            End If

            If codeValue Is Nothing AndAlso frameValue Is Nothing Then
                Throw New CliUsageException("decode requires a code or receive frame.")
            End If
            If codeValue IsNot Nothing AndAlso frameValue IsNot Nothing Then
                Throw New CliUsageException("Use either --code or --frame, not both.")
            End If

            Dim outputFormat As OutputFormat = ParseOutputFormat(options.GetValue("format", "text"))
            Dim inverted As Boolean = options.HasFlag("inverted")

            If frameValue IsNot Nothing AndAlso inverted Then
                Throw New CliUsageException("--inverted applies to 8-channel code interpretation, not to a raw receive frame.")
            End If

            If codeValue IsNot Nothing Then
                WriteDecodedCode(RfProtocolV1.ParseCode24(codeValue), inverted, outputFormat)
            Else
                Dim report As RxReport = RfProtocolV1.ParseReceiveFrame(RfProtocolV1.ParseHexBytes(frameValue))
                WriteReceiveReport(report, outputFormat, DateTime.MinValue, False)
            End If
        End Sub

        Private Function ResolveCode24(ByVal options As CliOptions) As UInteger
            If options.Positionals.Count > 1 Then
                Throw New CliUsageException("Only one positional code is accepted.")
            End If

            Dim codeValue As String = options.GetOptionalValue("code")
            If options.Positionals.Count = 1 Then
                If codeValue IsNot Nothing Then
                    Throw New CliUsageException("Do not supply both a positional code and --code.")
                End If
                codeValue = options.Positionals(0)
            End If

            Dim buttonValue As String = options.GetOptionalValue("button")
            Dim addressValue As String = options.GetOptionalValue("address")
            If codeValue IsNot Nothing Then
                If buttonValue IsNot Nothing OrElse addressValue IsNot Nothing Then
                    Throw New CliUsageException("Use either --code or --button with --address.")
                End If
                If options.HasFlag("inverted") Then
                    Throw New CliUsageException("--inverted is only meaningful with --button and --address.")
                End If
                Return RfProtocolV1.ParseCode24(codeValue)
            End If

            If buttonValue Is Nothing Then
                Throw New CliUsageException("A code is required. Use --code HEX or --button D0..D7 with --address HEX16.")
            End If
            If addressValue Is Nothing Then
                Throw New CliUsageException("--address is required when --button is used.")
            End If

            Dim addressBytes As Byte() = RfProtocolV1.ParseHexBytes(addressValue)
            If addressBytes.Length <> 2 Then
                Throw New CliUsageException("An 8-channel address must contain exactly four hexadecimal digits.")
            End If

            Dim buttonIndex As Integer = RfProtocolV1.Parse8ChannelButton(buttonValue)
            Dim encodedButton As Byte = RfProtocolV1.Encode8ChannelButton(buttonIndex, options.HasFlag("inverted"))
            Return (CUInt(encodedButton) << 16) Or (CUInt(addressBytes(0)) << 8) Or CUInt(addressBytes(1))
        End Function

        Private Function ResolvePulseLength(ByVal options As CliOptions) As Integer
            Dim frameValue As String = options.GetOptionalValue("frame-ms")
            Dim legacyValue As String = options.GetOptionalValue("pulse")
            If frameValue IsNot Nothing AndAlso legacyValue IsNot Nothing Then
                Throw New CliUsageException("Use either --frame-ms or the legacy --pulse alias, not both.")
            End If

            Dim optionName As String = If(frameValue IsNot Nothing, "frame-ms", "pulse")
            Dim pulse As Integer
            If frameValue Is Nothing AndAlso legacyValue Is Nothing Then
                pulse = RfProtocolV1.DefaultPulseLengthMilliseconds
            Else
                pulse = ParseIntegerOption(optionName, If(frameValue, legacyValue),
                                           RfProtocolV1.MinimumFrameMilliseconds,
                                           RfProtocolV1.MaximumFrameMilliseconds)
            End If
            Return pulse
        End Function

        Private Function ResolveRepetitions(ByVal options As CliOptions, ByVal pulseLengthMilliseconds As Integer) As Integer
            Dim holdValue As String = options.GetOptionalValue("hold-ms")
            Dim repetitionsValue As String = options.GetOptionalValue("reps")
            If holdValue IsNot Nothing AndAlso repetitionsValue IsNot Nothing Then
                Throw New CliUsageException("Use either --reps or --hold-ms, not both.")
            End If

            If holdValue Is Nothing Then
                Return options.GetInteger("reps", RfProtocolV1.DefaultRepetitions, 1, RfProtocolV1.MaximumRepetitions)
            End If

            Dim holdMilliseconds As Integer = ParseIntegerOption("hold-ms", holdValue, 1, Integer.MaxValue)
            Dim repetitions As Long = CLng(Math.Ceiling(CDbl(holdMilliseconds) / CDbl(pulseLengthMilliseconds)))
            If repetitions > RfProtocolV1.MaximumRepetitions Then
                Throw New CliUsageException("--hold-ms requires more than 255 repetitions at the selected pulse length.")
            End If
            Return CInt(repetitions)
        End Function

        Private Function ResolvePortName(ByVal options As CliOptions) As String
            Dim requestedName As String = options.GetValue("port", "auto").Trim()
            If requestedName.Length = 0 Then
                Throw New CliUsageException("--port cannot be empty.")
            End If

            If Not requestedName.Equals("auto", StringComparison.OrdinalIgnoreCase) Then
                Return requestedName
            End If

            ' COM ports are probed with the identity query; the HID analyzer has its own USB ID.
            Dim hidCount As Integer = HidAnalyzerLink.FindDevices().Count
            Dim discovery As SerialDiscoveryResult = SerialDeviceDiscovery.Discover()
            If discovery.Status = SerialDiscoveryStatus.Found Then
                If hidCount = 0 Then
                    Return discovery.SelectedDevice.Name
                End If
                Throw New InvalidOperationException(
                    "An analyzer answered on " & discovery.SelectedDevice.Name &
                    " and another one is connected as HID. Choose with --port " &
                    discovery.SelectedDevice.Name & " or --port hid.")
            End If
            If hidCount > 0 AndAlso discovery.Status = SerialDiscoveryStatus.None Then
                Return HidPortName
            End If
            If hidCount > 0 Then
                Throw New InvalidOperationException(
                    discovery.Diagnostic & " An analyzer is also connected as HID: use --port hid for it, or --port COMx.")
            End If

            Throw New InvalidOperationException(
                discovery.Diagnostic & " Specify --port COMx (or --port hid) to bypass automatic discovery.")
        End Function

        Private Const HidPortName As String = "hid"

        ''' <summary>
        ''' COMx: CH340 board, or the native-USB analyzer in CDC mode.
        ''' hid: the native-USB analyzer in HID mode.
        ''' </summary>
        Private Function CreateLink(ByVal portName As String, ByVal baudRate As Integer) As IAnalyzerLink
            If Not portName.Equals(HidPortName, StringComparison.OrdinalIgnoreCase) Then
                Return New SerialAnalyzerLink(portName, baudRate)
            End If
            Dim paths As IList(Of String) = HidAnalyzerLink.FindDevices()
            If paths.Count = 0 Then
                Throw New InvalidOperationException("No analyzer connected as HID (USB 04D8:003F).")
            End If
            If paths.Count > 1 Then
                Throw New InvalidOperationException(paths.Count.ToString(CultureInfo.InvariantCulture) &
                    " analyzers are connected as HID: leave only one connected.")
            End If
            Return New HidAnalyzerLink(paths(0))
        End Function

        Private Sub SendKeepAlive(ByVal link As IAnalyzerLink)
            Dim command As Byte() = SerialDeviceDiscovery.GetLegacyProbeCommand()
            Try
                link.Write(command)
            Catch ex As TimeoutException
                ' The next keep-alive will try again.
            End Try
        End Sub

        Private Sub WriteTransmitResult(ByVal frame As Byte(),
                                        ByVal code24 As UInteger,
                                        ByVal pulse As Integer,
                                        ByVal repetitions As Integer,
                                        ByVal outputFormat As OutputFormat,
                                        ByVal portName As String,
                                        ByVal waitedForAck As Boolean,
                                        ByVal ack As RxReport)
            If outputFormat = OutputFormat.Hex Then
                Console.WriteLine(RfProtocolV1.FormatBytes(frame))
                Return
            End If

            Dim sent As Boolean = portName IsNot Nothing
            Dim acknowledged As Boolean = ack IsNot Nothing AndAlso ack.AckStatus = RfProtocolV1.TransmitStatusOk
            Dim status As String
            If Not waitedForAck Then
                status = "not-checked"
            ElseIf ack Is Nothing Then
                status = "no-ack"
            ElseIf acknowledged Then
                status = "ok"
            Else
                status = "rejected"
            End If

            If outputFormat = OutputFormat.JsonLines Then
                Console.WriteLine("{""type"":""" & If(sent, "tx-written", "tx-frame") &
                                  """,""code"":""" & RfProtocolV1.FormatCode24(code24) &
                                  """,""frame_ms"":" & pulse.ToString(CultureInfo.InvariantCulture) &
                                  ",""repetitions"":" & repetitions.ToString(CultureInfo.InvariantCulture) &
                                  ",""effective_hold_ms"":" & (pulse * repetitions).ToString(CultureInfo.InvariantCulture) &
                                  ",""frame"":""" & RfProtocolV1.FormatBytes(frame) & """" &
                                  If(sent, ",""port"":""" & JsonEscape(portName) &
                                           """,""acknowledged"":" & If(acknowledged, "true", "false") &
                                           ",""status"":""" & status & """", String.Empty) & "}")
                Return
            End If

            If sent Then
                Select Case status
                    Case "ok"
                        Console.WriteLine("TX done on " & portName & " (confirmed by the device).")
                    Case "rejected"
                        Console.WriteLine("TX rejected by the device on " & portName & ".")
                    Case "no-ack"
                        Console.WriteLine("TX written to " & portName & ", but the device did not confirm it.")
                    Case Else
                        Console.WriteLine("TX written to " & portName & " (not waiting for confirmation).")
                End Select
            Else
                Console.WriteLine("TX frame")
            End If
            Console.WriteLine("  code:        " & RfProtocolV1.FormatCode24(code24, " "))
            Console.WriteLine("  frame:       " & pulse.ToString(CultureInfo.InvariantCulture) & " ms")
            Console.WriteLine("  repetitions: " & repetitions.ToString(CultureInfo.InvariantCulture))
            Console.WriteLine("  effective:   " & (pulse * repetitions).ToString(CultureInfo.InvariantCulture) & " ms")
            Console.WriteLine("  bytes:       " & RfProtocolV1.FormatBytes(frame))
        End Sub

        Private Sub WriteDecodedCode(ByVal code24 As UInteger,
                                     ByVal inverted As Boolean,
                                     ByVal outputFormat As OutputFormat)
            Dim encodedButton As Byte = CByte((code24 >> 16) And &HFFUI)
            Dim buttonIndex As Integer
            Dim validButton As Boolean = RfProtocolV1.TryDecode8ChannelButton(encodedButton, inverted, buttonIndex)
            Dim address As UInteger = code24 And &HFFFFUI

            If outputFormat = OutputFormat.Hex Then
                Console.WriteLine(RfProtocolV1.FormatCode24(code24, " "))
            ElseIf outputFormat = OutputFormat.JsonLines Then
                Console.WriteLine("{""type"":""code24"",""code"":""" & RfProtocolV1.FormatCode24(code24) &
                                  """,""button8"":" & If(validButton, """D" & buttonIndex.ToString(CultureInfo.InvariantCulture) & """", "null") &
                                  ",""inverted"":" & If(inverted, "true", "false") &
                                  ",""address16"":""" & address.ToString("X4", CultureInfo.InvariantCulture) & """}")
            Else
                Console.WriteLine("Code:    " & RfProtocolV1.FormatCode24(code24, " "))
                Console.WriteLine("Address: " & address.ToString("X4", CultureInfo.InvariantCulture))
                Console.WriteLine("8CH:     " & If(validButton, "D" & buttonIndex.ToString(CultureInfo.InvariantCulture), "not a defined button code"))
                Console.WriteLine("Order:   " & If(inverted, "inverted", "normal"))
            End If
        End Sub

        Private Sub WriteReceiveReport(ByVal report As RxReport,
                                       ByVal outputFormat As OutputFormat,
                                       ByVal receivedAtUtc As DateTime,
                                       ByVal includeTimestamp As Boolean)
            If outputFormat = OutputFormat.Hex Then
                Console.WriteLine(RfProtocolV1.FormatBytes(report.RawFrame))
                Return
            End If

            If report.Kind = RxReportKind.DeviceInfo Then
                If outputFormat = OutputFormat.JsonLines Then
                    Console.WriteLine("{""type"":""device-info"",""protocol_version"":" & report.ProtocolVersion.ToString(CultureInfo.InvariantCulture) &
                                      ",""capabilities"":" & report.Capabilities.ToString(CultureInfo.InvariantCulture) &
                                      ",""raw"":""" & RfProtocolV1.FormatBytes(report.RawFrame) & """}")
                Else
                    Console.WriteLine("Device info: protocol v" & report.ProtocolVersion.ToString(CultureInfo.InvariantCulture) &
                                      ", capabilities 0x" & report.Capabilities.ToString("X2", CultureInfo.InvariantCulture) &
                                      " (" & RfProtocolV1.DescribeCapabilities(report.Capabilities) & ")" &
                                      " raw=" & RfProtocolV1.FormatBytes(report.RawFrame))
                End If
                Return
            End If

            If report.Kind = RxReportKind.TransmitAck Then
                Dim ok As Boolean = report.AckStatus = RfProtocolV1.TransmitStatusOk
                If outputFormat = OutputFormat.JsonLines Then
                    Console.WriteLine("{""type"":""tx-ack"",""code"":""" & RfProtocolV1.FormatCode24(report.Code24) &
                                      """,""frame_ms"":" & report.AckFrameMilliseconds.ToString(CultureInfo.InvariantCulture) &
                                      ",""repetitions"":" & report.AckRepetitions.ToString(CultureInfo.InvariantCulture) &
                                      ",""status"":""" & If(ok, "ok", "rejected") &
                                      """,""raw"":""" & RfProtocolV1.FormatBytes(report.RawFrame) & """}")
                Else
                    Console.WriteLine("TX ack: code=" & RfProtocolV1.FormatCode24(report.Code24, " ") &
                                      " frame_ms=" & report.AckFrameMilliseconds.ToString(CultureInfo.InvariantCulture) &
                                      " reps=" & report.AckRepetitions.ToString(CultureInfo.InvariantCulture) &
                                      " status=" & If(ok, "ok", "rejected") &
                                      " raw=" & RfProtocolV1.FormatBytes(report.RawFrame))
                End If
                Return
            End If

            If outputFormat = OutputFormat.JsonLines Then
                Console.WriteLine("{""type"":""rx-report""" &
                                  If(includeTimestamp, ",""received_at_utc"":""" & receivedAtUtc.ToString("o", CultureInfo.InvariantCulture) & """", String.Empty) &
                                  ",""code"":""" & RfProtocolV1.FormatCode24(report.Code24) &
                                  """,""frame_us"":" & report.FrameDurationMicroseconds.ToString(CultureInfo.InvariantCulture) &
                                  ",""gap_us"":" & report.TimeBetweenSignalsMicroseconds.ToString(CultureInfo.InvariantCulture) &
                                  ",""raw"":""" & RfProtocolV1.FormatBytes(report.RawFrame) & """}")
                Return
            End If

            Dim prefix As String = If(includeTimestamp,
                                      receivedAtUtc.ToString("o", CultureInfo.InvariantCulture) & " ",
                                      String.Empty)
            Console.WriteLine(prefix & "RX code=" & RfProtocolV1.FormatCode24(report.Code24, " ") &
                              " frame_us=" & report.FrameDurationMicroseconds.ToString(CultureInfo.InvariantCulture) &
                              " gap_us=" & report.TimeBetweenSignalsMicroseconds.ToString(CultureInfo.InvariantCulture) &
                              " raw=" & RfProtocolV1.FormatBytes(report.RawFrame))
        End Sub

        Private Sub WriteStatistics(ByVal receivedBytes As Long,
                                    ByVal parsedFrames As Long,
                                    ByVal outputFrames As Long,
                                    ByVal filteredFrames As Long,
                                    ByVal discardedBytes As Long,
                                    ByVal serialErrors As SerialErrorCounters,
                                    ByVal elapsedMilliseconds As Long,
                                    ByVal outputFormat As OutputFormat)
            If outputFormat = OutputFormat.JsonLines Then
                Console.Error.WriteLine("{""type"":""stats"",""bytes"":" & receivedBytes.ToString(CultureInfo.InvariantCulture) &
                                        ",""frames_parsed"":" & parsedFrames.ToString(CultureInfo.InvariantCulture) &
                                        ",""frames_output"":" & outputFrames.ToString(CultureInfo.InvariantCulture) &
                                        ",""frames_filtered"":" & filteredFrames.ToString(CultureInfo.InvariantCulture) &
                                        ",""discarded_bytes"":" & discardedBytes.ToString(CultureInfo.InvariantCulture) &
                                        ",""serial_errors"":" & serialErrors.Total.ToString(CultureInfo.InvariantCulture) &
                                        ",""rx_over"":" & serialErrors.RxOver.ToString(CultureInfo.InvariantCulture) &
                                        ",""overrun"":" & serialErrors.Overrun.ToString(CultureInfo.InvariantCulture) &
                                        ",""parity"":" & serialErrors.Parity.ToString(CultureInfo.InvariantCulture) &
                                        ",""frame_errors"":" & serialErrors.Frame.ToString(CultureInfo.InvariantCulture) &
                                        ",""tx_full"":" & serialErrors.TxFull.ToString(CultureInfo.InvariantCulture) &
                                        ",""other_serial_errors"":" & serialErrors.Other.ToString(CultureInfo.InvariantCulture) &
                                        ",""elapsed_ms"":" & elapsedMilliseconds.ToString(CultureInfo.InvariantCulture) & "}")
            Else
                Console.Error.WriteLine("stats bytes=" & receivedBytes.ToString(CultureInfo.InvariantCulture) &
                                        " frames_parsed=" & parsedFrames.ToString(CultureInfo.InvariantCulture) &
                                        " frames_output=" & outputFrames.ToString(CultureInfo.InvariantCulture) &
                                        " frames_filtered=" & filteredFrames.ToString(CultureInfo.InvariantCulture) &
                                        " discarded=" & discardedBytes.ToString(CultureInfo.InvariantCulture) &
                                        " serial_errors=" & serialErrors.Total.ToString(CultureInfo.InvariantCulture) &
                                        " rx_over=" & serialErrors.RxOver.ToString(CultureInfo.InvariantCulture) &
                                        " overrun=" & serialErrors.Overrun.ToString(CultureInfo.InvariantCulture) &
                                        " parity=" & serialErrors.Parity.ToString(CultureInfo.InvariantCulture) &
                                        " frame_errors=" & serialErrors.Frame.ToString(CultureInfo.InvariantCulture) &
                                        " tx_full=" & serialErrors.TxFull.ToString(CultureInfo.InvariantCulture) &
                                        " other_serial_errors=" & serialErrors.Other.ToString(CultureInfo.InvariantCulture) &
                                        " elapsed_ms=" & elapsedMilliseconds.ToString(CultureInfo.InvariantCulture))
            End If
        End Sub

        Private Function CalculateReadPollTimeout(ByVal configuredTimeout As Integer,
                                                  ByVal durationMilliseconds As Integer,
                                                  ByVal elapsedMilliseconds As Long) As Integer
            Dim pollMilliseconds As Long = Math.Min(CLng(configuredTimeout), 100L)
            If durationMilliseconds > 0 Then
                Dim remaining As Long = CLng(durationMilliseconds) - elapsedMilliseconds
                If remaining <= 0 Then
                    Return 0
                End If
                pollMilliseconds = Math.Min(pollMilliseconds, remaining)
            End If
            Return CInt(Math.Max(1L, pollMilliseconds))
        End Function

        Private Function ParseOutputFormat(ByVal value As String) As OutputFormat
            Select Case value.Trim().ToLowerInvariant()
                Case "text"
                    Return OutputFormat.Text
                Case "json", "jsonl"
                    Return OutputFormat.JsonLines
                Case "hex"
                    Return OutputFormat.Hex
                Case Else
                    Throw New CliUsageException("--format must be text, jsonl, or hex.")
            End Select
        End Function

        Private Function ParseIntegerOption(ByVal name As String,
                                            ByVal value As String,
                                            ByVal minimum As Integer,
                                            ByVal maximum As Integer) As Integer
            Dim parsed As Integer
            If Not Integer.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, parsed) OrElse
               parsed < minimum OrElse parsed > maximum Then
                Throw New CliUsageException("--" & name & " must be between " &
                                            minimum.ToString(CultureInfo.InvariantCulture) & " and " &
                                            maximum.ToString(CultureInfo.InvariantCulture) & ".")
            End If
            Return parsed
        End Function

        Private Sub OnCancelKeyPress(ByVal sender As Object, ByVal eventArgs As ConsoleCancelEventArgs)
            eventArgs.Cancel = True
            Interlocked.Exchange(_cancelRequested, 1)
        End Sub

        Private Function IsCancellationRequested() As Boolean
            Return Interlocked.CompareExchange(_cancelRequested, 0, 0) <> 0
        End Function

        Private Function JsonEscape(ByVal value As String) As String
            If value Is Nothing Then
                Return String.Empty
            End If

            Dim builder As New StringBuilder(value.Length + 8)
            For Each character As Char In value
                Select Case character
                    Case "\"c
                        builder.Append("\\")
                    Case """"c
                        builder.Append("\")
                        builder.Append(""""c)
                    Case ControlChars.Cr
                        builder.Append("\r")
                    Case ControlChars.Lf
                        builder.Append("\n")
                    Case ControlChars.Tab
                        builder.Append("\t")
                    Case Else
                        If AscW(character) < 32 Then
                            builder.Append("\u")
                            builder.Append(AscW(character).ToString("X4", CultureInfo.InvariantCulture))
                        Else
                            builder.Append(character)
                        End If
                End Select
            Next
            Return builder.ToString()
        End Function

        Private Sub PrintEncodeHelp(ByVal command As String)
            Console.WriteLine("Usage: RfAnalyzer.Cli " & command & " --code AABBCC [options]")
            Console.WriteLine("   or: RfAnalyzer.Cli " & command & " --button D0 --address AABB [--inverted] [options]")
            If command <> "encode" Then
                Console.WriteLine("       [--port auto|COM3|hid] [--baud 250000] [--write-timeout 2000]")
                Console.WriteLine("       [--no-wait] [--ack-timeout-ms N]")
            End If
            Console.WriteLine("       [--frame-ms 10..100] [--reps 1..255 | --hold-ms N]")
            Console.WriteLine("       [--pulse N is accepted as a legacy alias for --frame-ms]")
            Console.WriteLine("       [--format text|jsonl|hex]")
        End Sub

        Private Sub PrintHelp()
            Console.WriteLine("RF Analyzer command-line interface")
            Console.WriteLine()
            Console.WriteLine("Usage: RfAnalyzer.Cli COMMAND [options]")
            Console.WriteLine()
            Console.WriteLine("Commands:")
            Console.WriteLine("  help     Show this help.")
            Console.WriteLine("  version  Show the program version.")
            Console.WriteLine("  ports    List serial ports and analyzers connected as HID.")
            Console.WriteLine("  encode   Build a 7-byte transmit frame without opening a port.")
            Console.WriteLine("  send     Build and write a transmit frame. 'press' is an alias.")
            Console.WriteLine("  listen   Read and decode 13-byte receive reports until stopped.")
            Console.WriteLine("           A code is shown after 2 identical consecutive frames (--min-repeats).")
            Console.WriteLine("  decode   Decode a 24-bit code or a 13-byte receive report.")
            Console.WriteLine()
            Console.WriteLine("Serial defaults: 250000 baud, 8 data bits, no parity, 1 stop bit, no handshake.")
            Console.WriteLine("Transmit defaults: 32 ms nominal frame duration, 10 repetitions.")
            Console.WriteLine("If --port is omitted or set to auto, the device is selected by its protocol signature.")
            Console.WriteLine("Automatic discovery probes only known USB bridge candidates; --port COMx bypasses that probe.")
            Console.WriteLine("--port hid uses the native-USB analyzer in HID mode (04D8:003F); auto finds it too.")
            Console.WriteLine("send waits until the device confirms the burst has finished (--no-wait skips it).")
            Console.WriteLine()
            Console.WriteLine("Exit codes: 0 ok, 1 unexpected, 2 usage, 3 serial, 4 no TX ack, 5 TX rejected by the device.")
            Console.WriteLine()
            Console.WriteLine("Examples:")
            Console.WriteLine("  RfAnalyzer.Cli encode --code 123456 --format hex")
            Console.WriteLine("  RfAnalyzer.Cli press --button D0 --address A55A --hold-ms 320")
            Console.WriteLine("  RfAnalyzer.Cli listen --port auto --format jsonl --count 20")
            Console.WriteLine("  RfAnalyzer.Cli decode 'FF 55 12 34 56 00 00 7D 00 00 00 FA 00'")
        End Sub

        Private Enum OutputFormat
            Text
            JsonLines
            Hex
        End Enum

        Private NotInheritable Class SerialErrorCounters
            Private _rxOver As Integer
            Private _overrun As Integer
            Private _parity As Integer
            Private _frame As Integer
            Private _txFull As Integer
            Private _other As Integer

            Public Sub Record(ByVal value As SerialError)
                Select Case value
                    Case SerialError.RXOver
                        Interlocked.Increment(_rxOver)
                    Case SerialError.Overrun
                        Interlocked.Increment(_overrun)
                    Case SerialError.RXParity
                        Interlocked.Increment(_parity)
                    Case SerialError.Frame
                        Interlocked.Increment(_frame)
                    Case SerialError.TXFull
                        Interlocked.Increment(_txFull)
                    Case Else
                        Interlocked.Increment(_other)
                End Select
            End Sub

            Public ReadOnly Property RxOver As Integer
                Get
                    Return Interlocked.CompareExchange(_rxOver, 0, 0)
                End Get
            End Property

            Public ReadOnly Property Overrun As Integer
                Get
                    Return Interlocked.CompareExchange(_overrun, 0, 0)
                End Get
            End Property

            Public ReadOnly Property Parity As Integer
                Get
                    Return Interlocked.CompareExchange(_parity, 0, 0)
                End Get
            End Property

            Public ReadOnly Property Frame As Integer
                Get
                    Return Interlocked.CompareExchange(_frame, 0, 0)
                End Get
            End Property

            Public ReadOnly Property TxFull As Integer
                Get
                    Return Interlocked.CompareExchange(_txFull, 0, 0)
                End Get
            End Property

            Public ReadOnly Property Other As Integer
                Get
                    Return Interlocked.CompareExchange(_other, 0, 0)
                End Get
            End Property

            Public ReadOnly Property Total As Integer
                Get
                    Return RxOver + Overrun + Parity + Frame + TxFull + Other
                End Get
            End Property
        End Class

        Private NotInheritable Class CliUsageException
            Inherits Exception

            Public Sub New(ByVal message As String)
                MyBase.New(message)
            End Sub
        End Class

        ''' <summary>Exit code 4: no TX ack arrived in time. Exit code 5: the device rejected the command.</summary>
        Private NotInheritable Class TransmitNotConfirmedException
            Inherits Exception

            Public Const NoAckExitCode As Integer = 4
            Public Const RejectedExitCode As Integer = 5

            Private ReadOnly _exitCode As Integer

            Public Sub New(ByVal message As String, ByVal exitCode As Integer)
                MyBase.New(message)
                _exitCode = exitCode
            End Sub

            Public ReadOnly Property ExitCode As Integer
                Get
                    Return _exitCode
                End Get
            End Property
        End Class

        Private NotInheritable Class CliOptions
            Private ReadOnly _values As Dictionary(Of String, String)
            Private ReadOnly _positionals As List(Of String)

            Private Sub New()
                _values = New Dictionary(Of String, String)(StringComparer.OrdinalIgnoreCase)
                _positionals = New List(Of String)()
            End Sub

            Public ReadOnly Property Positionals As IList(Of String)
                Get
                    Return _positionals.AsReadOnly()
                End Get
            End Property

            Public Shared Function Parse(ByVal args As String(), ByVal startIndex As Integer) As CliOptions
                Dim result As New CliOptions()
                Dim index As Integer = startIndex

                While index < args.Length
                    Dim token As String = args(index)
                    If token = "--" Then
                        index += 1
                        While index < args.Length
                            result._positionals.Add(args(index))
                            index += 1
                        End While
                        Exit While
                    End If

                    If token = "-h" OrElse token = "--help" Then
                        result.AddValue("help", "true")
                        index += 1
                        Continue While
                    End If

                    If Not token.StartsWith("--", StringComparison.Ordinal) Then
                        result._positionals.Add(token)
                        index += 1
                        Continue While
                    End If

                    Dim optionText As String = token.Substring(2)
                    Dim equalsIndex As Integer = optionText.IndexOf("="c)
                    Dim name As String
                    Dim value As String

                    If equalsIndex >= 0 Then
                        name = optionText.Substring(0, equalsIndex)
                        value = optionText.Substring(equalsIndex + 1)
                    Else
                        name = optionText
                        If IsBooleanOption(name) Then
                            value = "true"
                        Else
                            index += 1
                            If index >= args.Length OrElse
                               args(index).StartsWith("--", StringComparison.Ordinal) Then
                                Throw New CliUsageException("--" & name & " requires a value.")
                            End If
                            value = args(index)
                        End If
                    End If

                    If name.Length = 0 Then
                        Throw New CliUsageException("Option name cannot be empty.")
                    End If
                    result.AddValue(name, value)
                    index += 1
                End While

                Return result
            End Function

            Public Function HasFlag(ByVal name As String) As Boolean
                Dim value As String = Nothing
                If Not _values.TryGetValue(name, value) Then
                    Return False
                End If
                If value.Equals("true", StringComparison.OrdinalIgnoreCase) OrElse value = "1" Then
                    Return True
                End If
                If value.Equals("false", StringComparison.OrdinalIgnoreCase) OrElse value = "0" Then
                    Return False
                End If
                Throw New CliUsageException("--" & name & " must be true or false.")
            End Function

            Public Function GetValue(ByVal name As String, ByVal defaultValue As String) As String
                Dim value As String = Nothing
                If _values.TryGetValue(name, value) Then
                    Return value
                End If
                Return defaultValue
            End Function

            Public Function GetOptionalValue(ByVal name As String) As String
                Dim value As String = Nothing
                If _values.TryGetValue(name, value) Then
                    Return value
                End If
                Return Nothing
            End Function

            Public Function GetInteger(ByVal name As String,
                                       ByVal defaultValue As Integer,
                                       ByVal minimum As Integer,
                                       ByVal maximum As Integer) As Integer
                Dim value As String = GetOptionalValue(name)
                If value Is Nothing Then
                    Return defaultValue
                End If
                Return ParseIntegerOption(name, value, minimum, maximum)
            End Function

            Public Sub EnsureOnly(ParamArray ByVal allowedNames As String())
                Dim allowed As New HashSet(Of String)(allowedNames, StringComparer.OrdinalIgnoreCase)
                For Each pair As KeyValuePair(Of String, String) In _values
                    If Not allowed.Contains(pair.Key) Then
                        Throw New CliUsageException("Unknown option --" & pair.Key & ".")
                    End If
                Next
            End Sub

            Private Sub AddValue(ByVal name As String, ByVal value As String)
                If _values.ContainsKey(name) Then
                    Throw New CliUsageException("Option --" & name & " was specified more than once.")
                End If
                _values.Add(name, value)
            End Sub

            Private Shared Function IsBooleanOption(ByVal name As String) As Boolean
                Return name.Equals("help", StringComparison.OrdinalIgnoreCase) OrElse
                       name.Equals("inverted", StringComparison.OrdinalIgnoreCase) OrElse
                       name.Equals("no-stats", StringComparison.OrdinalIgnoreCase)
            End Function
        End Class
    End Module
End Namespace
