Option Strict On
Option Explicit On
Option Infer On

Imports System
Imports System.Collections.Generic
Imports System.Globalization
Imports System.IO
Imports System.Net
Imports System.Runtime.Serialization
Imports System.Runtime.Serialization.Json
Imports System.Text

Namespace Global.RfAnalyzer.Updates
    ''' <summary>The fields of a GitHub release that the update check reads.</summary>
    <DataContract>
    Public NotInheritable Class GitHubRelease
        <DataMember(Name:="tag_name")>
        Public Property TagName As String

        <DataMember(Name:="html_url")>
        Public Property HtmlUrl As String

        <DataMember(Name:="draft")>
        Public Property Draft As Boolean

        <DataMember(Name:="prerelease")>
        Public Property Prerelease As Boolean
    End Class

    ''' <summary>A published software version newer than the running one.</summary>
    Public NotInheritable Class AvailableUpdate
        Public Sub New(ByVal version As Version, ByVal url As String)
            Me.Version = version
            Me.Url = url
        End Sub

        Public ReadOnly Property Version As Version
        Public ReadOnly Property Url As String

        Public ReadOnly Property DisplayVersion As String
            Get
                Return Version.ToString(3)
            End Get
        End Property
    End Class

    ''' <summary>
    ''' Asks GitHub for the published releases and reports a newer Windows
    ''' software version. It only reads public data: nothing about the user
    ''' or the computer is sent. Software releases are tagged SOFT_vX.Y[.Z];
    ''' firmware (FIRM_v) and PCB tags are ignored.
    ''' </summary>
    Public Module UpdateCheck
        Public Const ReleasesApiUrl As String = "https://api.github.com/repos/martinandersen84/rf-analyzer/releases?per_page=30"
        Public Const ReleasesPageUrl As String = "https://github.com/martinandersen84/rf-analyzer/releases"
        Public Const SoftwareTagPrefix As String = "SOFT_v"

        ''' <summary>Version of a software tag ("SOFT_v1.2" gives 1.2.0), or Nothing for any other tag.</summary>
        Public Function ParseSoftwareTag(ByVal tag As String) As Version
            If tag Is Nothing OrElse Not tag.StartsWith(SoftwareTagPrefix, StringComparison.OrdinalIgnoreCase) Then
                Return Nothing
            End If
            Dim parsed As Version = Nothing
            If Not Version.TryParse(tag.Substring(SoftwareTagPrefix.Length), parsed) Then
                Return Nothing
            End If
            Return Normalize(parsed)
        End Function

        ''' <summary>Major.minor.build with missing parts as 0, so 1.2 equals 1.2.0.</summary>
        Public Function Normalize(ByVal value As Version) As Version
            If value Is Nothing Then
                Throw New ArgumentNullException(NameOf(value))
            End If
            Return New Version(value.Major, value.Minor, Math.Max(0, value.Build))
        End Function

        Public Function ParseReleases(ByVal json As String) As IList(Of GitHubRelease)
            If json Is Nothing Then
                Throw New ArgumentNullException(NameOf(json))
            End If
            Dim serializer As New DataContractJsonSerializer(GetType(List(Of GitHubRelease)))
            Using stream As New MemoryStream(Encoding.UTF8.GetBytes(json))
                Dim releases = TryCast(serializer.ReadObject(stream), List(Of GitHubRelease))
                Return If(releases, New List(Of GitHubRelease)())
            End Using
        End Function

        ''' <summary>The highest published software release above Current, or Nothing.</summary>
        Public Function FindNewer(ByVal releases As IEnumerable(Of GitHubRelease), ByVal current As Version) As AvailableUpdate
            If releases Is Nothing Then
                Throw New ArgumentNullException(NameOf(releases))
            End If
            If current Is Nothing Then
                Throw New ArgumentNullException(NameOf(current))
            End If

            Dim running As Version = Normalize(current)
            Dim best As AvailableUpdate = Nothing
            For Each release In releases
                If release Is Nothing OrElse release.Draft OrElse release.Prerelease Then
                    Continue For
                End If
                Dim candidate As Version = ParseSoftwareTag(release.TagName)
                If candidate Is Nothing OrElse candidate <= running Then
                    Continue For
                End If
                If best Is Nothing OrElse candidate > best.Version Then
                    Dim url As String = If(String.IsNullOrEmpty(release.HtmlUrl), ReleasesPageUrl, release.HtmlUrl)
                    best = New AvailableUpdate(candidate, url)
                End If
            Next
            Return best
        End Function

        ''' <summary>
        ''' Downloads the release list and compares it with Current. Blocking: call it
        ''' off the UI thread. Throws on network or format errors.
        ''' </summary>
        Public Function Check(ByVal current As Version, ByVal timeoutMilliseconds As Integer) As AvailableUpdate
            Dim request = DirectCast(WebRequest.Create(ReleasesApiUrl), HttpWebRequest)
            request.Method = "GET"
            request.Accept = "application/vnd.github+json"
            request.UserAgent = "RF-Analyzer/" & Normalize(current).ToString(3)
            request.Timeout = timeoutMilliseconds
            request.ReadWriteTimeout = timeoutMilliseconds

            Using response = DirectCast(request.GetResponse(), HttpWebResponse)
                Using reader As New StreamReader(response.GetResponseStream(), Encoding.UTF8)
                    Return FindNewer(ParseReleases(reader.ReadToEnd()), current)
                End Using
            End Using
        End Function
    End Module
End Namespace
