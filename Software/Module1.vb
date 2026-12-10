Option Strict On

Imports System.IO
Imports RfAnalyzer.Protocol

Module Module1
	Public Const HEADER1 As Byte = &HFF     'header of TX and RX
	Public Const HEADER2 As Byte = &H55

	Public Const HIGH As Byte = &B11
	Public Const FIXED_FLOAT As Byte = &B10
	Public Const LEARNING_FLOAT As Byte = &B1
	Public Const LOW As Byte = &B0

	Public Const RX_BUFF_SIZE As Byte = 13  'RX buffer size
	Public Const TX_BUFF_SIZE As Byte = 7   'TX buffer size

	Public RxBuff(RX_BUFF_SIZE - 1) As Byte     'RX buffer
	Public TxBuff(TX_BUFF_SIZE - 1) As Byte     'TX buffer

	Public HexDataTx(2) As Byte             'store the value of hex send
	Public VisualDataTx(2) As Byte          'store the value of visual send

	Public Sub TxSend(ByVal TxArray() As Byte)
		Dim PulsLen As Byte
		If TxArray Is Nothing OrElse TxArray.Length <> 3 Then
			Throw New ArgumentException("RF data must contain exactly three bytes.", "TxArray")
		End If

		'choose PulseLenght according to user selection
		If frmMain.rd16mS.Checked = True Then
			PulsLen = 16
		ElseIf frmmain.rd32mS.Checked = True Then
			PulsLen = 32
		ElseIf frmMain.rd48mS.Checked = True Then
			PulsLen = 48
		ElseIf frmMain.rd64mS.Checked = True Then
			PulsLen = 64
		End If

		Dim Code24 As UInteger = (CUInt(TxArray(0)) << 16) Or (CUInt(TxArray(1)) << 8) Or CUInt(TxArray(2))
		TxBuff = RfProtocolV1.BuildTransmitFrame(Code24, PulsLen, Convert.ToInt32(frmMain.txtNumPulses.Value))

		Try
			If Not frmMain.Com.IsOpen Then
				Throw New InvalidOperationException("The serial port is not open.")
			End If
			frmMain.Com.Write(TxBuff, 0, TxBuff.Length)
			frmMain.AppendCommunicationLog("Sent: " & RfProtocolV1.FormatBytes(TxBuff))
		Catch ex As TimeoutException
			MessageBox.Show("Serial transmission timed out.", "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
		Catch ex As IOException
			MessageBox.Show("The serial device was disconnected.", "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
		Catch ex As InvalidOperationException
			MessageBox.Show(ex.Message, "RF Analyzer", MessageBoxButtons.OK, MessageBoxIcon.Exclamation)
		End Try
	End Sub
End Module
