Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports RfAnalyzer.Serial

Namespace Global.RfAnalyzer.Serial.Tests
    ''' <summary>
    ''' Dependency-free tests for the pure discovery policy. RunAll performs no
    ''' WMI enumeration and opens no serial ports.
    ''' </summary>
    Public Module SerialDeviceDiscoveryTests
        Public Sub RunAll()
            TestKnownUsbIdentities()
            TestCandidateRanking()
            TestFoundSelectionRequiresProbe()
            TestNoneSelection()
            TestAmbiguousSelection()
            TestSafeProbePolicy()
            TestResponseMatching()
        End Sub

        Private Sub TestKnownUsbIdentities()
            AssertTrue(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1A86&PID_7522\ABC"))
            AssertTrue(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1A86&PID_7523\ABC"))
            AssertTrue(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_04D8&PID_000A\5&1"))   ' native-USB prototype
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_04D8&PID_E51A\MURF"))  ' MuRF, not an analyzer
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1A86&PID_000A\ABC"))
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("usb\vid_1a86&pid_5523\abc"))
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1A86&PID_55D4\ABC"))
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1A86&PID_1234\ABC"))
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("USB\VID_1234&PID_7523\ABC"))
            AssertFalse(SerialDeviceDiscovery.IsKnownUsbBridge("CH340 USB-SERIAL"))
        End Sub

        Private Sub TestCandidateRanking()
            Dim devices As SerialDeviceInfo() = New SerialDeviceInfo() {
                Device("COM10", False),
                Device("COM8", True),
                Device("COM2", False),
                Device("COM3", True)
            }

            Dim ranked As IList(Of SerialDeviceInfo) = SerialDeviceDiscovery.RankPorts(devices)
            AssertEqual(4, ranked.Count)
            AssertEqual("COM3", ranked(0).Name)
            AssertEqual("COM8", ranked(1).Name)
            AssertEqual("COM2", ranked(2).Name)
            AssertEqual("COM10", ranked(3).Name)
            AssertEqual(100, SerialDeviceDiscovery.CandidateScore(ranked(0)))
            AssertEqual(0, SerialDeviceDiscovery.CandidateScore(ranked(2)))
        End Sub

        Private Sub TestFoundSelectionRequiresProbe()
            Dim known As SerialDeviceInfo = Device("COM4", True)
            Dim other As SerialDeviceInfo = Device("COM7", False)

            Dim unconfirmed As SerialDiscoveryResult = SerialDeviceDiscovery.SelectResult(
                New SerialDeviceInfo() {known, other},
                New SerialDeviceProbeResult() {
                    New SerialDeviceProbeResult(known, SerialProbeState.NoSignature, "wrong response")
                })
            AssertEqual(SerialDiscoveryStatus.None, unconfirmed.Status)
            AssertNothing(unconfirmed.SelectedDevice)

            Dim confirmed As SerialDiscoveryResult = SerialDeviceDiscovery.SelectResult(
                New SerialDeviceInfo() {known, other},
                New SerialDeviceProbeResult() {
                    New SerialDeviceProbeResult(known, SerialProbeState.Confirmed, "signature matched"),
                    New SerialDeviceProbeResult(other, SerialProbeState.NotProbed, "safe skip")
                })
            AssertEqual(SerialDiscoveryStatus.Found, confirmed.Status)
            AssertSame(known, confirmed.SelectedDevice)
            AssertEqual(1, confirmed.ConfirmedDevices.Count)
        End Sub

        Private Sub TestNoneSelection()
            Dim first As SerialDeviceInfo = Device("COM5", True)
            Dim result As SerialDiscoveryResult = SerialDeviceDiscovery.SelectResult(
                New SerialDeviceInfo() {first},
                New SerialDeviceProbeResult() {
                    New SerialDeviceProbeResult(first, SerialProbeState.Failed, "busy")
                })

            AssertEqual(SerialDiscoveryStatus.None, result.Status)
            AssertNothing(result.SelectedDevice)
            AssertEqual(0, result.ConfirmedDevices.Count)
            AssertContains(result.Diagnostic, "No port returned")
        End Sub

        Private Sub TestAmbiguousSelection()
            Dim first As SerialDeviceInfo = Device("COM9", True)
            Dim second As SerialDeviceInfo = Device("COM6", True)
            Dim result As SerialDiscoveryResult = SerialDeviceDiscovery.SelectResult(
                New SerialDeviceInfo() {first, second},
                New SerialDeviceProbeResult() {
                    New SerialDeviceProbeResult(first, SerialProbeState.Confirmed, "ok"),
                    New SerialDeviceProbeResult(second, SerialProbeState.Confirmed, "ok")
                })

            AssertEqual(SerialDiscoveryStatus.Ambiguous, result.Status)
            AssertNothing(result.SelectedDevice)
            AssertEqual(2, result.ConfirmedDevices.Count)
            AssertEqual("COM6", result.ConfirmedDevices(0).Name)
            AssertEqual("COM9", result.ConfirmedDevices(1).Name)
        End Sub

        Private Sub TestSafeProbePolicy()
            Dim known As SerialDeviceInfo = Device("COM11", True)
            Dim other As SerialDeviceInfo = Device("COM12", False)
            Dim calls As New List(Of String)()
            Dim fakeProbe As SerialDeviceProbe =
                Function(device As SerialDeviceInfo, timeoutMilliseconds As Integer) As SerialProbeOutcome
                    calls.Add(device.Name)
                    Return SerialProbeOutcome.NoSignature(timeoutMilliseconds.ToString())
                End Function

            Dim safeOptions As New SerialDiscoveryOptions()
            Dim safeResult As SerialDiscoveryResult = SerialDeviceDiscovery.Discover(
                New SerialDeviceInfo() {other, known}, fakeProbe, safeOptions)
            AssertEqual(1, calls.Count)
            AssertEqual("COM11", calls(0))
            AssertEqual(SerialProbeState.NotProbed, ProbeFor(safeResult, "COM12").State)

            calls.Clear()
            Dim explicitOptions As New SerialDiscoveryOptions()
            explicitOptions.ProbeNonCandidatePorts = True
            SerialDeviceDiscovery.Discover(New SerialDeviceInfo() {other, known}, fakeProbe, explicitOptions)
            AssertEqual(2, calls.Count)
            AssertEqual("COM11", calls(0))
            AssertEqual("COM12", calls(1))
        End Sub

        Private Sub TestResponseMatching()
            Dim expected As Byte() = SerialDeviceDiscovery.GetExpectedLegacyProbeResponse()
            Dim literalResponse As Byte() = New Byte() {
                &HFF, &H55, &H52, &H46, &H41, &H52, &H46, &H41, &H1, &H0, &H0, &H0, &H1
            }
            AssertBytes(literalResponse, expected)
            AssertTrue(SerialDeviceDiscovery.MatchesLegacyProbeResponse(expected))

            Dim noisy(expected.Length + 3) As Byte
            noisy(0) = &H10
            noisy(1) = &H20
            Array.Copy(expected, 0, noisy, 2, expected.Length)
            noisy(noisy.Length - 1) = &H30
            AssertTrue(SerialDeviceDiscovery.MatchesLegacyProbeResponse(noisy))

            Dim truncated(expected.Length - 2) As Byte
            Array.Copy(expected, truncated, truncated.Length)
            AssertFalse(SerialDeviceDiscovery.MatchesLegacyProbeResponse(truncated))

            Dim changed As Byte() = CType(expected.Clone(), Byte())
            changed(changed.Length - 1) = 0
            AssertFalse(SerialDeviceDiscovery.MatchesLegacyProbeResponse(changed))

            Dim extendedCapabilities As Byte() = CType(expected.Clone(), Byte())
            extendedCapabilities(extendedCapabilities.Length - 1) = 3
            AssertTrue(SerialDeviceDiscovery.MatchesLegacyProbeResponse(extendedCapabilities))

            Dim command As Byte() = SerialDeviceDiscovery.GetLegacyProbeCommand()
            AssertBytes(New Byte() {&HFF, &H55, &H52, &H46, &H41, &H0, &H0}, command)
            command(0) = 0
            AssertEqual(CByte(&HFF), SerialDeviceDiscovery.GetLegacyProbeCommand()(0))
        End Sub

        Private Function Device(ByVal name As String, ByVal known As Boolean) As SerialDeviceInfo
            Dim pnpId As String = If(known,
                                     "USB\VID_1A86&PID_7523\TEST",
                                     "USB\VID_1234&PID_5678\TEST")
            Return New SerialDeviceInfo(name, "Test port", pnpId)
        End Function

        Private Function ProbeFor(ByVal result As SerialDiscoveryResult,
                                  ByVal portName As String) As SerialDeviceProbeResult
            For Each probe As SerialDeviceProbeResult In result.ProbeResults
                If String.Equals(probe.Device.Name, portName, StringComparison.OrdinalIgnoreCase) Then
                    Return probe
                End If
            Next
            Throw New Exception("Missing probe result for " & portName & ".")
        End Function

        Private Sub AssertEqual(ByVal expected As SerialDiscoveryStatus, ByVal actual As SerialDiscoveryStatus)
            If expected <> actual Then
                Throw New Exception("Expected discovery status " & expected.ToString() & " but got " & actual.ToString() & ".")
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As SerialProbeState, ByVal actual As SerialProbeState)
            If expected <> actual Then
                Throw New Exception("Expected probe state " & expected.ToString() & " but got " & actual.ToString() & ".")
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As Integer, ByVal actual As Integer)
            If expected <> actual Then
                Throw New Exception("Expected " & expected.ToString() & " but got " & actual.ToString() & ".")
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As Byte, ByVal actual As Byte)
            If expected <> actual Then
                Throw New Exception("Expected byte " & expected.ToString("X2") & " but got " & actual.ToString("X2") & ".")
            End If
        End Sub

        Private Sub AssertEqual(ByVal expected As String, ByVal actual As String)
            If Not String.Equals(expected, actual, StringComparison.Ordinal) Then
                Throw New Exception("Expected '" & expected & "' but got '" & actual & "'.")
            End If
        End Sub

        Private Sub AssertBytes(ByVal expected As Byte(), ByVal actual As Byte())
            AssertEqual(expected.Length, actual.Length)
            For index As Integer = 0 To expected.Length - 1
                If expected(index) <> actual(index) Then
                    Throw New Exception("Expected byte " & expected(index).ToString("X2") &
                                        " at index " & index.ToString() &
                                        " but got " & actual(index).ToString("X2") & ".")
                End If
            Next
        End Sub

        Private Sub AssertTrue(ByVal value As Boolean)
            If Not value Then
                Throw New Exception("Expected True but got False.")
            End If
        End Sub

        Private Sub AssertFalse(ByVal value As Boolean)
            If value Then
                Throw New Exception("Expected False but got True.")
            End If
        End Sub

        Private Sub AssertNothing(ByVal value As Object)
            If value IsNot Nothing Then
                Throw New Exception("Expected Nothing.")
            End If
        End Sub

        Private Sub AssertSame(ByVal expected As Object, ByVal actual As Object)
            If expected IsNot actual Then
                Throw New Exception("Expected both references to identify the same object.")
            End If
        End Sub

        Private Sub AssertContains(ByVal value As String, ByVal expectedFragment As String)
            If value Is Nothing OrElse value.IndexOf(expectedFragment, StringComparison.Ordinal) < 0 Then
                Throw New Exception("Expected '" & value & "' to contain '" & expectedFragment & "'.")
            End If
        End Sub
    End Module
End Namespace
