Option Strict On

Imports System.Drawing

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

	Public VisualDataTx(2) As Byte          'store the value of visual send

	Private _appIcon As Icon

	''' <summary>Application icon (antena.ico, embedded) for the windows' title bar and taskbar.</summary>
	Public ReadOnly Property AppIcon As Icon
		Get
			If _appIcon Is Nothing Then
				Using Stream As IO.Stream = GetType(Module1).Assembly.GetManifestResourceStream("RfAnalyzer.AppIcon.ico")
					_appIcon = New Icon(Stream)
				End Using
			End If
			Return _appIcon
		End Get
	End Property
End Module
