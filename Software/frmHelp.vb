Public Class frmHelp
	Private Sub Form1_Load(sender As Object, e As EventArgs) Handles MyBase.Load
		Icon = AppIcon
		ApplyTheme(Me, New Button() {})
		rtbHelp.Rtf = My.Resources.Help
	End Sub
End Class