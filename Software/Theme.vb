Option Strict On

Imports System.Collections.Generic
Imports System.Drawing
Imports System.Drawing.Drawing2D
Imports System.Windows.Forms

''' <summary>
''' Flat, light look shared by the application windows. Fonts are set in the
''' designers (Segoe UI, Consolas for data); this adds colours and button style.
''' </summary>
Module Theme
	Public ReadOnly Accent As Color = Color.FromArgb(29, 99, 216)          'blue of the icon
	Public ReadOnly AccentHover As Color = Color.FromArgb(24, 82, 184)
	Public ReadOnly AccentPressed As Color = Color.FromArgb(19, 66, 150)
	Public ReadOnly Border As Color = Color.FromArgb(190, 196, 204)
	Public ReadOnly ButtonHover As Color = Color.FromArgb(232, 240, 252)
	Public ReadOnly ButtonPressed As Color = Color.FromArgb(214, 228, 248)
	Public ReadOnly DisabledBack As Color = Color.FromArgb(236, 237, 239)

	Public Enum StatusKind
		Off
		Busy
		Ok
	End Enum

	Private ReadOnly StatusDots As New Dictionary(Of StatusKind, Bitmap)()
	Private ReadOnly StyledButtons As New List(Of Button)()

	''' <summary>Styles every plain button under Root; Primary buttons get the accent colour.</summary>
	Public Sub ApplyTheme(ByVal Root As Control, ByVal Primary As IEnumerable(Of Button))
		Dim PrimarySet As New HashSet(Of Button)(Primary)
		For Each Child As Control In Root.Controls
			Dim AsButton As Button = TryCast(Child, Button)
			'D0..D7 receive indicators keep their own style: their colour is data.
			If AsButton IsNot Nothing AndAlso AsButton.FlatStyle <> FlatStyle.Popup Then
				StyleButton(AsButton, PrimarySet.Contains(AsButton))
			End If
			If Child.HasChildren Then
				ApplyTheme(Child, PrimarySet)
			End If
		Next
	End Sub

	Private Sub StyleButton(ByVal Target As Button, ByVal IsPrimary As Boolean)
		Target.FlatStyle = FlatStyle.Flat
		Target.UseVisualStyleBackColor = False
		Target.Cursor = Cursors.Hand
		If IsPrimary Then
			Target.FlatAppearance.BorderSize = 0
			Target.FlatAppearance.MouseOverBackColor = AccentHover
			Target.FlatAppearance.MouseDownBackColor = AccentPressed
			Target.Font = New Font(Target.Font, FontStyle.Bold)
		Else
			Target.FlatAppearance.BorderSize = 1
			Target.FlatAppearance.BorderColor = Border
			Target.FlatAppearance.MouseOverBackColor = ButtonHover
			Target.FlatAppearance.MouseDownBackColor = ButtonPressed
		End If
		Target.Tag = IsPrimary
		StyledButtons.Add(Target)
		PaintButtonState(Target)
		AddHandler Target.EnabledChanged, Sub(sender As Object, e As EventArgs) PaintButtonState(DirectCast(sender, Button))
	End Sub

	''' <summary>
	''' Repaints every styled button. Call after enabling or disabling a container:
	''' its buttons change state without raising EnabledChanged.
	''' </summary>
	Public Sub RefreshThemeStates()
		For Each Target As Button In StyledButtons
			If Not Target.IsDisposed Then
				PaintButtonState(Target)
			End If
		Next
	End Sub

	'Flat buttons keep their back colour when disabled; grey them explicitly.
	Private Sub PaintButtonState(ByVal Target As Button)
		Dim IsPrimary As Boolean = TypeOf Target.Tag Is Boolean AndAlso CBool(Target.Tag)
		If Not Target.Enabled Then
			Target.BackColor = DisabledBack
			Target.ForeColor = SystemColors.GrayText
		ElseIf IsPrimary Then
			Target.BackColor = Accent
			Target.ForeColor = Color.White
		Else
			Target.BackColor = Color.White
			Target.ForeColor = SystemColors.ControlText
		End If
	End Sub

	''' <summary>Status-bar text with a coloured dot.</summary>
	Public Sub SetStatus(ByVal Label As ToolStripStatusLabel, ByVal Text As String, ByVal Kind As StatusKind)
		Label.Text = Text
		Label.Image = StatusDot(Kind)
	End Sub

	Private Function StatusDot(ByVal Kind As StatusKind) As Bitmap
		Dim Dot As Bitmap = Nothing
		If StatusDots.TryGetValue(Kind, Dot) Then
			Return Dot
		End If

		Dim Fill As Color
		Select Case Kind
			Case StatusKind.Ok
				Fill = Color.FromArgb(34, 160, 84)
			Case StatusKind.Busy
				Fill = Color.FromArgb(230, 150, 20)
			Case Else
				Fill = Color.FromArgb(150, 155, 162)
		End Select

		Dot = New Bitmap(12, 12)
		Using G As Graphics = Graphics.FromImage(Dot)
			G.SmoothingMode = SmoothingMode.AntiAlias
			Using B As New SolidBrush(Fill)
				G.FillEllipse(B, 2, 2, 8, 8)
			End Using
		End Using
		StatusDots(Kind) = Dot
		Return Dot
	End Function
End Module
