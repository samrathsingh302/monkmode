'    Copyright (C) 2026 Samrath Singh
'
'    This file is part of MonkMode, a fork of Cold Turkey.
'    Source: https://github.com/samrathsingh302/monkmode
'
'    This program is free software: you can redistribute it and/or modify
'    it under the terms of the GNU General Public License as published by
'    the Free Software Foundation, either version 3 of the License, or
'    (at your option) any later version.
'
'    This program is distributed in the hope that it will be useful,
'    but WITHOUT ANY WARRANTY; without even the implied warranty of
'    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
'    GNU General Public License for more details.
'
'    You should have received a copy of the GNU General Public License
'    along with this program.  If not, see <https://www.gnu.org/licenses/>.

'    MonkMode - the arm door (15/12/2026, verified batch "arm door + block page", fix A).
'
'    `monkmode door` (no arguments) is run every minute as LocalSystem by the MonkMode-ArmDoor
'    scheduled task (tools\install.ps1). It reads arm REQUESTS a standard user left in
'    <install dir>\door\inbox\ and arms each valid one exactly as
'        monkmode block --sites <domains, comma-joined> --urls <parts, comma-joined> --until <end>
'    would (a flag with nothing to say is left out), so a block can be armed without a UAC prompt.
'    The door ONLY ADDS: it reaches no other verb or flag, and nothing in a request is ever a file
'    path, a flag or a number the door passes on - a request holds site names from the frozen table
'    below, typed web addresses and an end.
'
'    Typed addresses (26/12/2026): a word holding a `.` or a `/` is one. `quora.com` is a whole
'    site and goes to --sites; `youtube.com/shorts` is a part of one and goes to --urls. AddressFault
'    is the whole judgement, and ProtectedHosts is what no request can ever block.
'
'    WhatsApp (25/12/2026): the name `whatsapp` is the one that is no site. It adds
'        --apps WhatsApp.exe,WhatsApp.Root.exe --urls web.whatsapp.com
'    between --sites and --until, both values constants below (typed parts follow the page in
'    --urls), and alone it leaves --sites out.
'    It has no domain in the table and never gets one: a WhatsApp host in --sites cuts the
'    WhatsApp bridge off (row 1940).
'    Known, not changed here: `block` with --apps and no site source inherits the account's
'    default site list when one is set (Program.vb:300-303), so a `whatsapp` request alone would
'    then block those sites too, and a request with sites and no `whatsapp` inherits its default
'    apps. It can only add.
'
'    Request: inbox\<16 lower-case hex>.req, ASCII, <= 1024 bytes, ONE line ending in \n (\r\n
'    accepted):  v1 <name or address>[ <name or address>...] <YYYY-MM-DDTHH:MM>   (single spaces).
'    Validation is the same as ~\.claude\hooks\monk-arm.js plan() and its table, held together by
'    MonkMode.Tests\fixtures\typed-sites.json, which both sides run: at most 16 words, distinct
'    known names and at most 8 distinct addresses, at least one of either, the end a real local
'    date and time, at least 2 minutes and at most 7 days ahead of the door's own clock.
'    Result: outbox\<id>.txt, one line - `armed <end>` | `refused <short reason>` | `failed <exit code>`.
'    The product's output for the arm (the one-time unlock code included) goes NOWHERE: the
'    console is swapped for TextWriter.Null around the arm, and only the exit code is kept.
'
'    Everything that can touch the disk is confined to the door root it is given, and to the
'    entries it enumerates there itself: a link is deleted as the link, never followed, never
'    recursed; a door root, inbox or outbox that is itself a link is not used at all.

Option Explicit On
Option Strict Off

Imports System.Globalization
Imports System.IO
Imports System.Security.AccessControl
Imports System.Security.Principal
Imports System.Text
Imports System.Text.RegularExpressions

Module ArmDoor

    Friend Const DoorFolderName As String = "door"
    Friend Const InboxName As String = "inbox"
    Friend Const OutboxName As String = "outbox"
    Friend Const LogName As String = "door.log"
    Friend Const LockName As String = "door.lock"

    Friend Const MaxRequestBytes As Integer = 1024
    Friend Const MaxRequestsPerRun As Integer = 4
    Friend Const LogCapBytes As Long = 256 * 1024
    Friend ReadOnly UnterminatedMaxAge As TimeSpan = TimeSpan.FromMinutes(10)
    Friend ReadOnly ResultMaxAge As TimeSpan = TimeSpan.FromDays(1)

    ' `door` given any argument: usage, this exit, nothing processed.
    Friend Const ExitUsage As Integer = 1
    ' The exit code a result records when door processing itself threw (Main's catch-all code).
    Friend Const DoorErrorCode As Integer = 2

    ' ---- the frozen site table: monk-arm.js SITES, names, domains and order ----
    Private Const WhatsAppName As String = "whatsapp"
    Private ReadOnly SiteNames As String() = {"snapchat", "tiktok", "instagram", "reddit", "x", "youtube", WhatsAppName}
    Private ReadOnly SiteDomains As String()() = {
        New String() {"snapchat.com", "snap.com"},
        New String() {"tiktok.com", "vm.tiktok.com"},
        New String() {"instagram.com"},
        New String() {"reddit.com", "old.reddit.com", "new.reddit.com", "sh.reddit.com", "np.reddit.com", "redd.it", "i.redd.it"},
        New String() {"x.com", "twitter.com"},
        New String() {"youtube.com", "youtu.be"},
        New String() {}
    }
    ' What `whatsapp` adds instead of a domain. Constants: no request text ever reaches --apps, and
    ' only a typed part that passed AddressFault stands beside the page in --urls.
    ' Two names: the newer desktop build is reported to run as WhatsApp.Root.exe (web sources, not
    ' read off a running app), which the kill match does not find under WhatsApp.exe. Neither
    ' matches whatsapp-bridge.exe.
    Private Const WhatsAppApps As String = "WhatsApp.exe,WhatsApp.Root.exe"
    Private Const WhatsAppUrls As String = "web.whatsapp.com"

    ' A typed whole site that is one of these is the NAME, as if the name had been given.
    Private ReadOnly SiteAliases As New Dictionary(Of String, String)(StringComparer.Ordinal) From {
        {"snapchat.com", "snapchat"}, {"tiktok.com", "tiktok"}, {"instagram.com", "instagram"},
        {"reddit.com", "reddit"}, {"x.com", "x"}, {"twitter.com", "x"}, {"youtube.com", "youtube"}
    }

    ' What a typed address can never block: WhatsApp's hosts (the bridge), the work, study and mail
    ' sites, the sign-in pages, the clock witnesses (www.microsoft.com, www.apple.com and
    ' www.cloudflare.com: TrustedTime.vb - without them a block outlives its end after a shutdown)
    ' and the names of machines on the user's own network.
    Friend ReadOnly ProtectedHosts As String() = {
        "whatsapp.com", "whatsapp.net", "wa.me",
        "claude.ai", "claude.com", "anthropic.com",
        "github.com", "githubusercontent.com", "githubassets.com",
        "ac.uk", "gov.uk", "gradescope.com", "panopto.com", "panopto.eu", "turnitin.com", "turnitinuk.com",
        "microsoft.com", "cloud.microsoft", "microsoftonline.com", "live.com", "office.com", "office365.com",
        "outlook.com", "sharepoint.com", "onedrive.com", "msauth.net", "msftauth.net",
        "windows.net", "office.net", "skype.com",
        "gmail.com", "googlemail.com", "mail.google.com", "accounts.google.com", "accounts.google.co.uk",
        "googleapis.com", "gstatic.com",
        "apple.com", "cloudflare.com",
        "local", "localhost", "lan", "home", "internal", "intranet", "corp", "arpa",
        "ts.net", "tailscale.com", "syncthing.net"
    }

    ' What Blocker.BuildHostsEntries adds to a site with one dot, and only to that.
    Private ReadOnly MirrorPrefixes As String() = {"www.", "m.", "web.", "mobile."}

    ' monk-arm.js's limits and patterns. \z, never $: .NET's $ also matches before a final \n.
    Private Const MaxWords As Integer = 16
    Private Const MaxAddresses As Integer = 8
    Private Const MaxAddressChars As Integer = 100
    Private ReadOnly MinAhead As TimeSpan = TimeSpan.FromMinutes(2)
    Private ReadOnly MaxAhead As TimeSpan = TimeSpan.FromDays(7)
    Private ReadOnly WordRx As New Regex("^[a-z0-9:T./_@-]+\z", RegexOptions.CultureInvariant)
    ' Two or more labels of 1 to 63, none led or ended by "-"; the last is letters only or punycode.
    Private ReadOnly HostRx As New Regex("^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{0,58}[a-z0-9])\z", RegexOptions.CultureInvariant)
    Private ReadOnly BareEndingRx As New Regex("^(?:ac|co|com|edu|gov|ltd|me|net|ne|nom|nhs|or|org|plc|police|sch)\.[a-z]{2}\z", RegexOptions.CultureInvariant)
    Private ReadOnly SegmentRx As New Regex("^[a-z0-9_.@-]+\z", RegexOptions.CultureInvariant)
    Private ReadOnly EndRx As New Regex("^([0-9]{4})-([0-9]{2})-([0-9]{2})T([0-9]{2}):([0-9]{2})\z", RegexOptions.CultureInvariant)
    Private ReadOnly RequestNameRx As New Regex("^[0-9a-f]{16}\.req\z", RegexOptions.CultureInvariant)

    Friend Function TableNames() As String()
        Return CType(SiteNames.Clone(), String())
    End Function

    ' Nothing for a name outside the table.
    Friend Function TableDomains(ByVal name As String) As String()
        Dim i As Integer = Array.IndexOf(SiteNames, name)
        If i < 0 Then Return Nothing
        Return CType(SiteDomains(i).Clone(), String())
    End Function

    Friend Class DoorPlan
        Public Ok As Boolean
        Public Reason As String = ""
        Public Names As String() = New String() {}
        Public Domains As String() = New String() {}   ' --sites; empty when no whole site is asked for
        Public Parts As String() = New String() {}     ' the typed parts of a site, for --urls
        Public WhatsApp As Boolean
        Public EndWord As String = ""
    End Class

    Private Function Refuse(ByVal why As String) As DoorPlan
        Return New DoorPlan With {.Ok = False, .Reason = why}
    End Function

    ' monk-arm.js endDate(): the end word as a local DateTime, or Nothing when it is no real date
    ' and time (2026-02-30T10:00, 25:00, a time a clock change skips).
    Private Function EndLocal(ByVal word As String, ByVal tz As TimeZoneInfo) As DateTime?
        Dim m As Match = EndRx.Match(word)
        If Not m.Success Then Return Nothing
        Dim t As DateTime
        Try
            t = New DateTime(CInt(m.Groups(1).Value), CInt(m.Groups(2).Value), CInt(m.Groups(3).Value),
                             CInt(m.Groups(4).Value), CInt(m.Groups(5).Value), 0, DateTimeKind.Unspecified)
        Catch ex As ArgumentOutOfRangeException
            Return Nothing
        End Try
        If tz.IsInvalidTime(t) Then Return Nothing
        Return t
    End Function

    ' The local end as UTC. A fall-back hour that happens twice reads as its FIRST occurrence,
    ' as JavaScript's Date does for monk-arm.js.
    Private Function EndUtc(ByVal t As DateTime, ByVal tz As TimeZoneInfo) As DateTime
        Dim offset As TimeSpan = tz.GetUtcOffset(t)
        If tz.IsAmbiguousTime(t) Then
            For Each o As TimeSpan In tz.GetAmbiguousTimeOffsets(t)
                If o > offset Then offset = o
            Next
        End If
        Return DateTime.SpecifyKind(t - offset, DateTimeKind.Utc)
    End Function

    ' Protected: an entry, or anything under one. For a part of a site, the tail of one too: --urls
    ' is a plain text search in the address, so "e.ai/new" would hit claude.ai/new. A whole site is
    ' blocked by its exact host names, so "ft.com" leaves microsoft.com alone and only the site an
    ' entry sits under (google.com, for mail.google.com) is refused with it.
    Private Function IsProtected(ByVal host As String, ByVal whole As Boolean) As Boolean
        For Each entry As String In ProtectedHosts
            If host = entry OrElse host.EndsWith("." & entry, StringComparison.Ordinal) OrElse
               entry.EndsWith(If(whole, "." & host, host), StringComparison.Ordinal) Then Return True
        Next
        Return False
    End Function

    ' Why this typed address is refused, or "" when it may be blocked. The order is monk-arm.js's:
    ' the first fault found is the one answered.
    Private Function AddressFault(ByVal word As String) As String
        If word.Length > MaxAddressChars Then Return "an address longer than " & MaxAddressChars & " characters"
        Dim slash As Integer = word.IndexOf("/"c)
        Dim host As String = If(slash < 0, word, word.Substring(0, slash))
        If Not HostRx.IsMatch(host) Then Return "not a web address"
        If host.StartsWith("www.", StringComparison.Ordinal) Then Return "an address with www. in front"
        If BareEndingRx.IsMatch(host) Then Return "only the ending of an address"
        If host.Contains("whatsapp") OrElse host = "wa.me" OrElse host.EndsWith(".wa.me", StringComparison.Ordinal) Then
            Return "a WhatsApp address, use the name whatsapp"
        End If
        If IsProtected(host, slash < 0) Then Return "an address that is never blocked"
        If slash >= 0 Then
            For Each segment As String In word.Substring(slash + 1).Split("/"c)
                If segment = "." OrElse segment.Contains("..") OrElse Not SegmentRx.IsMatch(segment) Then Return "not a web address"
            Next
        End If
        Return ""
    End Function

    ' monk-arm.js plan(), word for word. The refusal reasons never quote the request: the
    ' result and the log are user-readable, and a request file is not trusted to be the user's own.
    Friend Function PlanWords(ByVal words As String(), ByVal nowUtc As DateTime, ByVal tz As TimeZoneInfo) As DoorPlan
        If words Is Nothing OrElse words.Length = 0 Then Return Refuse("no word was given")
        If words.Length > MaxWords Then Return Refuse("more than " & MaxWords & " words")
        For Each w As String In words
            If w Is Nothing OrElse Not WordRx.IsMatch(w) Then Return Refuse("a word holds a character outside a-z 0-9 : T . / _ @ -")
        Next
        Dim last As String = words(words.Length - 1)
        If Not EndRx.IsMatch(last) Then Return Refuse("the last word is not an end YYYY-MM-DDTHH:MM")
        Dim names As New List(Of String), addresses As New List(Of String)
        For i As Integer = 0 To words.Length - 2
            Dim w As String = words(i)
            If EndRx.IsMatch(w) Then Return Refuse("a second end")
            If w.Contains("."c) OrElse w.Contains("/"c) Then
                Dim fault As String = AddressFault(w)
                If fault <> "" Then Return Refuse(fault)
                Dim aliasOf As String = Nothing
                If SiteAliases.TryGetValue(w, aliasOf) Then w = aliasOf
            ElseIf Array.IndexOf(SiteNames, w) < 0 Then
                Return Refuse("an unknown site name")
            End If
            If names.Contains(w) OrElse addresses.Contains(w) Then Return Refuse("a repeated site name")
            If Array.IndexOf(SiteNames, w) >= 0 Then
                names.Add(w)
            Else
                If addresses.Count = MaxAddresses Then Return Refuse("more than " & MaxAddresses & " addresses")
                addresses.Add(w)
            End If
        Next
        If names.Count = 0 AndAlso addresses.Count = 0 Then Return Refuse("no site name")
        Dim endAt As DateTime? = EndLocal(last, tz)
        If Not endAt.HasValue Then Return Refuse("the end is no real date and time")
        Dim ahead As TimeSpan = EndUtc(endAt.Value, tz) - DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)
        If ahead < MinAhead Then Return Refuse("the end is less than 2 minutes from now")
        If ahead > MaxAhead Then Return Refuse("the end is more than 7 days from now")
        Dim ordered As New List(Of String), domains As New List(Of String), parts As New List(Of String)
        For i As Integer = 0 To SiteNames.Length - 1
            If names.Contains(SiteNames(i)) Then
                ordered.Add(SiteNames(i))
                domains.AddRange(SiteDomains(i))
            End If
        Next
        For Each a As String In addresses
            If a.Contains("/"c) Then
                parts.Add(a)
                Continue For
            End If
            domains.Add(a)
            ' `block` adds the mirrors itself to a site with one dot only: bbc.co.uk alone would
            ' leave www.bbc.co.uk open.
            If a.IndexOf("."c) <> a.LastIndexOf("."c) Then
                For Each prefix As String In MirrorPrefixes
                    domains.Add(prefix & a)
                Next
            End If
        Next
        Return New DoorPlan With {.Ok = True, .Names = ordered.ToArray(), .Domains = domains.Distinct(StringComparer.Ordinal).ToArray(),
                                  .Parts = parts.ToArray(), .WhatsApp = names.Contains(WhatsAppName), .EndWord = last}
    End Function

    ' A request line (its line end already removed): "v1 " then plan()'s words, single spaces.
    Friend Function PlanRequestLine(ByVal line As String, ByVal nowUtc As DateTime, ByVal tz As TimeZoneInfo) As DoorPlan
        If line Is Nothing OrElse line.IndexOf(ControlChars.Cr) >= 0 OrElse line.IndexOf(ControlChars.Lf) >= 0 Then Return Refuse("not one line")
        Dim tokens As String() = line.Split(" "c)
        If tokens(0) <> "v1" Then Return Refuse("not a v1 request")
        Dim words(tokens.Length - 2) As String
        Array.Copy(tokens, 1, words, 0, tokens.Length - 1)
        Return PlanWords(words, nowUtc, tz)
    End Function

    ' The ONE command line a request can reach. One arm, so everything in it ends together.
    Friend Function BlockArgsFor(ByVal p As DoorPlan) As String()
        Dim args As New List(Of String) From {"block"}
        If p.Domains.Length > 0 Then args.AddRange({"--sites", String.Join(",", p.Domains)})
        Dim urls As New List(Of String)
        If p.WhatsApp Then
            args.AddRange({"--apps", WhatsAppApps})
            urls.Add(WhatsAppUrls)
        End If
        urls.AddRange(p.Parts)
        If urls.Count > 0 Then args.AddRange({"--urls", String.Join(",", urls)})
        args.AddRange({"--until", p.EndWord})
        Return args.ToArray()
    End Function

    ' ---- inbox entries ----

    Friend Enum EntryKind
        Request
        NotPlain
        WrongName
        Oversize
    End Enum

    ' From the enumeration's own data: a directory or any reparse point (junction, symlink) is
    ' never opened; a wrong name or an oversize file is never read.
    Friend Function ClassifyEntry(ByVal name As String, ByVal attrs As FileAttributes, ByVal length As Long) As EntryKind
        If (attrs And (FileAttributes.ReparsePoint Or FileAttributes.Directory)) <> 0 Then Return EntryKind.NotPlain
        If name Is Nothing OrElse Not RequestNameRx.IsMatch(name) Then Return EntryKind.WrongName
        If length > MaxRequestBytes Then Return EntryKind.Oversize
        Return EntryKind.Request
    End Function

    Friend Enum ContentKind
        Line
        Oversize
        NotAscii
        Unterminated
    End Enum

    ' The bytes read (at most MaxRequestBytes + 1). `line` is the text before the final \n
    ' (and a \r before it) when the result is Line.
    Friend Function ClassifyContent(ByVal bytes As Byte(), ByRef line As String) As ContentKind
        line = ""
        If bytes.Length > MaxRequestBytes Then Return ContentKind.Oversize
        For Each b As Byte In bytes
            If b > &H7F Then Return ContentKind.NotAscii
        Next
        If bytes.Length = 0 OrElse bytes(bytes.Length - 1) <> 10 Then Return ContentKind.Unterminated
        Dim n As Integer = bytes.Length - 1
        If n > 0 AndAlso bytes(n - 1) = 13 Then n -= 1
        line = Encoding.ASCII.GetString(bytes, 0, n)
        Return ContentKind.Line
    End Function

    ' ---- the verb ----

    ' args: the whole command line, verb included. Returns ExitUsage when anything follows the
    ' verb (nothing is processed), else 0: every failure inside is logged and kept per request.
    Friend Function Run(ByVal args As String(), ByVal doorRoot As String, ByVal clockUtc As Func(Of DateTime),
                        ByVal tz As TimeZoneInfo, ByVal arm As Func(Of String(), Integer)) As Integer
        If args Is Nothing OrElse args.Length <> 1 Then Return ExitUsage
        Try
            Dim inbox As String = Path.Combine(doorRoot, InboxName)
            If Not Directory.Exists(inbox) Then Return 0
            If IsLink(doorRoot) Then Return 0
            ' One door at a time (the task allows one instance; an admin's hand-run is the other).
            ' A file in the admin-only door folder, not a Global\ name a standard user could squat;
            ' the file itself is SYSTEM + Administrators only (install.ps1 4c, or OpenLock below).
            Dim lockStream As FileStream
            Try
                lockStream = OpenLock(Path.Combine(doorRoot, LockName))
            Catch ex As IOException When (ex.HResult And &HFFFF) = ErrorSharingViolation
                Return 0   ' another door run holds it
            Catch ex As Exception
                Log(Path.Combine(doorRoot, LogName), clockUtc(), "door lock could not be taken (" & ex.GetType().Name & ") - nothing done")
                Return 0
            End Try
            Using lockStream
                ProcessDoor(doorRoot, clockUtc, tz, arm)
            End Using
        Catch
            ' The root vanished mid-run, or the clock threw: nothing armed, nothing lost.
        End Try
        Return 0
    End Function

    Private Const ErrorSharingViolation As Integer = 32

    ' The lock as it is, or - when missing - created with its own protected ACL (SYSTEM and
    ' Administrators full, nothing else), never the door folder's inherited Users read.
    Private Function OpenLock(ByVal lockPath As String) As FileStream
        If File.Exists(lockPath) Then Return New FileStream(lockPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None)
        Dim sec As New FileSecurity()
        sec.SetAccessRuleProtection(True, False)
        sec.AddAccessRule(New FileSystemAccessRule(New SecurityIdentifier(WellKnownSidType.LocalSystemSid, Nothing), FileSystemRights.FullControl, AccessControlType.Allow))
        sec.AddAccessRule(New FileSystemAccessRule(New SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, Nothing), FileSystemRights.FullControl, AccessControlType.Allow))
        Return New FileInfo(lockPath).Create(FileMode.CreateNew, FileSystemRights.Read Or FileSystemRights.Write, FileShare.None, 4096, FileOptions.None, sec)
    End Function

    Private Function IsLink(ByVal path As String) As Boolean
        Return (File.GetAttributes(path) And FileAttributes.ReparsePoint) <> 0
    End Function

    Private Sub ProcessDoor(ByVal doorRoot As String, ByVal clockUtc As Func(Of DateTime),
                            ByVal tz As TimeZoneInfo, ByVal arm As Func(Of String(), Integer))
        Dim logPath As String = Path.Combine(doorRoot, LogName)
        Dim inbox As String = Path.Combine(doorRoot, InboxName)
        If IsLink(inbox) Then
            Log(logPath, clockUtc(), "inbox is a link - nothing read, nothing deleted")
            Return
        End If

        Dim outbox As String = Path.Combine(doorRoot, OutboxName)
        Dim outboxUsable As Boolean = False
        Try
            If Not Directory.Exists(outbox) Then Directory.CreateDirectory(outbox)
            outboxUsable = Not IsLink(outbox)
            If outboxUsable Then PruneOutbox(outbox, clockUtc()) Else Log(logPath, clockUtc(), "outbox is a link - no results written")
        Catch ex As Exception
            Log(logPath, clockUtc(), "outbox unusable (" & ex.GetType().Name & ")")
            outboxUsable = False
        End Try

        Dim requests As New List(Of FileInfo)
        For Each e As FileSystemInfo In New DirectoryInfo(inbox).GetFileSystemInfos()
            Try
                Dim length As Long = If(TypeOf e Is FileInfo, DirectCast(e, FileInfo).Length, 0L)
                Select Case ClassifyEntry(e.Name, e.Attributes, length)
                    Case EntryKind.Request : requests.Add(DirectCast(e, FileInfo))
                    Case EntryKind.NotPlain : DeleteEntry(e, logPath, clockUtc(), "not a plain file")
                    Case EntryKind.WrongName : DeleteEntry(e, logPath, clockUtc(), "wrong name")
                    Case EntryKind.Oversize : DeleteEntry(e, logPath, clockUtc(), "over " & MaxRequestBytes & " bytes")
                End Select
            Catch ex As Exception
                Log(logPath, clockUtc(), SafeName(e.Name) & " skipped (" & ex.GetType().Name & ")")
            End Try
        Next

        ' Oldest first; at most MaxRequestsPerRun answered per run.
        requests.Sort(Function(a, b)
                          Dim c As Integer = a.CreationTimeUtc.CompareTo(b.CreationTimeUtc)
                          If c <> 0 Then Return c
                          Return String.CompareOrdinal(a.Name, b.Name)
                      End Function)
        Dim answered As Integer = 0
        For Each f As FileInfo In requests
            If answered >= MaxRequestsPerRun Then Exit For
            If HandleRequest(f, outbox, outboxUsable, logPath, clockUtc, tz, arm) Then answered += 1
        Next
    End Sub

    ' True when the request was consumed and answered (it counts toward MaxRequestsPerRun).
    Private Function HandleRequest(ByVal f As FileInfo, ByVal outbox As String, ByVal outboxUsable As Boolean,
                                   ByVal logPath As String, ByVal clockUtc As Func(Of DateTime),
                                   ByVal tz As TimeZoneInfo, ByVal arm As Func(Of String(), Integer)) As Boolean
        Dim id As String = f.Name.Substring(0, 16)
        Dim bytes As Byte()
        Try
            ' FileShare.Read only: while this handle is open the name cannot be deleted, renamed
            ' or rewritten, so the entry checked below is the entry read.
            Using fs As New FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.None)
                If (File.GetAttributes(f.FullName) And (FileAttributes.ReparsePoint Or FileAttributes.Directory)) <> 0 Then
                    bytes = Nothing
                Else
                    Dim buf(MaxRequestBytes) As Byte
                    Dim total As Integer = 0
                    Do
                        Dim n As Integer = fs.Read(buf, total, buf.Length - total)
                        If n <= 0 Then Exit Do
                        total += n
                    Loop While total < buf.Length
                    ReDim Preserve buf(total - 1)
                    bytes = buf
                End If
            End Using
        Catch ex As Exception
            ' Still being written, or unreadable: left for a later run, deleted once stale.
            If IsStale(f, clockUtc()) Then
                DeleteEntry(f, logPath, clockUtc(), "unreadable for over " & UnterminatedMaxAge.TotalMinutes & " minutes")
            End If
            Return False
        End Try

        If bytes Is Nothing Then
            DeleteEntry(f, logPath, clockUtc(), "not a plain file")
            Return False
        End If
        Dim line As String = ""
        Select Case ClassifyContent(bytes, line)
            Case ContentKind.Oversize
                DeleteEntry(f, logPath, clockUtc(), "over " & MaxRequestBytes & " bytes")
                Return False
            Case ContentKind.NotAscii
                DeleteEntry(f, logPath, clockUtc(), "not ASCII")
                Return False
            Case ContentKind.Unterminated
                If IsStale(f, clockUtc()) Then DeleteEntry(f, logPath, clockUtc(), "no line end after " & UnterminatedMaxAge.TotalMinutes & " minutes")
                Return False
        End Select

        ' Consumed BEFORE it is acted on: a request is answered at most once.
        Try
            File.Delete(f.FullName)
        Catch ex As Exception
            Log(logPath, clockUtc(), id & " could not be removed (" & ex.GetType().Name & ") - not acted on")
            Return False
        End Try

        Dim result As String
        Try
            If outboxUsable AndAlso File.Exists(Path.Combine(outbox, id & ".txt")) Then
                result = "refused id already used"
            Else
                Dim p As DoorPlan = PlanRequestLine(line, clockUtc(), tz)
                If Not p.Ok Then
                    result = "refused " & p.Reason
                Else
                    Dim code As Integer = ArmSilently(arm, BlockArgsFor(p))
                    result = If(code = 0, "armed " & p.EndWord, "failed " & code)
                End If
            End If
        Catch ex As Exception
            result = "failed " & DoorErrorCode
        End Try

        If outboxUsable Then
            Try
                WriteResult(outbox, id, result)
            Catch ex As Exception
                Log(logPath, clockUtc(), id & " result not written (" & ex.GetType().Name & ")")
            End Try
        End If
        Log(logPath, clockUtc(), id & " " & result)
        Return True
    End Function

    ' The arm's stdout and stderr go nowhere - the one-time unlock code included.
    Private Function ArmSilently(ByVal arm As Func(Of String(), Integer), ByVal args As String()) As Integer
        Dim oldOut As TextWriter = Console.Out
        Dim oldErr As TextWriter = Console.Error
        Console.SetOut(TextWriter.Null)
        Console.SetError(TextWriter.Null)
        Try
            Return arm(args)
        Finally
            Console.SetOut(oldOut)
            Console.SetError(oldErr)
        End Try
    End Function

    ' The production arm: the CLI's own `block` path, the exact arguments BlockArgsFor built.
    Friend Function ArmThroughBlock(ByVal args As String()) As Integer
        Return Program.Main(args)
    End Function

    Private Function IsStale(ByVal f As FileSystemInfo, ByVal nowUtc As DateTime) As Boolean
        f.Refresh()
        Dim age As TimeSpan = nowUtc - f.LastWriteTimeUtc
        ' A write time far in the future is a planted one: it would otherwise never age out.
        Return age > UnterminatedMaxAge OrElse age < -UnterminatedMaxAge
    End Function

    ' The entry itself only: a junction or a directory link is removed as the link, a directory
    ' is never recursed (a non-empty one stays, logged), a file link is removed as the link.
    Private Sub DeleteEntry(ByVal e As FileSystemInfo, ByVal logPath As String, ByVal nowUtc As DateTime, ByVal why As String)
        Try
            If (e.Attributes And FileAttributes.Directory) <> 0 Then
                Directory.Delete(e.FullName, False)
            Else
                File.Delete(e.FullName)
            End If
            Log(logPath, nowUtc, SafeName(e.Name) & " deleted: " & why)
        Catch ex As Exception
            Log(logPath, nowUtc, SafeName(e.Name) & " not deleted (" & ex.GetType().Name & "): " & why)
        End Try
    End Sub

    Private Sub PruneOutbox(ByVal outbox As String, ByVal nowUtc As DateTime)
        For Each e As FileSystemInfo In New DirectoryInfo(outbox).GetFileSystemInfos()
            Try
                If (e.Attributes And (FileAttributes.ReparsePoint Or FileAttributes.Directory)) = 0 AndAlso
                   nowUtc - e.LastWriteTimeUtc > ResultMaxAge Then
                    File.Delete(e.FullName)
                End If
            Catch
            End Try
        Next
    End Sub

    ' Written whole, then moved into place: a reader never sees half a line.
    Private Sub WriteResult(ByVal outbox As String, ByVal id As String, ByVal result As String)
        Dim tmp As String = Path.Combine(outbox, id & ".tmp")
        File.WriteAllText(tmp, result & vbLf, Encoding.ASCII)
        File.Move(tmp, Path.Combine(outbox, id & ".txt"), True)
    End Sub

    Private Sub Log(ByVal logPath As String, ByVal nowUtc As DateTime, ByVal text As String)
        Try
            Dim info As New FileInfo(logPath)
            If info.Exists AndAlso info.Length >= LogCapBytes Then File.Move(logPath, logPath & ".1", True)
            File.AppendAllText(logPath, nowUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) & " " & text & vbCrLf, Encoding.ASCII)
        Catch
        End Try
    End Sub

    ' An entry name as the log may show it: printable, short, never the raw text.
    Friend Function SafeName(ByVal name As String) As String
        Dim sb As New StringBuilder
        For Each ch As Char In If(name, "")
            If sb.Length >= 40 Then
                sb.Append("...")
                Exit For
            End If
            If (ch >= "a"c AndAlso ch <= "z"c) OrElse (ch >= "A"c AndAlso ch <= "Z"c) OrElse (ch >= "0"c AndAlso ch <= "9"c) OrElse ch = "."c OrElse ch = "-"c OrElse ch = "_"c Then
                sb.Append(ch)
            Else
                sb.Append("?"c)
            End If
        Next
        Return sb.ToString()
    End Function

    ' ---- the session-0 seam for Blocker.RegisterAndLaunchNotifier ----
    '
    ' The door arms as LocalSystem, in session 0. A notifier started there would win the
    ' Global\MonkMode_notify_single_instance mutex and count as "running" to the guardian
    ' (MM_guard Guardian.ShouldRelaunchNotifier, :272-276), so the guardian would never launch
    ' the one the user can see. In session 0 the CLI therefore writes no HKCU Run value and
    ' starts no notifier; the guardian launches it into the user's session within its tick.
    Friend Function NotifierMayLaunchFromSession(ByVal sessionId As Integer) As Boolean
        Return sessionId <> 0
    End Function

    ' -1 when it cannot be read, which keeps the launch exactly as it was before the door.
    Friend Function CurrentSessionId() As Integer
        Try
            Using p As Process = Process.GetCurrentProcess()
                Return p.SessionId
            End Using
        Catch
            Return -1
        End Try
    End Function

End Module
