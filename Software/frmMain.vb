'Imports System.Diagnostics

Imports System.ComponentModel
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Threading.Tasks
Imports RfAnalyzer.Protocol
Imports RfAnalyzer.Serial
Imports RfAnalyzer.Updates

Public Class frmMain
	Dim Learning As Boolean         'tells if the remote is fixed of learning code
	Dim Buttons As Byte             'keeps the value of the buttons pressed
	Dim ButtonsLo As Byte           'keeps the low value of the butons pressed for 6ch remote
	Dim AddressHi As Byte           'keeps the address of the remote
	Dim AddressMi As Byte           'keeps the address of the remote
	Dim AddressLo As Byte           'keeps the address of the remote

	'Byte stream -> frames. Used only on the serial thread (and on close, under SyncLock).
	Private ReadOnly ReceiveParser As New RxFrameParser()
	Private Const MaxCommunicationLogCharacters As Integer = 50000
	Private AutoDetectionWorker As BackgroundWorker

	'Everything below is used on the UI thread only.
	Private RxFilter As New RxRepeatFilter(2)  'replaced with nudMinRepeats on load
	Private RxFrames As Long        'RF codes received since the port was opened
	Private RxShown As Long         'of those, passed by the repeat filter
	Private LastRxReport As RxReport

	'Device identification (answer to the query sent when the port opens).
	Private Const NoCapabilities As Integer = -1
	Private DeviceCapabilities As Integer = NoCapabilities
	Private DeviceProtocolVersion As Integer
	'Firmware with CapabilityRxSession receives only while it hears from us.
	Private WithEvents tmrKeepAlive As New Timer() With {.Interval = RfProtocolV1.SessionKeepAliveMilliseconds}
	Private DeviceQueryRetries As Integer

	'What tmrReply is waiting for.
	Private Enum PendingReply
		None
		DeviceInfo
		TransmitAck
	End Enum
	Private Pending As PendingReply = PendingReply.None
	Private PendingTxCode As UInteger

	'USB plug/unplug handling.
	Private Const WM_DEVICECHANGE As Integer = &H219
	Private Const DBT_DEVICEARRIVAL As Integer = &H8000
	Private Const DBT_DEVICEREMOVECOMPLETE As Integer = &H8004
	Private Const DBT_DEVNODES_CHANGED As Integer = &H7
	Private AutoDetectRetries As Integer
	Private PortOpenedManually As Boolean   'opened or closed by the user: no automatic reopening
	Private DeviceArrived As Boolean        'a device was plugged in since the last tmrDevice tick

	Private Sub frmMain_Load(ByVal sender As Object, ByVal e As System.EventArgs) Handles Me.Load
		Icon = AppIcon
		Text = "RF Analyzer " & Application.ProductVersion
		ApplyTheme(Me, New Button() {btnHexSend, btnVisualSend})
		RxFilter = New RxRepeatFilter(CInt(nudMinRepeats.Value))
		SetupToolTips()
		Puertos()
		Activar()
		GetVisualValue()
		If ShouldAutoDetectSerialPort() Then
			BeginSerialPortAutoDetection()
		Else
			AppendCommunicationLog("Automatic port detection disabled by --no-auto-detect.")
		End If
		If Not HasArgument("--no-update-check") Then
			BeginUpdateCheck()
		End If
	End Sub

	Private Sub SetupToolTips()
		tipMain.SetToolTip(btnDetect, "Find the RF Analyzer among the COM ports and open it." & vbCrLf &
						   "This also happens automatically when the analyzer is plugged in.")
		tipMain.SetToolTip(cmbPuertos, "Manual port selection, used only if automatic detection fails.")
		tipMain.SetToolTip(nudMinRepeats, "A code is shown only after it arrives this many times in a row." & vbCrLf &
						   "Receiver noise produces one-off random codes; a real remote repeats its frame." & vbCrLf &
						   "1 shows every frame, noise included.")
		tipMain.SetToolTip(lbMinRepeats, tipMain.GetToolTip(nudMinRepeats))
		tipMain.SetToolTip(nudFrameMs, "Duration of one frame (24 bits + sync), 10 to 100 ms.")
		tipMain.SetToolTip(txtNumPulses, "How many times the frame is sent (1 to 255).")
		tipMain.SetToolTip(btnUseRx, "Copy the last received code to Hex Send and its frame time to Frame (ms).")
	End Sub

	Private Function ShouldAutoDetectSerialPort() As Boolean
		Return Not HasArgument("--no-auto-detect")
	End Function

	Private Shared Function HasArgument(ByVal Name As String) As Boolean
		For Each Argument As String In Environment.GetCommandLineArgs()
			If Argument.Equals(Name, StringComparison.OrdinalIgnoreCase) Then
				Return True
			End If
		Next
		Return False
	End Function

	'--- new version notice ------------------------------------------------

	Private UpdateUrl As String

	'Asks GitHub once per start, in the background. Without internet nothing is shown.
	Private Sub BeginUpdateCheck()
		Dim Current As Version = New Version(Application.ProductVersion)
		Task.Run(Function() UpdateCheck.Check(Current, 8000)).ContinueWith(
			Sub(Done As Task(Of AvailableUpdate))
				If IsDisposed OrElse Done.IsFaulted OrElse Done.Result Is Nothing Then
					Return
				End If
				ShowUpdateNotice(Done.Result)
			End Sub, TaskScheduler.FromCurrentSynchronizationContext())
	End Sub

	Private Sub ShowUpdateNotice(ByVal Update As AvailableUpdate)
		UpdateUrl = Update.Url
		lblUpdate.Text = "Version " & Update.DisplayVersion & " available  ·  Download"
		lblUpdate.ToolTipText = "Open the release page on GitHub." & vbCrLf &
								"Download the zip and unzip it over this folder."
		lblUpdate.LinkColor = Accent
		lblUpdate.ActiveLinkColor = AccentPressed
		lblUpdate.Visible = True
		AppendCommunicationLog("RF Analyzer " & Update.DisplayVersion & " is available: " & Update.Url)
	End Sub

	Private Sub lblUpdate_Click(ByVal sender As Object, ByVal e As EventArgs) Handles lblUpdate.Click
		If String.IsNullOrEmpty(UpdateUrl) Then
			Return
		End If
		Try
			Process.Start(UpdateUrl)
		Catch ex As Exception When TypeOf ex Is System.ComponentModel.Win32Exception OrElse TypeOf ex Is InvalidOperationException
			MessageBox.Show("The browser could not be opened." & vbCrLf & UpdateUrl, "RF Analyzer",
							MessageBoxButtons.OK, MessageBoxIcon.Information)
		End Try
	End Sub

	'--- automatic detection -----------------------------------------------

	Private Sub BeginSerialPortAutoDetection()
		If AutoDetectionWorker IsNot Nothing AndAlso AutoDetectionWorker.IsBusy Then
			Return
		End If

		AppendCommunicationLog("Searching for RF Analyzer hardware...")

		AutoDetectionWorker = New BackgroundWorker()
		AddHandler AutoDetectionWorker.DoWork,
			Sub(sender As Object, args As DoWorkEventArgs)
				args.Result = SerialDeviceDiscovery.Discover()
			End Sub
		AddHandler AutoDetectionWorker.RunWorkerCompleted, AddressOf AutoDetectionCompleted
		AutoDetectionWorker.RunWorkerAsync()
		Activar()
	End Sub

	Private Sub AutoDetectionCompleted(ByVal sender As Object, ByVal e As RunWorkerCompletedEventArgs)
		Dim Worker As BackgroundWorker = DirectCast(sender, BackgroundWorker)
		RemoveHandler Worker.RunWorkerCompleted, AddressOf AutoDetectionCompleted
		Worker.Dispose()
		AutoDetectionWorker = Nothing

		If IsDisposed OrElse Disposing Then
			Return
		End If

		If Com.IsOpen Then
			AppendCommunicationLog("Automatic selection ignored because a port was opened manually.")
			Activar()
			Return
		End If

		Puertos()
		If e.Error IsNot Nothing Then
			AppendCommunicationLog("Automatic port detection failed: " & e.Error.Message)
			Activar()
			Return
		End If

		Dim Result As SerialDiscoveryResult = DirectCast(e.Result, SerialDiscoveryResult)
		AppendCommunicationLog(Result.Diagnostic)
		If Result.Status = SerialDiscoveryStatus.Found Then
			AutoDetectRetries = 0
			Dim PortName As String = Result.SelectedDevice.Name
			If Not cmbPuertos.Items.Contains(PortName) Then
				cmbPuertos.Items.Add(PortName)
			End If
			cmbPuertos.SelectedItem = PortName
			OpenPort(PortName, False)
		ElseIf AutoDetectRetries > 0 Then
			'Just after plugging in, the PIC is still in its bootloader window
			'and does not answer yet: try again shortly.
			AutoDetectRetries -= 1
			AppendCommunicationLog("Retrying detection...")
			tmrDevice.Stop()
			tmrDevice.Start()
			Activar()
		Else
			'None or more than one confirmed unit: keep the selector as a manual fallback.
			Activar()
		End If
	End Sub

	Protected Overrides Sub WndProc(ByRef m As Message)
		MyBase.WndProc(m)
		If m.Msg = WM_DEVICECHANGE Then
			Dim EventType As Integer = m.WParam.ToInt32()
			If EventType = DBT_DEVICEARRIVAL Then
				DeviceArrived = True
			End If
			If EventType = DBT_DEVICEARRIVAL OrElse EventType = DBT_DEVICEREMOVECOMPLETE OrElse EventType = DBT_DEVNODES_CHANGED Then
				'Windows sends several messages per plug/unplug: act once they settle.
				tmrDevice.Stop()
				tmrDevice.Start()
			End If
		End If
	End Sub

	Private Sub tmrDevice_Tick(sender As Object, e As EventArgs) Handles tmrDevice.Tick
		tmrDevice.Stop()
		If IsDisposed Then
			Return
		End If

		Dim Available As New List(Of String)(IO.Ports.SerialPort.GetPortNames())
		If Com.IsOpen Then
			If Not Available.Exists(Function(Name) Name.Equals(Com.PortName, StringComparison.OrdinalIgnoreCase)) Then
				HandleDeviceLost("The analyzer on " & Com.PortName & " was unplugged.")
			End If
			Return
		End If

		Puertos()
		If DeviceArrived Then
			'Plugging the analyzer in again counts as asking for it.
			PortOpenedManually = False
		End If
		DeviceArrived = False
		If ShouldAutoDetectSerialPort() AndAlso Not PortOpenedManually AndAlso Available.Count > 0 Then
			If AutoDetectRetries = 0 Then
				AutoDetectRetries = 2
			End If
			BeginSerialPortAutoDetection()
		End If
	End Sub

	Private Sub btnDetect_Click(sender As Object, e As EventArgs) Handles btnDetect.Click
		PortOpenedManually = False
		AutoDetectRetries = 0
		BeginSerialPortAutoDetection()
	End Sub

	'--- port -----------------------------------------------------------------

	Private Sub Puertos()
		Dim Selected As String = cmbPuertos.Text
		cmbPuertos.Items.Clear()

		' Show all available COM ports.
		For Each sp As String In My.Computer.Ports.SerialPortNames
			cmbPuertos.Items.Add(sp)
		Next

		If cmbPuertos.Items.Contains(Selected) Then
			cmbPuertos.SelectedItem = Selected
		ElseIf cmbPuertos.Items.Count > 0 Then
			cmbPuertos.SelectedIndex = 0
		End If
	End Sub

	Private Sub btnAbrir_Click(ByVal sender As System.Object, ByVal e As System.EventArgs) Handles btnAbrir.Click
		If cmbPuertos.Text.Length = 0 Then
			MessageBox.Show("No COM port selected.", "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
			Return
		End If
		OpenPort(cmbPuertos.Text, True)
	End Sub

	Private Sub OpenPort(ByVal PortName As String, ByVal Manual As Boolean)
		Try
			If Com.IsOpen Then
				Com.Close()
			End If
			Com.PortName = PortName
			Com.BaudRate = RfProtocolV1.DefaultBaudRate
			Com.Parity = IO.Ports.Parity.None
			Com.DataBits = 8
			Com.StopBits = IO.Ports.StopBits.One
			Com.ReadTimeout = 1000
			Com.Open()
			Com.DiscardInBuffer()
		Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException OrElse
								   TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is ArgumentException
			ClosePort()
			MessageBox.Show("Could not open " & PortName & ": " & ex.Message, "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
			Return
		End Try

		PortOpenedManually = Manual
		ResetSession()
		AppendCommunicationLog("Opened " & PortName & ".")
		Activar()
		QueryDevice()
	End Sub

	'Forget everything learned from the previous connection.
	Private Sub ResetSession()
		SyncLock ReceiveParser
			ReceiveParser.Reset()
		End SyncLock
		RxFilter.Reset()
		RxFrames = 0
		RxShown = 0
		LastRxReport = Nothing
		DeviceCapabilities = NoCapabilities
		DeviceQueryRetries = 1
		tmrKeepAlive.Stop()
		EndPending()
		UpdateRxStatistics()
	End Sub

	Private Sub ClosePort()
		Try
			If Com.IsOpen Then
				Com.Close()
			End If
		Catch ex As IOException
			'The device is already gone; nothing else to release.
		End Try
		EndPending()
		tmrKeepAlive.Stop()
		Activar()
	End Sub

	Private Sub btnCerrar_Click() Handles btnCerrar.Click
		ClosePort()
		PortOpenedManually = True   'do not reopen automatically until the user asks
		AppendCommunicationLog("Port closed.")
		Puertos()
	End Sub

	Private Sub HandleDeviceLost(ByVal Message As String)
		ClosePort()
		PortOpenedManually = False
		AppendCommunicationLog(Message)
		Puertos()
	End Sub

	Private Sub Activar()
		Dim IsOpen As Boolean = Com.IsOpen
		Dim Detecting As Boolean = AutoDetectionWorker IsNot Nothing AndAlso AutoDetectionWorker.IsBusy

		btnAbrir.Enabled = Not IsOpen AndAlso Not Detecting
		cmbPuertos.Enabled = Not IsOpen AndAlso Not Detecting
		btnDetect.Enabled = Not IsOpen AndAlso Not Detecting
		btnCerrar.Enabled = IsOpen

		grpCommunications.Enabled = IsOpen
		grpChannels.Enabled = IsOpen
		grpData.Enabled = IsOpen
		grpTiming.Enabled = IsOpen
		grpButtons.Enabled = IsOpen
		grpAddress.Enabled = IsOpen
		grpCfg.Enabled = IsOpen
		grpVisualSend.Enabled = IsOpen
		grpHexSend.Enabled = IsOpen

		Dim CanSend As Boolean = IsOpen AndAlso Pending <> PendingReply.TransmitAck
		btnHexSend.Enabled = CanSend
		btnVisualSend.Enabled = CanSend
		btnUseRx.Enabled = LastRxReport IsNot Nothing

		ApplyCapabilities()
		UpdateConnectionStatus(IsOpen, Detecting)
		RefreshThemeStates()
	End Sub

	Private Sub UpdateConnectionStatus(ByVal IsOpen As Boolean, ByVal Detecting As Boolean)
		If IsOpen Then
			Dim Text As String = "Connected  ·  " & Com.PortName
			If DeviceCapabilities <> NoCapabilities Then
				Text &= "  ·  firmware protocol v" & DeviceProtocolVersion.ToString(CultureInfo.InvariantCulture)
			End If
			SetStatus(lblStatus, Text, StatusKind.Ok)
		ElseIf Detecting Then
			SetStatus(lblStatus, "Searching for the analyzer...", StatusKind.Busy)
		Else
			SetStatus(lblStatus, "Not connected  ·  plug in the analyzer or press Auto", StatusKind.Off)
		End If
	End Sub

	'Firmware without free timing only accepts the four presets.
	Private Sub ApplyCapabilities()
		Dim FreeTiming As Boolean = DeviceCapabilities = NoCapabilities OrElse
									(DeviceCapabilities And RfProtocolV1.CapabilityFreeTiming) <> 0
		nudFrameMs.Enabled = FreeTiming
		If Not FreeTiming AndAlso Not RfProtocolV1.IsSupportedPulseLength(CInt(nudFrameMs.Value)) Then
			nudFrameMs.Value = RfProtocolV1.DefaultPulseLengthMilliseconds
		End If
	End Sub

	Private Sub btnLimpiar_Click(ByVal sender As System.Object, ByVal e As System.EventArgs) Handles btnLimpiar.Click
		txtComm.Text = ""
	End Sub

	'--- receive --------------------------------------------------------------

	Private Sub Com_DataReceived(ByVal sender As Object, ByVal e As System.IO.Ports.SerialDataReceivedEventArgs) Handles Com.DataReceived
		Try
			While Com.IsOpen AndAlso Com.BytesToRead > 0
				Dim Available As Integer = Com.BytesToRead
				Dim Bytes(Available - 1) As Byte
				Dim Read As Integer = Com.Read(Bytes, 0, Bytes.Length)
				Dim Reports As IList(Of RxReport)
				SyncLock ReceiveParser
					Reports = ReceiveParser.Push(Bytes, 0, Read)
				End SyncLock

				If Reports.Count > 0 AndAlso IsHandleCreated AndAlso Not IsDisposed Then
					BeginInvoke(New Action(Of IList(Of RxReport))(AddressOf HandleReports), New Object() {Reports})
				End If
			End While
		Catch ex As TimeoutException
			Debug.Print(ex.Message)
		Catch ex As IOException
			Debug.Print(ex.Message)
		Catch ex As InvalidOperationException
			Debug.Print(ex.Message)
		End Try
	End Sub

	Private Sub HandleReports(ByVal Reports As IList(Of RxReport))
		If IsDisposed Then
			Return
		End If

		For Each Report As RxReport In Reports
			Select Case Report.Kind
				Case RxReportKind.RfCode
					HandleRfCode(Report)
				Case RxReportKind.DeviceInfo
					HandleDeviceInfo(Report)
				Case RxReportKind.TransmitAck
					HandleTransmitAck(Report)
			End Select
		Next
		UpdateRxStatistics()
	End Sub

	Private Sub HandleRfCode(ByVal Report As RxReport)
		RxFrames += 1
		If Not RxFilter.Accept(Report) Then
			Return
		End If

		RxShown += 1
		LastRxReport = Report
		btnUseRx.Enabled = True
		Array.Copy(Report.RawFrame, RxBuff, RX_BUFF_SIZE)
		AppendCommunicationLog("RX " & RfProtocolV1.FormatCode24(Report.Code24, " ") &
							   "   frame " & (Report.FrameDurationMicroseconds / 1000.0).ToString("N2", CultureInfo.InvariantCulture) & " ms" &
							   "   [" & RfProtocolV1.FormatBytes(Report.RawFrame) & "]")
		DecodeData()
	End Sub

	Private Sub HandleDeviceInfo(ByVal Report As RxReport)
		'Keep-alive replies repeat the same information: report only news.
		Dim Changed As Boolean = Pending = PendingReply.DeviceInfo OrElse
								 DeviceCapabilities <> Report.Capabilities OrElse
								 DeviceProtocolVersion <> Report.ProtocolVersion
		DeviceCapabilities = Report.Capabilities
		DeviceProtocolVersion = Report.ProtocolVersion
		If Pending = PendingReply.DeviceInfo Then
			EndPending()
		End If
		If Not Changed Then
			Return
		End If

		AppendCommunicationLog("Device: RF Analyzer, protocol v" & Report.ProtocolVersion.ToString(CultureInfo.InvariantCulture) &
							   ", " & RfProtocolV1.DescribeCapabilities(Report.Capabilities) & ".")
		If (DeviceCapabilities And RfProtocolV1.CapabilityRxSession) <> 0 Then
			tmrKeepAlive.Start()
		Else
			tmrKeepAlive.Stop()
		End If
		Activar()
	End Sub

	'Repeats the identity query so the firmware keeps receiving. Skipped while a
	'reply is pending: the firmware ignores commands during a transmission, and
	'the TX command itself keeps the session open.
	Private Sub tmrKeepAlive_Tick(sender As Object, e As EventArgs) Handles tmrKeepAlive.Tick
		If Not Com.IsOpen Then
			tmrKeepAlive.Stop()
		ElseIf Pending = PendingReply.None Then
			WriteToDevice(SerialDeviceDiscovery.GetLegacyProbeCommand())
		End If
	End Sub

	Private Sub HandleTransmitAck(ByVal Report As RxReport)
		Dim Description As String = RfProtocolV1.FormatCode24(Report.Code24, " ") & ", " &
									Report.AckFrameMilliseconds.ToString(CultureInfo.InvariantCulture) & " ms x " &
									Report.AckRepetitions.ToString(CultureInfo.InvariantCulture)
		If Report.AckStatus = RfProtocolV1.TransmitStatusOk Then
			AppendCommunicationLog("TX done: " & Description & ".")
		ElseIf Report.AckStatus = RfProtocolV1.TransmitStatusRejected Then
			AppendCommunicationLog("TX rejected by the device: " & Description & ".")
		Else
			AppendCommunicationLog("TX status 0x" & Report.AckStatus.ToString("X2", CultureInfo.InvariantCulture) & ": " & Description & ".")
		End If

		If Pending = PendingReply.TransmitAck Then
			EndPending()
			Activar()
		End If
	End Sub

	Private Sub UpdateRxStatistics()
		If RxFrames = 0 Then
			lblStats.Text = ""
		Else
			lblStats.Text = "RF frames " & RxFrames.ToString(CultureInfo.InvariantCulture) &
							"  ·  shown " & RxShown.ToString(CultureInfo.InvariantCulture) &
							"  ·  noise " & (RxFrames - RxShown).ToString(CultureInfo.InvariantCulture)
		End If
	End Sub

	Private Sub nudMinRepeats_ValueChanged(sender As Object, e As EventArgs) Handles nudMinRepeats.ValueChanged
		RxFilter = New RxRepeatFilter(CInt(nudMinRepeats.Value))
	End Sub

	Public Sub AppendCommunicationLog(ByVal Message As String)
		Dim Updated As String = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) & "  " & Message & vbCrLf & txtComm.Text
		If Updated.Length > MaxCommunicationLogCharacters Then
			Updated = Updated.Substring(0, MaxCommunicationLogCharacters)
		End If
		txtComm.Text = Updated
	End Sub

	'--- send -----------------------------------------------------------------

	'Asks the device for its identity and capabilities.
	Private Sub QueryDevice()
		If WriteToDevice(SerialDeviceDiscovery.GetLegacyProbeCommand()) Then
			BeginPending(PendingReply.DeviceInfo, 1000)
		End If
	End Sub

	Public Sub SendCode(ByVal Code24 As UInteger)
		If Pending = PendingReply.TransmitAck Then
			Return  'the device ignores commands while it is still transmitting
		End If

		Dim FrameMs As Integer = CInt(nudFrameMs.Value)
		Dim Repetitions As Integer = CInt(txtNumPulses.Value)
		TxBuff = RfProtocolV1.BuildTransmitFrame(Code24, FrameMs, Repetitions)
		If Not WriteToDevice(TxBuff) Then
			Return
		End If

		AppendCommunicationLog("TX " & RfProtocolV1.FormatCode24(Code24, " ") & ", " &
							   FrameMs.ToString(CultureInfo.InvariantCulture) & " ms x " & Repetitions.ToString(CultureInfo.InvariantCulture) &
							   "   [" & RfProtocolV1.FormatBytes(TxBuff) & "]")

		Dim ExpectsAck As Boolean = DeviceCapabilities = NoCapabilities OrElse
									(DeviceCapabilities And RfProtocolV1.CapabilityTransmitAck) <> 0
		If ExpectsAck Then
			PendingTxCode = Code24
			BeginPending(PendingReply.TransmitAck, RfProtocolV1.EstimateTransmitMilliseconds(FrameMs, Repetitions) + 1000)
			Activar()
		End If
	End Sub

	Private Function WriteToDevice(ByVal Data As Byte()) As Boolean
		Try
			If Not Com.IsOpen Then
				Throw New InvalidOperationException("The serial port is not open.")
			End If
			Com.Write(Data, 0, Data.Length)
			Return True
		Catch ex As TimeoutException
			AppendCommunicationLog("Serial write timed out.")
		Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is InvalidOperationException OrElse
								   TypeOf ex Is UnauthorizedAccessException
			HandleDeviceLost("Lost the connection to the analyzer: " & ex.Message)
		End Try
		Return False
	End Function

	Private Sub BeginPending(ByVal What As PendingReply, ByVal TimeoutMs As Integer)
		Pending = What
		tmrReply.Stop()
		tmrReply.Interval = Math.Max(1, TimeoutMs)
		tmrReply.Start()
	End Sub

	Private Sub EndPending()
		Pending = PendingReply.None
		tmrReply.Stop()
	End Sub

	Private Sub tmrReply_Tick(sender As Object, e As EventArgs) Handles tmrReply.Tick
		Dim What As PendingReply = Pending
		EndPending()

		Select Case What
			Case PendingReply.DeviceInfo
				If DeviceQueryRetries > 0 Then
					'The first command after power-up can be lost while the
					'firmware starts: ask once more before giving up.
					DeviceQueryRetries -= 1
					QueryDevice()
				Else
					AppendCommunicationLog("The device did not answer the identification query. " &
										   "Check the port; older firmware does not answer it.")
				End If
			Case PendingReply.TransmitAck
				AppendCommunicationLog("No TX acknowledgement for " & RfProtocolV1.FormatCode24(PendingTxCode, " ") &
									   ". The device may have missed the command; try again.")
				Activar()
		End Select
	End Sub

	Private Sub btnUseRx_Click(sender As Object, e As EventArgs) Handles btnUseRx.Click
		If LastRxReport Is Nothing Then
			Return
		End If

		txtHexSend.Text = RfProtocolV1.FormatCode24(LastRxReport.Code24, " ")
		Dim FrameMs As Integer = RfProtocolV1.FrameMillisecondsFromMicroseconds(LastRxReport.FrameDurationMicroseconds)
		If nudFrameMs.Enabled AndAlso RfProtocolV1.IsValidFrameMilliseconds(FrameMs) Then
			nudFrameMs.Value = FrameMs
			AppendCommunicationLog("Loaded " & txtHexSend.Text & " at " & FrameMs.ToString(CultureInfo.InvariantCulture) & " ms into Hex Send.")
		Else
			AppendCommunicationLog("Loaded " & txtHexSend.Text & " into Hex Send. Its frame time (" &
								   FrameMs.ToString(CultureInfo.InvariantCulture) & " ms) cannot be sent; kept " &
								   nudFrameMs.Value.ToString(CultureInfo.InvariantCulture) & " ms.")
		End If
	End Sub

	'The preset buttons only fill in the frame time.
	Private Sub rdPreset_CheckedChanged(sender As Object, e As EventArgs) Handles rd16mS.CheckedChanged, rd32mS.CheckedChanged, rd48mS.CheckedChanged, rd64mS.CheckedChanged
		Dim Preset As RadioButton = DirectCast(sender, RadioButton)
		If Not Preset.Checked Then
			Return
		End If
		Dim Ms As Integer = If(Preset Is rd16mS, 16, If(Preset Is rd32mS, 32, If(Preset Is rd48mS, 48, 64)))
		If nudFrameMs.Value <> Ms Then
			nudFrameMs.Value = Ms
		End If
	End Sub

	Private Sub nudFrameMs_ValueChanged(sender As Object, e As EventArgs) Handles nudFrameMs.ValueChanged
		Dim Ms As Integer = CInt(nudFrameMs.Value)
		rd16mS.Checked = Ms = 16
		rd32mS.Checked = Ms = 32
		rd48mS.Checked = Ms = 48
		rd64mS.Checked = Ms = 64
	End Sub

	Private Sub DecodeData()
		Dim State As Integer

		'show reecived data in bit and hex format
		lbRcvDat.Text = "0b " & Convert.ToString(RxBuff(2), 2).PadLeft(8, "0"c) & " " & Convert.ToString(RxBuff(3), 2).PadLeft(8, "0"c) & " " & Convert.ToString(RxBuff(4), 2).PadLeft(8, "0"c) & " (0x " & Hex(RxBuff(2)).PadLeft(2, "0"c) & " " & Hex(RxBuff(3)).PadLeft(2, "0"c) & " " & Hex(RxBuff(4)).PadLeft(2, "0"c) & ")"

		Learning = False

		'check if any bit pair is &B01, as only learning code remotes use this pair
		For ByteNum As Byte = 0 To 2 Step 1
			For Index As Byte = 0 To 6 Step 2
				State = (RxBuff(ByteNum + 2) >> Index) And 3

				If State = LEARNING_FLOAT Then
					Learning = True
					Exit For
				End If
			Next

			If Learning = True Then
				Exit For
			End If
		Next

		If Learning = True Then
			Buttons = RxBuff(2) >> 4

			lbOrder.Text = "  |Btn |       Address       |"
			lbPattern.Text = "D3 ~ D0 / A19 ~ A0 <- LSB sent first"
			lbCode.Text = "Learning"
			lbCode2.Text = "(4 bits buttons / 20 bits address)"
		Else
			Buttons = RxBuff(2)

			lbCode.Text = "Fixed"

			If rb4CH.Checked = True Then
				lbOrder.Text = "  |  Btn   |     Address     |"
				lbPattern.Text = "D0 ~ D3 / A7 ~ A0 <- LSB sent first"
				lbCode2.Text = "(8 bits buttons / 16 bits address)"
			End If

			If rb6CH.Checked = True Then
				lbOrder.Text = "  |     Btn     |  Address   |"
				lbPattern.Text = "D0 ~ D5 / A5 ~ A0 <- LSB sent first"
				lbCode2.Text = "(12 bits buttons / 12 bits address)"

				ButtonsLo = RxBuff(3) >> 4
			End If

			If rb8CH.Checked = True Then
				lbOrder.Text = "  |  Btn   |     Address     |"
				lbPattern.Text = "Data / A7 ~ A0 <- LSB sent first"
				lbCode2.Text = "(8 bits buttons / 16 bits address)"
			End If

		End If

		lbCode2.Left = lbCode.Left + lbCode.Width

		'BUTTON DECODING -------------------------

		'reset values
		btnD7.BackColor = Color.White
		btnD6.BackColor = Color.White
		btnD5.BackColor = Color.White
		btnD4.BackColor = Color.White
		btnD3.BackColor = Color.White
		btnD2.BackColor = Color.White
		btnD1.BackColor = Color.White
		btnD0.BackColor = Color.White

		'--- decode fixed code button ---
		If Learning = False Then
			'show visual representation of 4 and 6ch buttons
			If rb4CH.Checked = True Or rb6CH.Checked = True Then

				'high byte
				For Index As Byte = 0 To 6 Step 2
					State = (Buttons >> Index) And 3

					Select Case Index
						Case 0
							If State = FIXED_FLOAT Then        'float
								btnD3.BackColor = Color.Gray
							ElseIf State = HIGH Then            'high
								btnD3.BackColor = Color.Green
							End If
						Case 2
							If State = FIXED_FLOAT Then        'float
								btnD2.BackColor = Color.Gray
							ElseIf State = HIGH Then            'high
								btnD2.BackColor = Color.Green
							End If
						Case 4
							If State = FIXED_FLOAT Then        'float
								btnD1.BackColor = Color.Gray
							ElseIf State = HIGH Then            'high
								btnD1.BackColor = Color.Green
							End If
						Case 6
							If State = FIXED_FLOAT Then        'float
								btnD0.BackColor = Color.Gray
							ElseIf State = HIGH Then            'high
								btnD0.BackColor = Color.Green
							End If
					End Select
				Next

				If rb4CH.Checked = True Then
					lbBtn.Text = "0b " & Convert.ToString(Buttons, 2).PadLeft(8, "0"c) & " (0x " & Hex(Buttons).PadLeft(2, "0"c) & ")"
				Else
					lbBtn.Text = "0b " & Convert.ToString(Buttons, 2).PadLeft(8, "0"c) & " " & Convert.ToString(ButtonsLo, 2).PadLeft(4, "0"c) & " (0x " & Hex(Buttons).PadLeft(2, "0"c) & " " & Hex(ButtonsLo).PadLeft(1, "0"c) & ")"

					'4 MSb of mid byte
					For Index As Byte = 0 To 2 Step 2
						State = (ButtonsLo >> Index) And 3

						Select Case Index
							Case 0
								If State = FIXED_FLOAT Then        'float
									btnD5.BackColor = Color.Gray
								ElseIf State = HIGH Then            'high
									btnD5.BackColor = Color.Green
								End If
							Case 2
								If State = FIXED_FLOAT Then        'float
									btnD4.BackColor = Color.Gray
								ElseIf State = HIGH Then            'high
									btnD4.BackColor = Color.Green
								End If
						End Select
					Next
				End If

			Else    'show visual representation of 8ch buttons
				lbBtn.Text = "0b " & Convert.ToString(Buttons, 2).PadLeft(8, "0"c) & " (0x " & Hex(Buttons).PadLeft(2, "0"c) & ")"
				Dim ButtonIndex As Integer
				If RfProtocolV1.TryDecode8ChannelButton(Buttons, chk8CHinv.Checked, ButtonIndex) Then
					Select Case ButtonIndex
					Case 0
						btnD0.BackColor = Color.Green
					Case 1
						btnD1.BackColor = Color.Green
					Case 2
						btnD2.BackColor = Color.Green
					Case 3
						btnD3.BackColor = Color.Green
					Case 4
						btnD4.BackColor = Color.Green
					Case 5
						btnD5.BackColor = Color.Green
					Case 6
						btnD6.BackColor = Color.Green
					Case 7
						btnD7.BackColor = Color.Green
					End Select
				End If
			End If

			'--- decode learning code buttons ---
		Else
			lbBtn.Text = "0b " & Convert.ToString(Buttons, 2).PadLeft(4, "0"c) & " (0x " & Hex(Buttons) & ")"

			Select Case Buttons
				Case 1
					btnD0.BackColor = Color.Green
				Case 2
					btnD1.BackColor = Color.Green
				Case 4
					btnD2.BackColor = Color.Green
				Case 8
					btnD3.BackColor = Color.Green
			End Select
		End If

		'ADDRESS DECODING -------------------------
		AddressHi = RxBuff(2) And 15    'only used if its learning remote

		If rb6CH.Checked = False Then
			AddressMi = RxBuff(3)
		Else
			AddressMi = RxBuff(3) And 15    'address of 6ch only use lower part of mid byte
		End If

		AddressLo = RxBuff(4)

		If Learning = False Then    '12 or 16 bits wide
			If rb6CH.Checked = True Then    '6ch remote / 12 bits wide address
				'binary part
				lbAddr.Text = "0b " & Convert.ToString(AddressMi, 2).PadLeft(4, "0"c) & " " & Convert.ToString(AddressLo, 2).PadLeft(8, "0"c)
				'hex part
				lbAddr.Text = lbAddr.Text & " (0x " & Hex(AddressMi).PadLeft(1, "0"c) & " " & Hex(AddressLo).PadLeft(2, "0"c) & ")"
			Else    '4ch or 8ch remote / 16 bits wide address
				'binary part
				lbAddr.Text = "0b " & Convert.ToString(AddressMi, 2).PadLeft(8, "0"c) & " " & Convert.ToString(AddressLo, 2).PadLeft(8, "0"c)
				'hex part
				lbAddr.Text = lbAddr.Text & " (0x " & Hex(AddressMi).PadLeft(2, "0"c) & " " & Hex(AddressLo).PadLeft(2, "0"c) & ")"
			End If

		Else    '20 bits wide
			'binary part
			lbAddr.Text = "0b " & Convert.ToString(AddressHi, 2).PadLeft(4, "0"c) & " " & Convert.ToString(AddressMi, 2).PadLeft(8, "0"c) & " " & Convert.ToString(AddressLo, 2).PadLeft(8, "0"c)
			'hex part
			lbAddr.Text = lbAddr.Text & " (0x " & Hex(AddressHi) & " " & Hex(AddressMi).PadLeft(2, "0"c) & " " & Hex(AddressLo).PadLeft(2, "0"c) & ")"

			'if its learning, can only be 4ch remote
			rb4CH.Checked = True
		End If

		'SHOW CODE ADDRESS -----------------------
		grpAddress.Invalidate() 'redraw this area

		'SHOW TIMING -----------------------------
		Dim TotTime As UInteger = (CUInt(RxBuff(5)) << 24) Or (CUInt(RxBuff(6)) << 16) Or (CUInt(RxBuff(7)) << 8) Or CUInt(RxBuff(8))
		Dim TBS As Decimal = CDec((CUInt(RxBuff(9)) << 24) Or (CUInt(RxBuff(10)) << 16) Or (CUInt(RxBuff(11)) << 8) Or CUInt(RxBuff(12)))

		lbTotTime.Text = (TotTime / 1000).ToString("N2") & " ms"
		lbBitTime.Text = (TotTime / 32).ToString("N0") & " µs"
		lbSyncTime.Text = (TotTime / 32 * 8 / 1000).ToString("N2") & " ms"

		TBS = TBS / 1000    'convert to mS

		If TBS < 1000 Then  'less than 1 second
			lbTBS.Text = TBS.ToString("N2") & " ms"
		Else
			lbTBS.Text = (TBS / 1000).ToString("N2") & " s"
		End If

		If Learning = True Then
			lbOscClk.Text = (TotTime / 4096).ToString("N0") & " µs"
		Else
			lbOscClk.Text = (TotTime / 16384).ToString("N0") & " or " & (TotTime / 512).ToString("N0") & " µs"
		End If

	End Sub

	Private Sub grpAddr_Paint(ByVal sender As Object, ByVal e As System.Windows.Forms.PaintEventArgs) Handles grpAddress.Paint
		Dim CountTo As Integer = IIf(Learning = True, 9, IIf(rb6CH.Checked = True, 5, 7))    'count up to 5, 7 or 9, used on the FOR loops

		'drawing constants
		'sizes are in design pixels, scaled like the rest of the form
		Dim Kx As Single = AutoScaleFactor.Width
		Dim Ky As Single = AutoScaleFactor.Height
		Dim GrpCeroX As Integer = CInt(5 * Kx)
		Dim GrpCeroY As Integer = CInt(15 * Ky)

		Dim CeroX As Integer = GrpCeroX + CInt(IIf(Learning = False, 20, 15) * Kx)
		Dim CeroY As Integer = GrpCeroY + CInt(20 * Ky)
		Dim MaxX As Integer = grpAddress.Width - GrpCeroX - 5
		Dim MaxY As Integer = grpAddress.Height - GrpCeroY - 5

		Dim SqWidth As Integer = CInt(10 * Kx)
		Dim SqHeight As Integer = CInt(10 * Ky)
		Dim SepX As Integer = CInt(IIf(Learning = False, 5, 3) * Kx)
		Dim SepY As Integer = CInt(5 * Ky)

		Dim LbHeight As Integer = lbAddr1.Height
		Dim LbWidth As Integer = lbAddr1.Width

		'drawing tools
		'Dim myGraphic As System.Drawing.Graphics = Me.grpAddress.CreateGraphics()
		Dim myGraphic As Graphics = e.Graphics
		Dim GrayBrush As New SolidBrush(Color.DarkGray)
		Dim RedBrush As New SolidBrush(Color.Red)

		'draw red box inside group, just to check the used space
		'myGraphic.DrawRectangle(Pens.Red, GrpCeroX, GrpCeroY, MaxX, MaxY)

		'clean groupbox
		'myGraphic.FillRectangle(ClearBrush, GrpCeroX, GrpCeroY, MaxX, MaxY)

		'position pin labels
		lbAddr9.Visible = Learning
		lbAddr10.Visible = Learning

		If chkInvPins.Checked = False Then
			lbAddr1.Location = New Point(CeroX + SqWidth * 0 + SepX * 0, CeroY - LbHeight)
			lbAddr2.Location = New Point(CeroX + SqWidth * 1 + SepX * 1, CeroY - LbHeight)
			lbAddr3.Location = New Point(CeroX + SqWidth * 2 + SepX * 2, CeroY - LbHeight)
			lbAddr4.Location = New Point(CeroX + SqWidth * 3 + SepX * 3, CeroY - LbHeight)
			lbAddr5.Location = New Point(CeroX + SqWidth * 4 + SepX * 4, CeroY - LbHeight)
			lbAddr6.Location = New Point(CeroX + SqWidth * 5 + SepX * 5, CeroY - LbHeight)
			lbAddr7.Location = New Point(CeroX + SqWidth * 6 + SepX * 6 + SqWidth / 2 - lbAddr7.Width / 2, CeroY - LbHeight)
			lbAddr8.Location = New Point(CeroX + SqWidth * 7 + SepX * 7 + SqWidth / 2 - lbAddr8.Width / 2, CeroY - LbHeight)
			If Learning = True Then
				lbAddr9.Location = New Point(CeroX + SqWidth * 8 + SepX * 8 + SqWidth / 2 - lbAddr9.Width / 2, CeroY - LbHeight)
				lbAddr10.Location = New Point(CeroX + SqWidth * 9 + SepX * 9 + SqWidth / 2 - lbAddr10.Width / 2, CeroY - LbHeight)
			End If

		Else
			If (Learning = True) Then
				lbAddr10.Location = New Point(CeroX + SqWidth * 0 + SepX * 0 + SqWidth / 2 - lbAddr10.Width / 2, CeroY - LbHeight)
				lbAddr9.Location = New Point(CeroX + SqWidth * 1 + SepX * 1 + SqWidth / 2 - lbAddr9.Width / 2, CeroY - LbHeight)
				lbAddr8.Location = New Point(CeroX + SqWidth * 2 + SepX * 2, CeroY - LbHeight)
				lbAddr7.Location = New Point(CeroX + SqWidth * 3 + SepX * 3, CeroY - LbHeight)
				lbAddr6.Location = New Point(CeroX + SqWidth * 4 + SepX * 4, CeroY - LbHeight)
				lbAddr5.Location = New Point(CeroX + SqWidth * 5 + SepX * 5, CeroY - LbHeight)
				lbAddr4.Location = New Point(CeroX + SqWidth * 6 + SepX * 6, CeroY - LbHeight)
				lbAddr3.Location = New Point(CeroX + SqWidth * 7 + SepX * 7, CeroY - LbHeight)
				lbAddr2.Location = New Point(CeroX + SqWidth * 8 + SepX * 8, CeroY - LbHeight)
				lbAddr1.Location = New Point(CeroX + SqWidth * 9 + SepX * 9, CeroY - LbHeight)
			Else
				lbAddr8.Location = New Point(CeroX + SqWidth * 0 + SepX * 0, CeroY - LbHeight)
				lbAddr7.Location = New Point(CeroX + SqWidth * 1 + SepX * 1, CeroY - LbHeight)
				lbAddr6.Location = New Point(CeroX + SqWidth * 2 + SepX * 2, CeroY - LbHeight)
				lbAddr5.Location = New Point(CeroX + SqWidth * 3 + SepX * 3, CeroY - LbHeight)
				lbAddr4.Location = New Point(CeroX + SqWidth * 4 + SepX * 4, CeroY - LbHeight)
				lbAddr3.Location = New Point(CeroX + SqWidth * 5 + SepX * 5, CeroY - LbHeight)
				lbAddr2.Location = New Point(CeroX + SqWidth * 6 + SepX * 6, CeroY - LbHeight)
				lbAddr1.Location = New Point(CeroX + SqWidth * 7 + SepX * 7, CeroY - LbHeight)
			End If

		End If

		'position H/L labels
		If chkInvHL.Checked = False Then
			lbAddrH.Location = New Point(CeroX - LbWidth - SepX, CeroY)
			lbAddrL.Location = New Point(CeroX - LbWidth - SepX, CeroY + SqHeight * 2 + SepY)
		Else
			lbAddrL.Location = New Point(CeroX - LbWidth - SepX, CeroY)
			lbAddrH.Location = New Point(CeroX - LbWidth - SepX, CeroY + SqHeight * 2 + SepY)
		End If

		'draw empty squares
		For x As Integer = 0 To CountTo Step 1
			myGraphic.DrawRectangle(Pens.Gray, CeroX + (x * SepX) + (x * SqWidth), CeroY, SqWidth - 1, SqHeight - 1)
			myGraphic.DrawRectangle(Pens.Gray, CeroX + (x * SepX) + (x * SqWidth), CeroY + SqHeight + SepY, SqWidth - 1, SqHeight - 1)
			myGraphic.DrawRectangle(Pens.Gray, CeroX + (x * SepX) + (x * SqWidth), CeroY + SqHeight + SepY + SqHeight + SepY, SqWidth - 1, SqHeight - 1)
		Next

		'draw filled squares
		Dim BitPair As Byte
		Dim PairCounter As Byte
		Dim WorkingPairCounter As Byte

		For PairCounter = 0 To CountTo Step 1
			'inverse pins checked
			If chkInvPins.Checked = True Then
				WorkingPairCounter = CountTo - PairCounter
			Else
				WorkingPairCounter = PairCounter
			End If

			'choose bit pair from appropiate byte
			If WorkingPairCounter < 4 Then
				BitPair = (AddressLo >> (WorkingPairCounter * 2)) And 3
			ElseIf WorkingPairCounter < 8 Then
				BitPair = (AddressMi >> (WorkingPairCounter - 4) * 2) And 3
			Else
				BitPair = (AddressHi >> (WorkingPairCounter - 8) * 2) And 3
			End If

			'inverse H/L if checked
			If chkInvHL.Checked = True Then
				If BitPair = 0 Then
					BitPair = 3
				ElseIf BitPair = 3 Then
					BitPair = 0
				End If
			End If

			Select Case BitPair
				Case 0  'bit pair is LOW (0b00)
					myGraphic.FillRectangle(GrayBrush, CeroX + (PairCounter * SepX) + (PairCounter * SqWidth), CeroY + SepY + SqHeight, SqWidth, SqHeight * 2 + SepY)
				Case 1  'bit pair is from a learning remote (0b01). Fixed code dont use this bit pair
					myGraphic.FillRectangle(RedBrush, CeroX + (PairCounter * SepX) + (PairCounter * SqWidth), CeroY + SepY + SqHeight, SqWidth, SqHeight)
				Case 2  'bit pair is FLOAT (010)
					myGraphic.FillRectangle(GrayBrush, CeroX + (PairCounter * SepX) + (PairCounter * SqWidth), CeroY + SepY + SqHeight, SqWidth, SqHeight)
				Case 3  'bit pair is HIGH (0b11)
					myGraphic.FillRectangle(GrayBrush, CeroX + (PairCounter * SepX) + (PairCounter * SqWidth), CeroY, SqWidth, SqHeight * 2 + SepY)
			End Select
		Next

		'remove pins 7 and 8 from address drawing
		If rb6CH.Checked = True Then
			lbAddr7.Visible = False
			lbAddr8.Visible = False
		Else
			lbAddr7.Visible = True
			lbAddr8.Visible = True
		End If

		GrayBrush.Dispose()
		RedBrush.Dispose()
	End Sub

	Private Sub chkInvHL_CheckedChanged(ByVal sender As System.Object, ByVal e As System.EventArgs) Handles chkInvHL.CheckedChanged
		grpAddress.Invalidate()
	End Sub

	Private Sub chkInvPins_CheckedChanged(ByVal sender As System.Object, ByVal e As System.EventArgs) Handles chkInvPins.CheckedChanged
		grpAddress.Invalidate()
	End Sub

	Private Sub rbChannels_CheckedChanged(ByVal sender As System.Object, ByVal e As System.EventArgs) Handles rb4CH.CheckedChanged, rb6CH.CheckedChanged, rb8CH.CheckedChanged
		If sender.Checked = True Then
			If rb4CH.Checked = True Then
				'invisible receiving buttons D4-D7
				btnD4.Visible = False
				btnD5.Visible = False
				btnD6.Visible = False
				btnD7.Visible = False

				'invisible sending buttons D4-D7
				chkD4.Visible = False
				chkD5.Visible = False
				chkD6.Visible = False
				chkD7.Visible = False

				'enable address bits 7 and 8
				pnl7.Enabled = True
				pnl8.Enabled = True

				'enable visual send learning checkbox
				chkLearning.Enabled = True

			ElseIf rb6CH.Checked = True Then
				'visible receiving buttons
				btnD4.Visible = True
				btnD5.Visible = True
				btnD6.Visible = False
				btnD7.Visible = False

				'visible sending buttons
				chkD4.Visible = True
				chkD5.Visible = True
				chkD6.Visible = False
				chkD7.Visible = False

				'disable address bits 7 and 8
				pnl7.Enabled = False
				pnl8.Enabled = False

				'disable visual send learning checkbox
				chkLearning.Enabled = False
				chkLearning.Checked = False

			ElseIf rb8CH.Checked = True Then
				'visible receiving buttons
				btnD4.Visible = True
				btnD5.Visible = True
				btnD6.Visible = True
				btnD7.Visible = True

				'visible sending buttons
				chkD4.Visible = True
				chkD5.Visible = True
				chkD6.Visible = True
				chkD7.Visible = True

				'enable address bits 7 and 8
				pnl7.Enabled = True
				pnl8.Enabled = True

				'disable visual send learning checkbox
				chkLearning.Enabled = False
				chkLearning.Checked = False
			End If

			ThreeStateButtons()
			chk8CHinv.Enabled = rb8CH.Checked

			DecodeData()
			GetVisualValue()
		End If

	End Sub

	Private Sub chk8CHinv_Click(sender As Object, e As EventArgs) Handles chk8CHinv.Click
		DecodeData()
		GetVisualValue()
	End Sub

	Private Sub txtHexSend_KeyPress(sender As Object, e As KeyPressEventArgs) Handles txtHexSend.KeyPress
		'only hex digits; control keys (backspace, Ctrl+C/V/X/A) pass through
		If Char.IsControl(e.KeyChar) OrElse Uri.IsHexDigit(e.KeyChar) Then
			e.KeyChar = Char.ToUpperInvariant(e.KeyChar)
		Else
			e.Handled = True
		End If
	End Sub

	'Shows the code as "AB CD EF": keeps the hex digits (pasted text may contain
	'spaces, 0x, : or -), uses the last six and pads on the left with zeros.
	Private Sub txtHexSend_LostFocus(sender As Object, e As EventArgs) Handles txtHexSend.LostFocus
		Dim Digits As New System.Text.StringBuilder()
		Dim Text As String = txtHexSend.Text.Trim()
		If Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) Then
			Text = Text.Substring(2)
		End If
		For Each Character As Char In Text
			If Uri.IsHexDigit(Character) Then
				Digits.Append(Char.ToUpperInvariant(Character))
			End If
		Next

		Dim Compact As String = Digits.ToString()
		If Compact.Length > 6 Then
			Compact = Compact.Substring(Compact.Length - 6)
		End If
		Compact = Compact.PadLeft(6, "0"c)

		txtHexSend.MaxLength = 8
		txtHexSend.Text = Compact.Substring(0, 2) & " " & Compact.Substring(2, 2) & " " & Compact.Substring(4, 2)
	End Sub

	Private Sub txtHexSend_GotFocus(sender As Object, e As EventArgs) Handles txtHexSend.GotFocus
		'room for a pasted "0xAB CD EF"; LostFocus cleans it up
		txtHexSend.MaxLength = 12
	End Sub

	Private Sub btnHexClear_Click(sender As Object, e As EventArgs) Handles btnHexClear.Click
		txtHexSend.Text = ""
		txtHexSend.Focus()
	End Sub

	Private Sub btnHexSend_Click(sender As Object, e As EventArgs) Handles btnHexSend.Click
		Dim Code24 As UInteger
		If Not RfProtocolV1.TryParseCode24(txtHexSend.Text, Code24) Then
			MessageBox.Show("Enter exactly three hexadecimal bytes (for example: A1 B2 C3).", "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
			Return
		End If

		SendCode(Code24)
	End Sub

	Private Sub chkLearning_CheckedChanged(sender As Object, e As EventArgs) Handles chkLearning.CheckedChanged
		'enable or disable the learning floating option (red dot) in the radio buttons
		rbA1Fl.Enabled = chkLearning.Checked
		rbA2Fl.Enabled = chkLearning.Checked
		rbA3Fl.Enabled = chkLearning.Checked
		rbA4Fl.Enabled = chkLearning.Checked
		rbA5Fl.Enabled = chkLearning.Checked
		rbA6Fl.Enabled = chkLearning.Checked
		rbA7Fl.Enabled = chkLearning.Checked
		rbA8Fl.Enabled = chkLearning.Checked

		'enable or disable the 9 and 10th address possitions
		pnl9.Enabled = chkLearning.Checked
		pnl10.Enabled = chkLearning.Checked

		'if any of the radio buttons is in the red dot possion, and learning is unchecked, then change rb to fixed learning option
		If chkLearning.Checked = False Then
			If rbA1Fl.Checked = True Then
				rbA1F.Checked = True
			End If
			If rbA2Fl.Checked = True Then
				rbA2F.Checked = True
			End If
			If rbA3Fl.Checked = True Then
				rbA3F.Checked = True
			End If
			If rbA4Fl.Checked = True Then
				rbA4F.Checked = True
			End If
			If rbA5Fl.Checked = True Then
				rbA5F.Checked = True
			End If
			If rbA6Fl.Checked = True Then
				rbA6F.Checked = True
			End If
			If rbA7Fl.Checked = True Then
				rbA7F.Checked = True
			End If
			If rbA8Fl.Checked = True Then
				rbA8F.Checked = True
			End If
		End If

		ThreeStateButtons() 'enable or disable tristate

		GetVisualValue()    'show hex value
	End Sub

	Private Sub GetVisualValue()
		Dim tmp As Byte

		VisualDataTx(0) = 0
		VisualDataTx(1) = 0
		VisualDataTx(2) = 0

		'A0
		If rbA1L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA1Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA1F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA1H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(2) = tmp

		'A1
		If rbA2L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA2Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA2F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA2H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(2) = (tmp << 2) Or VisualDataTx(2)

		'A2
		If rbA3L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA3Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA3F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA3H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(2) = (tmp << 4) Or VisualDataTx(2)

		'A3
		If rbA4L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA4Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA4F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA4H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(2) = (tmp << 6) Or VisualDataTx(2)

		'A4
		If rbA5L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA5Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA5F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA5H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(1) = tmp Or VisualDataTx(1)

		'A5
		If rbA6L.Checked = True Then        'low
			tmp = LOW
		ElseIf rbA6Fl.Checked = True Then   'learning float
			tmp = LEARNING_FLOAT
		ElseIf rbA6F.Checked = True Then    'float
			tmp = FIXED_FLOAT
		ElseIf rbA6H.Checked = True Then    'high
			tmp = HIGH
		End If

		VisualDataTx(1) = (tmp << 2) Or VisualDataTx(1)

		'for 6ch we dont need A6 and A7
		If rb6CH.Checked = False Then
			'A6
			If rbA7L.Checked = True Then        'low
				tmp = LOW
			ElseIf rbA7Fl.Checked = True Then   'learning float
				tmp = LEARNING_FLOAT
			ElseIf rbA7F.Checked = True Then    'float
				tmp = FIXED_FLOAT
			ElseIf rbA7H.Checked = True Then    'high
				tmp = HIGH
			End If

			VisualDataTx(1) = (tmp << 4) Or VisualDataTx(1)

			'A7
			If rbA8L.Checked = True Then        'low
				tmp = LOW
			ElseIf rbA8Fl.Checked = True Then   'learning float
				tmp = LEARNING_FLOAT
			ElseIf rbA8F.Checked = True Then    'float
				tmp = FIXED_FLOAT
			ElseIf rbA8H.Checked = True Then    'high
				tmp = HIGH
			End If

			VisualDataTx(1) = (tmp << 6) Or VisualDataTx(1)

		Else    'for 6ch we use D4 and D5
			'D4
			If chkD4.CheckState = CheckState.Checked Then
				tmp = HIGH
			ElseIf chkD4.CheckState = CheckState.Indeterminate Then
				tmp = FIXED_FLOAT
			ElseIf chkD4.CheckState = CheckState.Unchecked Then
				tmp = LOW
			End If

			VisualDataTx(1) = (tmp << 6) Or VisualDataTx(1)

			'D5
			If chkD5.CheckState = CheckState.Checked Then
				tmp = HIGH
			ElseIf chkD5.CheckState = CheckState.Indeterminate Then
				tmp = FIXED_FLOAT
			ElseIf chkD5.CheckState = CheckState.Unchecked Then
				tmp = LOW
			End If

			VisualDataTx(1) = (tmp << 4) Or VisualDataTx(1)
		End If

		'learning remote has A8 and A9 address
		If chkLearning.Checked = True Then
			'A8
			If rbA9L.Checked = True Then        'low
				tmp = LOW
			ElseIf rbA9Fl.Checked = True Then   'learning float
				tmp = LEARNING_FLOAT
			ElseIf rbA9F.Checked = True Then    'float
				tmp = FIXED_FLOAT
			ElseIf rbA9H.Checked = True Then    'high
				tmp = HIGH
			End If

			VisualDataTx(0) = tmp Or VisualDataTx(0)

			'A9
			If rbA10L.Checked = True Then       'low
				tmp = LOW
			ElseIf rbA10Fl.Checked = True Then   'learning float
				tmp = LEARNING_FLOAT
			ElseIf rbA10F.Checked = True Then   'float
				tmp = FIXED_FLOAT
			ElseIf rbA10H.Checked = True Then   'high
				tmp = HIGH
			End If

			VisualDataTx(0) = (tmp << 2) Or VisualDataTx(0)

			'buttons
			tmp = IIf(chkD0.Checked = True, 1, 0)       'D0
			tmp = tmp + IIf(chkD1.Checked = True, 2, 0) 'D1
			tmp = tmp + IIf(chkD2.Checked = True, 4, 0) 'D2
			tmp = tmp + IIf(chkD3.Checked = True, 8, 0) 'D3

			VisualDataTx(0) = (tmp << 4) Or VisualDataTx(0)
		Else
			'4ch and 6ch buttons (not learning)
			If rb8CH.Checked = False Then
				'D0
				If chkD0.CheckState = CheckState.Checked Then
					tmp = HIGH
				ElseIf chkD0.CheckState = CheckState.Indeterminate Then
					tmp = FIXED_FLOAT
				ElseIf chkD0.CheckState = CheckState.Unchecked Then
					tmp = LOW
				End If

				VisualDataTx(0) = tmp << 6

				'D1
				If chkD1.CheckState = CheckState.Checked Then
					tmp = HIGH
				ElseIf chkD1.CheckState = CheckState.Indeterminate Then
					tmp = FIXED_FLOAT
				ElseIf chkD1.CheckState = CheckState.Unchecked Then
					tmp = LOW
				End If

				VisualDataTx(0) = (tmp << 4) Or VisualDataTx(0)

				'D2
				If chkD2.CheckState = CheckState.Checked Then
					tmp = HIGH
				ElseIf chkD2.CheckState = CheckState.Indeterminate Then
					tmp = FIXED_FLOAT
				ElseIf chkD2.CheckState = CheckState.Unchecked Then
					tmp = LOW
				End If

				VisualDataTx(0) = (tmp << 2) Or VisualDataTx(0)

				'D3
				If chkD3.CheckState = CheckState.Checked Then
					tmp = HIGH
				ElseIf chkD3.CheckState = CheckState.Indeterminate Then
					tmp = FIXED_FLOAT
				ElseIf chkD3.CheckState = CheckState.Unchecked Then
					tmp = LOW
				End If

				VisualDataTx(0) = tmp Or VisualDataTx(0)

			Else
				Dim SelectedButton As Integer = -1
				If chkD0.Checked Then
					SelectedButton = 0
				ElseIf chkD1.Checked Then
					SelectedButton = 1
				ElseIf chkD2.Checked Then
					SelectedButton = 2
				ElseIf chkD3.Checked Then
					SelectedButton = 3
				ElseIf chkD4.Checked Then
					SelectedButton = 4
				ElseIf chkD5.Checked Then
					SelectedButton = 5
				ElseIf chkD6.Checked Then
					SelectedButton = 6
				ElseIf chkD7.Checked Then
					SelectedButton = 7
				End If

				If SelectedButton >= 0 Then
					VisualDataTx(0) = RfProtocolV1.Encode8ChannelButton(SelectedButton, chk8CHinv.Checked)
				End If
			End If
		End If

		lbHexVisualSend.Text = "0x " & Hex(VisualDataTx(0)).PadLeft(2, "0") & " " & Hex(VisualDataTx(1)).PadLeft(2, "0") & " " & Hex(VisualDataTx(2)).PadLeft(2, "0")

	End Sub

	Private Sub btnVisualSend_Click(sender As Object, e As EventArgs) Handles btnVisualSend.Click
		SendCode((CUInt(VisualDataTx(0)) << 16) Or (CUInt(VisualDataTx(1)) << 8) Or CUInt(VisualDataTx(2)))
	End Sub

	Private Sub chkButtons_Click(sender As Object, e As EventArgs) Handles chkD0.Click, chkD1.Click, chkD2.Click, chkD3.Click, chkD4.Click, chkD5.Click, chkD6.Click, chkD7.Click
		'8ch only allow one button at a time
		If rb8CH.Checked = True Then
			Dim state As Boolean = sender.checked   'save new state

			'uncheck all buttons
			chkD0.Checked = False
			chkD1.Checked = False
			chkD2.Checked = False
			chkD3.Checked = False
			chkD4.Checked = False
			chkD5.Checked = False
			chkD6.Checked = False
			chkD7.Checked = False

			sender.checked = state  'restore state
		End If

		If sender.CheckState = CheckState.Checked Then
			sender.FlatAppearance.CheckedBackColor = Color.Green
		ElseIf sender.Checkstate = CheckState.Indeterminate Then
			sender.FlatAppearance.CheckedBackColor = Color.Gray
		End If

		GetVisualValue()    'show hex value
	End Sub

	Private Sub rbAddr(sender As Object, e As EventArgs) Handles rbA1H.Click, rbA2H.Click, rbA3H.Click, rbA4H.Click, rbA5H.Click, rbA6H.Click, rbA7H.Click, rbA8H.Click, rbA9H.Click, rbA10H.Click,
																	rbA1F.Click, rbA2F.Click, rbA3F.Click, rbA4F.Click, rbA5F.Click, rbA6F.Click, rbA7F.Click, rbA8F.Click, rbA9F.Click, rbA10F.Click,
																	rbA1Fl.Click, rbA2Fl.Click, rbA3Fl.Click, rbA4Fl.Click, rbA5Fl.Click, rbA6Fl.Click, rbA7Fl.Click, rbA8Fl.Click, rbA9Fl.Click, rbA10Fl.Click,
																	rbA1L.Click, rbA2L.Click, rbA3L.Click, rbA4L.Click, rbA5L.Click, rbA6L.Click, rbA7L.Click, rbA8L.Click, rbA9L.Click, rbA10L.Click


		GetVisualValue()    'show hex value
	End Sub

	Private Sub ThreeStateButtons()
		'enable or disable tristate
		If rb8CH.Checked = False And chkLearning.Checked = False Then
			chkD0.ThreeState = True
			chkD1.ThreeState = True
			chkD2.ThreeState = True
			chkD3.ThreeState = True
			chkD4.ThreeState = True
			chkD5.ThreeState = True

		Else
			chkD0.ThreeState = False
			chkD1.ThreeState = False
			chkD2.ThreeState = False
			chkD3.ThreeState = False
			chkD4.ThreeState = False
			chkD5.ThreeState = False

			chkD0.CheckState = IIf(chkD0.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD0.CheckState)
			chkD1.CheckState = IIf(chkD1.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD1.CheckState)
			chkD2.CheckState = IIf(chkD2.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD2.CheckState)
			chkD3.CheckState = IIf(chkD3.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD3.CheckState)
			chkD4.CheckState = IIf(chkD4.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD4.CheckState)
			chkD5.CheckState = IIf(chkD5.CheckState = CheckState.Indeterminate, CheckState.Unchecked, chkD5.CheckState)

		End If

	End Sub

	Private Sub frmMain_HelpButtonClicked(sender As Object, e As CancelEventArgs) Handles Me.HelpButtonClicked
		frmHelp.ShowDialog()
		e.Cancel = True
	End Sub
End Class



