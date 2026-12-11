Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.ComponentModel
Imports System.IO.Ports
Imports System.Runtime.InteropServices
Imports System.Threading
Imports Microsoft.Win32.SafeHandles

Namespace Global.RfAnalyzer.Serial

    ''' <summary>
    ''' A connection to the analyzer that carries the bytes of the serial protocol:
    ''' a COM port (CH340 board, or the native-USB analyzer in CDC mode) or the
    ''' native-USB analyzer in HID mode.
    ''' </summary>
    Public Interface IAnalyzerLink
        Inherits IDisposable

        ''' <summary>Name for messages: "COM7" or "HID".</summary>
        ReadOnly Property Name As String

        Sub Open()
        Sub Write(ByVal data As Byte())
        ''' <summary>Returns the bytes read, or 0 if nothing arrived within the timeout.</summary>
        Function Read(ByVal buffer As Byte(), ByVal offset As Integer, ByVal count As Integer, ByVal timeoutMilliseconds As Integer) As Integer
        Sub DiscardInput()
    End Interface

    Public NotInheritable Class SerialAnalyzerLink
        Implements IAnalyzerLink

        Private ReadOnly _port As SerialPort

        ''' <summary>Raised for UART errors (framing, overrun...). Not raised by HID.</summary>
        Public Event ErrorReceived As SerialErrorReceivedEventHandler

        Public Sub New(ByVal portName As String, ByVal baudRate As Integer)
            _port = New SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
            _port.Handshake = Handshake.None
            _port.DtrEnable = False
            _port.RtsEnable = False
            _port.ReadBufferSize = 65536
            _port.WriteBufferSize = 2048
            _port.WriteTimeout = 2000
            AddHandler _port.ErrorReceived, Sub(sender, e) RaiseEvent ErrorReceived(Me, e)
        End Sub

        Public ReadOnly Property Name As String Implements IAnalyzerLink.Name
            Get
                Return _port.PortName
            End Get
        End Property

        Public Property WriteTimeout As Integer
            Get
                Return _port.WriteTimeout
            End Get
            Set(ByVal value As Integer)
                _port.WriteTimeout = value
            End Set
        End Property

        Public Sub Open() Implements IAnalyzerLink.Open
            _port.Open()
        End Sub

        Public Sub Write(ByVal data As Byte()) Implements IAnalyzerLink.Write
            _port.Write(data, 0, data.Length)
        End Sub

        Public Function Read(ByVal buffer As Byte(), ByVal offset As Integer, ByVal count As Integer, ByVal timeoutMilliseconds As Integer) As Integer Implements IAnalyzerLink.Read
            _port.ReadTimeout = Math.Max(1, timeoutMilliseconds)
            Try
                Return _port.Read(buffer, offset, count)
            Catch ex As TimeoutException
                Return 0
            End Try
        End Function

        Public Sub DiscardInput() Implements IAnalyzerLink.DiscardInput
            _port.DiscardInBuffer()
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            _port.Dispose()
        End Sub
    End Class

    ''' <summary>
    ''' Packing of the serial protocol bytes into the 64-byte HID reports of the
    ''' native-USB analyzer (Firmware/RF Analyzer USB.X/usb_desc_hid.h): byte 0 is
    ''' the number of useful bytes (0..63), then the bytes. No report ID.
    ''' </summary>
    Public NotInheritable Class HidReportCodec
        Public Const ReportSize As Integer = 64
        Public Const PayloadMax As Integer = ReportSize - 1

        Private Sub New()
        End Sub

        ''' <summary>Reports to send, each ReportSize bytes.</summary>
        Public Shared Function Pack(ByVal data As Byte()) As IList(Of Byte())
            If data Is Nothing Then Throw New ArgumentNullException("data")
            Dim reports As New List(Of Byte())()
            Dim offset As Integer = 0
            Do
                Dim n As Integer = Math.Min(PayloadMax, data.Length - offset)
                Dim report(ReportSize - 1) As Byte
                report(0) = CByte(n)
                Array.Copy(data, offset, report, 1, n)
                reports.Add(report)
                offset += n
            Loop While offset < data.Length
            Return reports
        End Function

        ''' <summary>Useful bytes of a received report (without the report ID).</summary>
        Public Shared Function Unpack(ByVal report As Byte(), ByVal offset As Integer, ByVal length As Integer) As Byte()
            If report Is Nothing Then Throw New ArgumentNullException("report")
            If length < 1 Then Return New Byte() {}
            Dim n As Integer = Math.Min(Math.Min(CInt(report(offset)), PayloadMax), length - 1)
            Dim data(n - 1) As Byte
            Array.Copy(report, offset + 1, data, 0, n)
            Return data
        End Function
    End Class

    ''' <summary>
    ''' Native-USB analyzer in HID mode, through Windows' own HID driver (hid.dll):
    ''' nothing to install. Same approach as MuRF/Frimware/MuRF.X/tools/MurfHid.cs.
    ''' </summary>
    Public NotInheritable Class HidAnalyzerLink
        Implements IAnalyzerLink

        ' PROVISIONAL: Microchip's custom-HID demo ID, like the firmware.
        Public Const VendorId As Integer = &H4D8
        Public Const ProductId As Integer = &H3F
        Private Const DeviceIdToken As String = "vid_04d8&pid_003f"

        Private ReadOnly _path As String
        Private _handle As SafeFileHandle
        Private _inLength As Integer
        Private _outLength As Integer
        Private ReadOnly _pending As New Queue(Of Byte)()

        Public Sub New(ByVal devicePath As String)
            If String.IsNullOrEmpty(devicePath) Then Throw New ArgumentNullException("devicePath")
            _path = devicePath
        End Sub

        Public ReadOnly Property Name As String Implements IAnalyzerLink.Name
            Get
                Return "HID"
            End Get
        End Property

        ''' <summary>Device paths of the connected HID analyzers.</summary>
        Public Shared Function FindDevices() As IList(Of String)
            Dim found As New List(Of String)()
            Dim hidGuid As Guid
            HidD_GetHidGuid(hidGuid)
            Dim infoSet As IntPtr = SetupDiGetClassDevs(hidGuid, IntPtr.Zero, IntPtr.Zero, DigcfPresent Or DigcfDeviceInterface)
            If infoSet = InvalidHandleValue Then Return found
            Try
                Dim index As Integer = 0
                Do
                    Dim data As New SpDeviceInterfaceData()
                    data.cbSize = Marshal.SizeOf(GetType(SpDeviceInterfaceData))
                    If Not SetupDiEnumDeviceInterfaces(infoSet, IntPtr.Zero, hidGuid, index, data) Then Exit Do
                    index += 1
                    Dim required As Integer = 0
                    SetupDiGetDeviceInterfaceDetail(infoSet, data, IntPtr.Zero, 0, required, IntPtr.Zero)
                    If required <= 0 Then Continue Do
                    Dim detail As IntPtr = Marshal.AllocHGlobal(required)
                    Try
                        Marshal.WriteInt32(detail, If(IntPtr.Size = 8, 8, 6))
                        If SetupDiGetDeviceInterfaceDetail(infoSet, data, detail, required, required, IntPtr.Zero) Then
                            Dim path As String = Marshal.PtrToStringAuto(New IntPtr(detail.ToInt64() + 4))
                            If path IsNot Nothing AndAlso path.ToLowerInvariant().Contains(DeviceIdToken) Then
                                found.Add(path)
                            End If
                        End If
                    Finally
                        Marshal.FreeHGlobal(detail)
                    End Try
                Loop
            Finally
                SetupDiDestroyDeviceInfoList(infoSet)
            End Try
            Return found
        End Function

        Public Sub Open() Implements IAnalyzerLink.Open
            _handle = CreateFile(_path, GenericRead Or GenericWrite, FileShareRead Or FileShareWrite,
                                 IntPtr.Zero, OpenExisting, FileFlagOverlapped, IntPtr.Zero)
            If _handle.IsInvalid Then
                Throw New InvalidOperationException("Cannot open the HID analyzer: " & New Win32Exception(Marshal.GetLastWin32Error()).Message)
            End If
            Dim preparsed As IntPtr
            If Not HidD_GetPreparsedData(_handle, preparsed) Then
                Throw New InvalidOperationException("Cannot read the HID analyzer's capabilities.")
            End If
            Try
                Dim caps(63) As Byte
                HidP_GetCaps(preparsed, caps)
                _inLength = BitConverter.ToUInt16(caps, 4)    ' include the report ID byte
                _outLength = BitConverter.ToUInt16(caps, 6)
            Finally
                HidD_FreePreparsedData(preparsed)
            End Try
            If _inLength < 2 OrElse _outLength < 2 Then
                Throw New InvalidOperationException("The HID device does not have the analyzer's reports.")
            End If
        End Sub

        Public Sub Write(ByVal data As Byte()) Implements IAnalyzerLink.Write
            For Each report As Byte() In HidReportCodec.Pack(data)
                Dim buffer(_outLength - 1) As Byte        ' buffer(0) = report ID 0
                Array.Copy(report, 0, buffer, 1, Math.Min(report.Length, _outLength - 1))
                If Transfer(True, buffer, 2000) <> _outLength Then
                    Throw New TimeoutException("The HID analyzer did not take the command.")
                End If
            Next
        End Sub

        Public Function Read(ByVal buffer As Byte(), ByVal offset As Integer, ByVal count As Integer, ByVal timeoutMilliseconds As Integer) As Integer Implements IAnalyzerLink.Read
            If _pending.Count = 0 Then
                Dim report(_inLength - 1) As Byte
                Dim n As Integer = Transfer(False, report, Math.Max(1, timeoutMilliseconds))
                If n <= 1 Then Return 0
                For Each b As Byte In HidReportCodec.Unpack(report, 1, n - 1)
                    _pending.Enqueue(b)
                Next
            End If
            Dim copied As Integer = 0
            While copied < count AndAlso _pending.Count > 0
                buffer(offset + copied) = _pending.Dequeue()
                copied += 1
            End While
            Return copied
        End Function

        ''' <summary>Drops reports already queued by Windows for this handle.</summary>
        Public Sub DiscardInput() Implements IAnalyzerLink.DiscardInput
            _pending.Clear()
            Dim report(_inLength - 1) As Byte
            While Transfer(False, report, 1) > 0
            End While
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If _handle IsNot Nothing Then _handle.Dispose()
        End Sub

        ' Overlapped ReadFile/WriteFile with a timeout. Returns the bytes moved, or -1 on timeout.
        Private Function Transfer(ByVal isWrite As Boolean, ByVal buffer As Byte(), ByVal timeoutMilliseconds As Integer) As Integer
            Dim native As IntPtr = Marshal.AllocHGlobal(buffer.Length)
            Dim overlapped As IntPtr = Marshal.AllocHGlobal(32)
            Try
                For i As Integer = 0 To 31 Step 4
                    Marshal.WriteInt32(overlapped, i, 0)
                Next
                If isWrite Then Marshal.Copy(buffer, 0, native, buffer.Length)
                Using done As New ManualResetEvent(False)
                    Marshal.WriteIntPtr(overlapped, If(IntPtr.Size = 8, 24, 16), done.SafeWaitHandle.DangerousGetHandle())
                    Dim ok As Boolean = If(isWrite,
                                           WriteFile(_handle, native, buffer.Length, IntPtr.Zero, overlapped),
                                           ReadFile(_handle, native, buffer.Length, IntPtr.Zero, overlapped))
                    Dim errorCode As Integer = Marshal.GetLastWin32Error()
                    If Not ok AndAlso errorCode <> ErrorIoPending Then
                        Throw New InvalidOperationException("The HID analyzer was disconnected (" & New Win32Exception(errorCode).Message & ").")
                    End If
                    Dim moved As Integer
                    If Not done.WaitOne(timeoutMilliseconds) Then
                        CancelIoEx(_handle, overlapped)
                        GetOverlappedResult(_handle, overlapped, moved, True)
                        Return -1
                    End If
                    If Not GetOverlappedResult(_handle, overlapped, moved, False) Then
                        Throw New InvalidOperationException("The HID analyzer was disconnected.")
                    End If
                    If Not isWrite Then Marshal.Copy(native, buffer, 0, moved)
                    Return moved
                End Using
            Finally
                Marshal.FreeHGlobal(overlapped)
                Marshal.FreeHGlobal(native)
            End Try
        End Function

        ' --- Win32 ---
        Private Const DigcfPresent As Integer = &H2
        Private Const DigcfDeviceInterface As Integer = &H10
        Private Shared ReadOnly InvalidHandleValue As New IntPtr(-1)
        Private Const GenericRead As UInteger = &H80000000UI
        Private Const GenericWrite As UInteger = &H40000000UI
        Private Const FileShareRead As UInteger = 1
        Private Const FileShareWrite As UInteger = 2
        Private Const OpenExisting As UInteger = 3
        Private Const FileFlagOverlapped As UInteger = &H40000000UI
        Private Const ErrorIoPending As Integer = 997

        <StructLayout(LayoutKind.Sequential)>
        Private Structure SpDeviceInterfaceData
            Public cbSize As Integer
            Public InterfaceClassGuid As Guid
            Public Flags As Integer
            Public Reserved As IntPtr
        End Structure

        <DllImport("hid.dll")>
        Private Shared Sub HidD_GetHidGuid(ByRef hidGuid As Guid)
        End Sub
        <DllImport("hid.dll", SetLastError:=True)>
        Private Shared Function HidD_GetPreparsedData(ByVal handle As SafeFileHandle, ByRef preparsed As IntPtr) As Boolean
        End Function
        <DllImport("hid.dll")>
        Private Shared Function HidD_FreePreparsedData(ByVal preparsed As IntPtr) As Boolean
        End Function
        <DllImport("hid.dll")>
        Private Shared Function HidP_GetCaps(ByVal preparsed As IntPtr, ByVal caps As Byte()) As Integer
        End Function
        <DllImport("setupapi.dll", SetLastError:=True)>
        Private Shared Function SetupDiGetClassDevs(ByRef classGuid As Guid, ByVal enumerator As IntPtr, ByVal parent As IntPtr, ByVal flags As Integer) As IntPtr
        End Function
        <DllImport("setupapi.dll", SetLastError:=True)>
        Private Shared Function SetupDiEnumDeviceInterfaces(ByVal infoSet As IntPtr, ByVal infoData As IntPtr, ByRef classGuid As Guid, ByVal index As Integer, ByRef data As SpDeviceInterfaceData) As Boolean
        End Function
        <DllImport("setupapi.dll", SetLastError:=True, CharSet:=CharSet.Auto)>
        Private Shared Function SetupDiGetDeviceInterfaceDetail(ByVal infoSet As IntPtr, ByRef data As SpDeviceInterfaceData, ByVal detail As IntPtr, ByVal detailSize As Integer, ByRef requiredSize As Integer, ByVal infoData As IntPtr) As Boolean
        End Function
        <DllImport("setupapi.dll")>
        Private Shared Function SetupDiDestroyDeviceInfoList(ByVal infoSet As IntPtr) As Boolean
        End Function
        <DllImport("kernel32.dll", SetLastError:=True, CharSet:=CharSet.Auto)>
        Private Shared Function CreateFile(ByVal fileName As String, ByVal access As UInteger, ByVal share As UInteger, ByVal security As IntPtr, ByVal creation As UInteger, ByVal flags As UInteger, ByVal template As IntPtr) As SafeFileHandle
        End Function
        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function ReadFile(ByVal handle As SafeFileHandle, ByVal buffer As IntPtr, ByVal count As Integer, ByVal read As IntPtr, ByVal overlapped As IntPtr) As Boolean
        End Function
        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function WriteFile(ByVal handle As SafeFileHandle, ByVal buffer As IntPtr, ByVal count As Integer, ByVal written As IntPtr, ByVal overlapped As IntPtr) As Boolean
        End Function
        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function GetOverlappedResult(ByVal handle As SafeFileHandle, ByVal overlapped As IntPtr, ByRef transferred As Integer, ByVal wait As Boolean) As Boolean
        End Function
        <DllImport("kernel32.dll", SetLastError:=True)>
        Private Shared Function CancelIoEx(ByVal handle As SafeFileHandle, ByVal overlapped As IntPtr) As Boolean
        End Function
    End Class

End Namespace
