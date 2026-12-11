Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.Collections.ObjectModel
Imports System.Diagnostics
Imports System.Globalization
Imports System.IO
Imports System.IO.Ports
Imports System.Management
Imports System.Text
Imports System.Text.RegularExpressions

Namespace Global.RfAnalyzer.Serial
    ''' <summary>
    ''' Overall outcome of protocol-based serial-device discovery.
    ''' Hardware identity alone never produces Found: a port must answer the
    ''' protocol probe before it can be selected.
    ''' </summary>
    Public Enum SerialDiscoveryStatus
        None = 0
        Found = 1
        Ambiguous = 2
    End Enum

    Public Enum SerialProbeState
        NotProbed = 0
        Confirmed = 1
        NoSignature = 2
        Failed = 3
    End Enum

    ''' <summary>
    ''' Metadata collected for one COM port. IsKnownUsbBridge is deliberately
    ''' based on VID/PID, not on a friendly-name substring.
    ''' </summary>
    Public NotInheritable Class SerialDeviceInfo
        Private ReadOnly _name As String
        Private ReadOnly _description As String
        Private ReadOnly _pnpDeviceId As String
        Private ReadOnly _isKnownUsbBridge As Boolean

        Public Sub New(ByVal name As String, ByVal description As String, ByVal pnpDeviceId As String)
            If String.IsNullOrWhiteSpace(name) Then
                Throw New ArgumentException("A serial device must have a port name.", "name")
            End If

            _name = name.Trim().ToUpperInvariant()
            _description = If(description, String.Empty).Trim()
            _pnpDeviceId = If(pnpDeviceId, String.Empty).Trim()
            _isKnownUsbBridge = SerialDeviceDiscovery.IsKnownUsbBridge(_pnpDeviceId)
        End Sub

        Public ReadOnly Property Name As String
            Get
                Return _name
            End Get
        End Property

        Public ReadOnly Property Description As String
            Get
                Return _description
            End Get
        End Property

        Public ReadOnly Property PnpDeviceId As String
            Get
                Return _pnpDeviceId
            End Get
        End Property

        Public ReadOnly Property IsKnownUsbBridge As Boolean
            Get
                Return _isKnownUsbBridge
            End Get
        End Property
    End Class

    Public NotInheritable Class SerialDiscoveryOptions
        Public Const DefaultProbeTimeoutMilliseconds As Integer = 500

        Private _probeTimeoutMilliseconds As Integer = DefaultProbeTimeoutMilliseconds
        Private _probeNonCandidatePorts As Boolean

        ''' <summary>
        ''' Total time allowed for one open/write/read probe operation.
        ''' </summary>
        Public Property ProbeTimeoutMilliseconds As Integer
            Get
                Return _probeTimeoutMilliseconds
            End Get
            Set(ByVal value As Integer)
                If value < 1 Then
                    Throw New ArgumentOutOfRangeException("value", "Probe timeout must be at least one millisecond.")
                End If
                _probeTimeoutMilliseconds = value
            End Set
        End Property

        ''' <summary>
        ''' False by default. Unless explicitly enabled, no probe bytes are
        ''' written to ports whose PNP identity is not a known candidate.
        ''' </summary>
        Public Property ProbeNonCandidatePorts As Boolean
            Get
                Return _probeNonCandidatePorts
            End Get
            Set(ByVal value As Boolean)
                _probeNonCandidatePorts = value
            End Set
        End Property
    End Class

    ''' <summary>
    ''' Result returned by either the built-in serial probe or a caller-supplied
    ''' probe. A probe should return Confirmed only after validating the full
    ''' device signature.
    ''' </summary>
    Public NotInheritable Class SerialProbeOutcome
        Private ReadOnly _state As SerialProbeState
        Private ReadOnly _diagnostic As String

        Public Sub New(ByVal state As SerialProbeState, ByVal diagnostic As String)
            _state = state
            _diagnostic = If(diagnostic, String.Empty)
        End Sub

        Public ReadOnly Property State As SerialProbeState
            Get
                Return _state
            End Get
        End Property

        Public ReadOnly Property Diagnostic As String
            Get
                Return _diagnostic
            End Get
        End Property

        Public Shared Function Confirmed(ByVal diagnostic As String) As SerialProbeOutcome
            Return New SerialProbeOutcome(SerialProbeState.Confirmed, diagnostic)
        End Function

        Public Shared Function NoSignature(ByVal diagnostic As String) As SerialProbeOutcome
            Return New SerialProbeOutcome(SerialProbeState.NoSignature, diagnostic)
        End Function

        Public Shared Function Failed(ByVal diagnostic As String) As SerialProbeOutcome
            Return New SerialProbeOutcome(SerialProbeState.Failed, diagnostic)
        End Function
    End Class

    Public Delegate Function SerialDeviceProbe(ByVal device As SerialDeviceInfo,
                                               ByVal timeoutMilliseconds As Integer) As SerialProbeOutcome

    Public NotInheritable Class SerialDeviceProbeResult
        Private ReadOnly _device As SerialDeviceInfo
        Private ReadOnly _state As SerialProbeState
        Private ReadOnly _diagnostic As String

        Public Sub New(ByVal device As SerialDeviceInfo,
                       ByVal state As SerialProbeState,
                       ByVal diagnostic As String)
            If device Is Nothing Then
                Throw New ArgumentNullException("device")
            End If
            _device = device
            _state = state
            _diagnostic = If(diagnostic, String.Empty)
        End Sub

        Public ReadOnly Property Device As SerialDeviceInfo
            Get
                Return _device
            End Get
        End Property

        Public ReadOnly Property State As SerialProbeState
            Get
                Return _state
            End Get
        End Property

        Public ReadOnly Property Diagnostic As String
            Get
                Return _diagnostic
            End Get
        End Property
    End Class

    Public NotInheritable Class SerialDiscoveryResult
        Private ReadOnly _status As SerialDiscoveryStatus
        Private ReadOnly _selectedDevice As SerialDeviceInfo
        Private ReadOnly _ports As ReadOnlyCollection(Of SerialDeviceInfo)
        Private ReadOnly _confirmedDevices As ReadOnlyCollection(Of SerialDeviceInfo)
        Private ReadOnly _probeResults As ReadOnlyCollection(Of SerialDeviceProbeResult)
        Private ReadOnly _diagnostic As String

        Friend Sub New(ByVal status As SerialDiscoveryStatus,
                       ByVal selectedDevice As SerialDeviceInfo,
                       ByVal ports As IList(Of SerialDeviceInfo),
                       ByVal confirmedDevices As IList(Of SerialDeviceInfo),
                       ByVal probeResults As IList(Of SerialDeviceProbeResult),
                       ByVal diagnostic As String)
            _status = status
            _selectedDevice = selectedDevice
            _ports = New ReadOnlyCollection(Of SerialDeviceInfo)(New List(Of SerialDeviceInfo)(ports))
            _confirmedDevices = New ReadOnlyCollection(Of SerialDeviceInfo)(New List(Of SerialDeviceInfo)(confirmedDevices))
            _probeResults = New ReadOnlyCollection(Of SerialDeviceProbeResult)(New List(Of SerialDeviceProbeResult)(probeResults))
            _diagnostic = If(diagnostic, String.Empty)
        End Sub

        Public ReadOnly Property Status As SerialDiscoveryStatus
            Get
                Return _status
            End Get
        End Property

        ''' <summary>
        ''' Non-Nothing only when Status is Found.
        ''' </summary>
        Public ReadOnly Property SelectedDevice As SerialDeviceInfo
            Get
                Return _selectedDevice
            End Get
        End Property

        Public ReadOnly Property Ports As IList(Of SerialDeviceInfo)
            Get
                Return _ports
            End Get
        End Property

        Public ReadOnly Property ConfirmedDevices As IList(Of SerialDeviceInfo)
            Get
                Return _confirmedDevices
            End Get
        End Property

        Public ReadOnly Property ProbeResults As IList(Of SerialDeviceProbeResult)
            Get
                Return _probeResults
            End Get
        End Property

        Public ReadOnly Property Diagnostic As String
            Get
                Return _diagnostic
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Enumerates, ranks, and protocol-probes serial ports. The default safety
    ''' policy only probes the listed CH340 VID/PID candidates.
    ''' </summary>
    Public NotInheritable Class SerialDeviceDiscovery
        Public Const ProbeBaudRate As Integer = 250000
        Public Const ProbeDataBits As Integer = 8
        Public Const ProbeCommandLength As Integer = 7
        Public Const ProbeResponseLength As Integer = 13

        ' VID/PID pairs probed by default: the CH340 bridge of the current board
        ' and the native-USB (CDC) prototype on the PIC16F1455. The 04D8:000A
        ' pair is Microchip's CDC demo ID, provisional until the board gets its own.
        Private Shared ReadOnly KnownUsbIds As String()() = New String()() {
            New String() {"VID_1A86", "PID_7523"},
            New String() {"VID_1A86", "PID_7522"},
            New String() {"VID_04D8", "PID_000A"}
        }

        ' Kept in one place because this is a compatibility probe and may need
        ' to change alongside a future firmware protocol revision.
        Private Shared ReadOnly LegacyProbeCommand As Byte() = New Byte() {
            &HFF, &H55, &H52, &H46, &H41, &H0, &H0
        }
        Private Shared ReadOnly LegacyProbeResponse As Byte() = New Byte() {
            &HFF, &H55, &H52, &H46, &H41, &H52, &H46, &H41, &H1, &H0, &H0, &H0, &H1
        }

        Private Sub New()
        End Sub

        Public Shared Function GetLegacyProbeCommand() As Byte()
            Return CType(LegacyProbeCommand.Clone(), Byte())
        End Function

        Public Shared Function GetExpectedLegacyProbeResponse() As Byte()
            Return CType(LegacyProbeResponse.Clone(), Byte())
        End Function

        Public Shared Function IsKnownUsbBridge(ByVal pnpDeviceId As String) As Boolean
            If String.IsNullOrEmpty(pnpDeviceId) Then
                Return False
            End If

            Dim normalized As String = pnpDeviceId.ToUpperInvariant()
            For Each pair As String() In KnownUsbIds
                If normalized.IndexOf(pair(0), StringComparison.Ordinal) >= 0 AndAlso
                   normalized.IndexOf(pair(1), StringComparison.Ordinal) >= 0 Then
                    Return True
                End If
            Next
            Return False
        End Function

        ''' <summary>
        ''' Returns 100 for a known VID/PID candidate and zero otherwise. The
        ''' score only controls probe order; it is never proof of device type.
        ''' </summary>
        Public Shared Function CandidateScore(ByVal device As SerialDeviceInfo) As Integer
            If device Is Nothing Then
                Throw New ArgumentNullException("device")
            End If
            Return If(device.IsKnownUsbBridge, 100, 0)
        End Function

        Public Shared Function RankPorts(ByVal devices As IEnumerable(Of SerialDeviceInfo)) As IList(Of SerialDeviceInfo)
            If devices Is Nothing Then
                Throw New ArgumentNullException("devices")
            End If

            Dim unique As New Dictionary(Of String, SerialDeviceInfo)(StringComparer.OrdinalIgnoreCase)
            For Each device As SerialDeviceInfo In devices
                If device Is Nothing Then
                    Throw New ArgumentException("The device collection cannot contain Nothing.", "devices")
                End If
                If Not unique.ContainsKey(device.Name) Then
                    unique.Add(device.Name, device)
                End If
            Next

            Dim ranked As New List(Of SerialDeviceInfo)(unique.Values)
            ranked.Sort(AddressOf CompareDevices)
            Return New ReadOnlyCollection(Of SerialDeviceInfo)(ranked)
        End Function

        ''' <summary>
        ''' Enumerates COM ports through WMI and augments the result with any
        ''' names exposed by SerialPort that WMI did not return.
        ''' </summary>
        Public Shared Function EnumeratePorts() As IList(Of SerialDeviceInfo)
            Dim ignoredDiagnostic As String = Nothing
            Return EnumeratePorts(ignoredDiagnostic)
        End Function

        Public Shared Function EnumeratePorts(ByRef diagnostic As String) As IList(Of SerialDeviceInfo)
            Dim devices As New Dictionary(Of String, SerialDeviceInfo)(StringComparer.OrdinalIgnoreCase)
            Dim warnings As New List(Of String)()

            Try
                Using searcher As New ManagementObjectSearcher(
                    "SELECT Name, Description, PNPDeviceID FROM Win32_PnPEntity WHERE Name LIKE '%(COM%'")
                    searcher.Options.Timeout = TimeSpan.FromSeconds(2)
                    Using rows As ManagementObjectCollection = searcher.Get()
                        For Each row As ManagementBaseObject In rows
                            Dim displayName As String = ReadWmiString(row, "Name")
                            Dim portName As String = ExtractPortName(displayName)
                            If String.IsNullOrEmpty(portName) Then
                                Continue For
                            End If

                            Dim description As String = ReadWmiString(row, "Description")
                            If String.IsNullOrEmpty(description) Then
                                description = displayName
                            End If
                            Dim pnpDeviceId As String = ReadWmiString(row, "PNPDeviceID")
                            MergeDevice(devices, New SerialDeviceInfo(portName, description, pnpDeviceId))
                        Next
                    End Using
                End Using
            Catch ex As Exception
                warnings.Add("WMI serial-port enumeration failed: " & ex.Message)
            End Try

            Try
                For Each portName As String In SerialPort.GetPortNames()
                    If Not String.IsNullOrWhiteSpace(portName) Then
                        MergeDevice(devices, New SerialDeviceInfo(portName, String.Empty, String.Empty))
                    End If
                Next
            Catch ex As Exception
                warnings.Add("SerialPort name enumeration failed: " & ex.Message)
            End Try

            diagnostic = String.Join(" ", warnings.ToArray())
            Return RankPorts(devices.Values)
        End Function

        Public Shared Function Discover() As SerialDiscoveryResult
            Return Discover(New SerialDiscoveryOptions())
        End Function

        Public Shared Function Discover(ByVal options As SerialDiscoveryOptions) As SerialDiscoveryResult
            Return Discover(AddressOf ProbeLegacyProtocol, options)
        End Function

        Public Shared Function Discover(ByVal probe As SerialDeviceProbe,
                                        ByVal options As SerialDiscoveryOptions) As SerialDiscoveryResult
            Dim enumerationDiagnostic As String = Nothing
            Dim devices As IList(Of SerialDeviceInfo) = EnumeratePorts(enumerationDiagnostic)
            Return DiscoverCore(devices, probe, options, enumerationDiagnostic)
        End Function

        ''' <summary>
        ''' Testable overload for callers that already have port metadata. The
        ''' safety policy is still enforced before invoking the supplied probe.
        ''' </summary>
        Public Shared Function Discover(ByVal devices As IEnumerable(Of SerialDeviceInfo),
                                        ByVal probe As SerialDeviceProbe,
                                        ByVal options As SerialDiscoveryOptions) As SerialDiscoveryResult
            Return DiscoverCore(devices, probe, options, String.Empty)
        End Function

        Private Shared Function DiscoverCore(ByVal devices As IEnumerable(Of SerialDeviceInfo),
                                             ByVal probe As SerialDeviceProbe,
                                             ByVal options As SerialDiscoveryOptions,
                                             ByVal diagnosticPrefix As String) As SerialDiscoveryResult
            If devices Is Nothing Then
                Throw New ArgumentNullException("devices")
            End If
            If probe Is Nothing Then
                Throw New ArgumentNullException("probe")
            End If
            If options Is Nothing Then
                Throw New ArgumentNullException("options")
            End If

            Dim ranked As IList(Of SerialDeviceInfo) = RankPorts(devices)
            Dim probeResults As New List(Of SerialDeviceProbeResult)()

            For Each device As SerialDeviceInfo In ranked
                If Not device.IsKnownUsbBridge AndAlso Not options.ProbeNonCandidatePorts Then
                    probeResults.Add(New SerialDeviceProbeResult(
                        device,
                        SerialProbeState.NotProbed,
                        "Skipped by safety policy because the port is not a known VID/PID candidate."))
                    Continue For
                End If

                Dim outcome As SerialProbeOutcome = Nothing
                Try
                    outcome = probe(device, options.ProbeTimeoutMilliseconds)
                Catch ex As Exception
                    outcome = SerialProbeOutcome.Failed(
                        "Probe raised " & ex.GetType().Name & ": " & ex.Message)
                End Try

                If outcome Is Nothing Then
                    outcome = SerialProbeOutcome.Failed("Probe returned Nothing.")
                ElseIf outcome.State = SerialProbeState.NotProbed Then
                    outcome = SerialProbeOutcome.Failed("An invoked probe returned the invalid NotProbed state.")
                End If

                probeResults.Add(New SerialDeviceProbeResult(device, outcome.State, outcome.Diagnostic))
            Next

            Return SelectResultCore(ranked, probeResults, diagnosticPrefix)
        End Function

        ''' <summary>
        ''' Pure selection step. One confirmation yields Found, no confirmation
        ''' yields None, and two or more distinct confirmed ports yield
        ''' Ambiguous. Candidate VID/PID status never substitutes for a probe.
        ''' </summary>
        Public Shared Function SelectResult(ByVal devices As IEnumerable(Of SerialDeviceInfo),
                                            ByVal probeResults As IEnumerable(Of SerialDeviceProbeResult)) As SerialDiscoveryResult
            If devices Is Nothing Then
                Throw New ArgumentNullException("devices")
            End If
            If probeResults Is Nothing Then
                Throw New ArgumentNullException("probeResults")
            End If

            Dim results As New List(Of SerialDeviceProbeResult)()
            For Each result As SerialDeviceProbeResult In probeResults
                If result Is Nothing Then
                    Throw New ArgumentException("The probe-results collection cannot contain Nothing.", "probeResults")
                End If
                results.Add(result)
            Next
            Return SelectResultCore(RankPorts(devices), results, String.Empty)
        End Function

        Private Shared Function SelectResultCore(ByVal rankedDevices As IList(Of SerialDeviceInfo),
                                                 ByVal probeResults As IList(Of SerialDeviceProbeResult),
                                                 ByVal diagnosticPrefix As String) As SerialDiscoveryResult
            Dim confirmed As New List(Of SerialDeviceInfo)()
            Dim confirmedNames As New HashSet(Of String)(StringComparer.OrdinalIgnoreCase)
            For Each result As SerialDeviceProbeResult In probeResults
                If result.State = SerialProbeState.Confirmed AndAlso confirmedNames.Add(result.Device.Name) Then
                    confirmed.Add(result.Device)
                End If
            Next
            confirmed.Sort(AddressOf CompareDevices)

            Dim status As SerialDiscoveryStatus
            Dim selected As SerialDeviceInfo = Nothing
            Dim selectionDiagnostic As String

            If confirmed.Count = 1 Then
                status = SerialDiscoveryStatus.Found
                selected = confirmed(0)
                selectionDiagnostic = "Confirmed RF Analyzer protocol signature on " & selected.Name & "."
            ElseIf confirmed.Count > 1 Then
                status = SerialDiscoveryStatus.Ambiguous
                selectionDiagnostic = "Multiple ports returned the RF Analyzer protocol signature: " &
                                      JoinDeviceNames(confirmed) & ". Select a port explicitly."
            Else
                status = SerialDiscoveryStatus.None
                If rankedDevices.Count = 0 Then
                    selectionDiagnostic = "No serial ports were found."
                Else
                    Dim attempted As Integer = 0
                    Dim skipped As Integer = 0
                    Dim failed As Integer = 0
                    For Each result As SerialDeviceProbeResult In probeResults
                        Select Case result.State
                            Case SerialProbeState.NotProbed
                                skipped += 1
                            Case SerialProbeState.Failed
                                attempted += 1
                                failed += 1
                            Case Else
                                attempted += 1
                        End Select
                    Next

                    selectionDiagnostic = "No port returned the RF Analyzer protocol signature. " &
                                          attempted.ToString(CultureInfo.InvariantCulture) & " probed, " &
                                          skipped.ToString(CultureInfo.InvariantCulture) & " skipped"
                    If failed > 0 Then
                        selectionDiagnostic &= ", " & failed.ToString(CultureInfo.InvariantCulture) & " failed"
                    End If
                    selectionDiagnostic &= "."
                End If
            End If

            Dim diagnostic As String = selectionDiagnostic
            If Not String.IsNullOrWhiteSpace(diagnosticPrefix) Then
                diagnostic = diagnosticPrefix.Trim() & " " & diagnostic
            End If

            Return New SerialDiscoveryResult(status,
                                             selected,
                                             rankedDevices,
                                             confirmed,
                                             probeResults,
                                             diagnostic)
        End Function

        ''' <summary>
        ''' Opens one port as 250000 8N1, sends the compatibility probe, and
        ''' validates the complete 13-byte response. The port is closed in the
        ''' Finally block on every path.
        ''' </summary>
        Public Shared Function ProbeLegacyProtocol(ByVal device As SerialDeviceInfo,
                                                   ByVal timeoutMilliseconds As Integer) As SerialProbeOutcome
            If device Is Nothing Then
                Throw New ArgumentNullException("device")
            End If
            If timeoutMilliseconds < 1 Then
                Throw New ArgumentOutOfRangeException("timeoutMilliseconds")
            End If

            Dim port As SerialPort = Nothing
            Try
                port = New SerialPort(device.Name,
                                      ProbeBaudRate,
                                      Parity.None,
                                      ProbeDataBits,
                                      StopBits.One)
                port.Handshake = Handshake.None
                port.DtrEnable = False
                port.RtsEnable = False
                port.ReadTimeout = Math.Max(1, Math.Min(50, timeoutMilliseconds))
                port.WriteTimeout = timeoutMilliseconds
                port.Open()
                port.DiscardInBuffer()
                port.DiscardOutBuffer()

                Dim command As Byte() = GetLegacyProbeCommand()
                Dim timer As Stopwatch = Stopwatch.StartNew()
                port.Write(command, 0, command.Length)

                Dim matchedBytes As Integer = 0
                Dim receivedBytes As Integer = 0
                Do
                    Dim remaining As Integer = timeoutMilliseconds - CInt(Math.Min(Integer.MaxValue, timer.ElapsedMilliseconds))
                    If remaining <= 0 Then
                        Exit Do
                    End If
                    port.ReadTimeout = Math.Max(1, Math.Min(50, remaining))

                    Try
                        Dim value As Integer = port.ReadByte()
                        If value < 0 Then
                            Continue Do
                        End If
                        receivedBytes += 1
                        matchedBytes = AdvanceSignatureMatch(matchedBytes, CByte(value))
                        If matchedBytes = LegacyProbeResponse.Length Then
                            Return SerialProbeOutcome.Confirmed(
                                "Received the complete RF Analyzer protocol signature from " & device.Name & ".")
                        End If
                    Catch ex As TimeoutException
                        ' A short read timeout lets the total-operation timer be
                        ' checked without treating silence as an I/O failure.
                    End Try
                Loop

                Return SerialProbeOutcome.NoSignature(
                    "Timed out without a complete RF Analyzer signature (" &
                    receivedBytes.ToString(CultureInfo.InvariantCulture) & " bytes received).")
            Catch ex As UnauthorizedAccessException
                Return SerialProbeOutcome.Failed("Access denied opening " & device.Name & ": " & ex.Message)
            Catch ex As IOException
                Return SerialProbeOutcome.Failed("I/O error probing " & device.Name & ": " & ex.Message)
            Catch ex As InvalidOperationException
                Return SerialProbeOutcome.Failed("Serial-port error probing " & device.Name & ": " & ex.Message)
            Catch ex As ArgumentException
                Return SerialProbeOutcome.Failed("Invalid serial-port configuration for " & device.Name & ": " & ex.Message)
            Finally
                If port IsNot Nothing Then
                    Try
                        If port.IsOpen Then
                            port.Close()
                        End If
                    Catch
                        ' Discovery diagnostics already describe the probe
                        ' outcome. A close failure must not hide that outcome.
                    Finally
                        port.Dispose()
                    End Try
                End If
            End Try
        End Function

        ''' <summary>
        ''' Pure response matcher. Leading or trailing serial noise is allowed,
        ''' but every byte of the expected signature must be contiguous.
        ''' </summary>
        Public Shared Function MatchesLegacyProbeResponse(ByVal data As Byte()) As Boolean
            If data Is Nothing OrElse data.Length < LegacyProbeResponse.Length Then
                Return False
            End If

            Dim matchedBytes As Integer = 0
            For Each value As Byte In data
                matchedBytes = AdvanceSignatureMatch(matchedBytes, value)
                If matchedBytes = LegacyProbeResponse.Length Then
                    Return True
                End If
            Next
            Return False
        End Function

        Private Shared Function AdvanceSignatureMatch(ByVal matchedBytes As Integer, ByVal value As Byte) As Integer
            Dim isCapabilityByte As Boolean = matchedBytes = LegacyProbeResponse.Length - 1
            If (isCapabilityByte AndAlso (value And LegacyProbeResponse(matchedBytes)) <> 0) OrElse
               (Not isCapabilityByte AndAlso value = LegacyProbeResponse(matchedBytes)) Then
                Return matchedBytes + 1
            End If

            ' The only proper prefix worth retaining after a mismatch is the
            ' initial FF byte; the expected response contains no other FF.
            Return If(value = LegacyProbeResponse(0), 1, 0)
        End Function

        Private Shared Function CompareDevices(ByVal left As SerialDeviceInfo, ByVal right As SerialDeviceInfo) As Integer
            Dim scoreComparison As Integer = CandidateScore(right).CompareTo(CandidateScore(left))
            If scoreComparison <> 0 Then
                Return scoreComparison
            End If

            Dim leftOrdinal As Integer = GetComOrdinal(left.Name)
            Dim rightOrdinal As Integer = GetComOrdinal(right.Name)
            Dim ordinalComparison As Integer = leftOrdinal.CompareTo(rightOrdinal)
            If ordinalComparison <> 0 Then
                Return ordinalComparison
            End If
            Return StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name)
        End Function

        Private Shared Function GetComOrdinal(ByVal portName As String) As Integer
            Dim match As Match = Regex.Match(portName, "^COM([0-9]+)$", RegexOptions.IgnoreCase Or RegexOptions.CultureInvariant)
            Dim ordinal As Integer
            If match.Success AndAlso Integer.TryParse(match.Groups(1).Value,
                                                      NumberStyles.None,
                                                      CultureInfo.InvariantCulture,
                                                      ordinal) Then
                Return ordinal
            End If
            Return Integer.MaxValue
        End Function

        Private Shared Function ExtractPortName(ByVal displayName As String) As String
            If String.IsNullOrWhiteSpace(displayName) Then
                Return String.Empty
            End If

            Dim match As Match = Regex.Match(displayName,
                                             "\((COM[0-9]+)\)",
                                             RegexOptions.IgnoreCase Or RegexOptions.CultureInvariant)
            If Not match.Success Then
                match = Regex.Match(displayName,
                                    "\b(COM[0-9]+)\b",
                                    RegexOptions.IgnoreCase Or RegexOptions.CultureInvariant)
            End If
            If Not match.Success Then
                Return String.Empty
            End If
            Return match.Groups(1).Value.ToUpperInvariant()
        End Function

        Private Shared Function ReadWmiString(ByVal row As ManagementBaseObject, ByVal propertyName As String) As String
            Dim value As Object = row(propertyName)
            Return If(value Is Nothing, String.Empty, Convert.ToString(value, CultureInfo.InvariantCulture))
        End Function

        Private Shared Sub MergeDevice(ByVal devices As IDictionary(Of String, SerialDeviceInfo),
                                       ByVal incoming As SerialDeviceInfo)
            Dim existing As SerialDeviceInfo = Nothing
            If Not devices.TryGetValue(incoming.Name, existing) Then
                devices.Add(incoming.Name, incoming)
                Return
            End If

            Dim description As String = If(Not String.IsNullOrEmpty(existing.Description),
                                           existing.Description,
                                           incoming.Description)
            Dim pnpDeviceId As String = If(Not String.IsNullOrEmpty(existing.PnpDeviceId),
                                           existing.PnpDeviceId,
                                           incoming.PnpDeviceId)
            devices(incoming.Name) = New SerialDeviceInfo(incoming.Name, description, pnpDeviceId)
        End Sub

        Private Shared Function JoinDeviceNames(ByVal devices As IEnumerable(Of SerialDeviceInfo)) As String
            Dim names As New List(Of String)()
            For Each device As SerialDeviceInfo In devices
                names.Add(device.Name)
            Next
            Return String.Join(", ", names.ToArray())
        End Function
    End Class
End Namespace
