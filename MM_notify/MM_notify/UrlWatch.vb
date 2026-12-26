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

'    MonkMode - notifier: the URL watcher (v1.1 F2a pure layer, pins P56-P60;
'    F2b seam + live UIA, pins P54/P61)
'
'    Four side-effect-free functions plus the exact-home predicate. The first half
'    of this file is the whole decision surface of the F2 URL watcher: given a
'    foreground browser URL and the union of the active slots' patterns, decide
'    (a) what the URL reduces to, (b) whether it is blocked, (c) where to send the
'    browser instead, and (d) whether enough time has passed to act again. The
'    second half (S7, from "F2b" below) is the seam and the live UIAutomation
'    wrappers behind it. Same testable-core + live-wrapper shape as
'    Notifications.vb and SingleInstance.vb, so the entire DECISION surface is
'    brute-force unit-tested cross-assembly (mm_notify.UrlWatch.X via
'    InternalsVisibleTo) with no browser and no notifier in the room: the tests
'    assign the hooks, and no UIA type is ever loaded in a test run.
'
'    THE CONTRACT THAT SHAPES EVERY LINE: this layer is BEST-EFFORT NUDGING, not
'    enforcement. The hosts-file block (B2, self-healed by the service every 10s)
'    is what actually stops a site loading; a redirect only steers a browser that
'    is already able to reach the page. So every function here is TOTAL - it
'    returns a safe value for every input, including adversarial ones, and never
'    throws. A throw would surface inside the notifier's 2s timer, and a notifier
'    that dies stops doing user-session app-kill too: a URL parser must never be
'    able to take the app-kill loop down with it (R12, fail-soft).
'
'    Fail DIRECTION, where a choice was genuinely open (R1): prefer the reading
'    that blocks MORE. The two places this bit:
'      - a bare-host pattern ("youtube.com", no trailing slash) is a WHOLE-HOST
'        substring pattern, not the P58 home token - see IsExactHomeToken;
'      - a nonsense tick pair makes ShouldActOnHit say "act".
'    The one place it does not: a URL with no host at all normalises to "" rather
'    than to a hostless "/" token, because a hostless match would make
'    RedirectTargetFor emit "https:///" - acting on garbage, not blocking more.
'
'    This file is part of MonkMode (GPLv3).

Option Explicit On
Option Strict Off

Imports System.Runtime.InteropServices
Imports System.Text.RegularExpressions
Imports System.Windows.Automation

Friend Module UrlWatch

    '    P60: the minimum gap between two redirect actions, in milliseconds.
    '    5s, against the notifier's 2s watch beat. A single attempt can correct
    '    stray typing, but posts Enter at most once even if the omnibox still
    '    reads the old URL while loading. Notifier-only: no service/guardian
    '    copy of this constant exists, so no parity test is owed.
    Friend Const RedirectCooldownMs As Integer = 5000

    '    P59: where a youtube.com / m.youtube.com hit is sent (decision 12).
    '    Subscriptions rather than the YT home feed, precisely so the redirect
    '    cannot land back on a blocked page when the shipped shortform preset
    '    (P63) carries the "youtube.com/" home token.
    Friend Const YouTubeRedirect As String = "https://www.youtube.com/feed/subscriptions"

    ' ------------------------------------------------------------------
    ' P56 - NormalizeUrlForMatch
    ' ------------------------------------------------------------------

    '    Reduce a raw URL to the comparison token "<host><path>", lower-case,
    '    path-preserving. Pure, total, never throws. Returns "" for anything that
    '    can never be a hit.
    '
    '    In pin order: null/blank => ""; trim; lower-case invariant; a scheme
    '    other than http/https => "" (about:, data:, chrome:, edge:, brave:,
    '    file:, view-source:, mailto:, a bare drive letter, ...); strip the
    '    scheme; strip "userinfo@"; strip ":port"; strip a leading "www."; strip
    '    a TRAILING ROOT DOT (F12); drop "?query" / "#fragment" and everything
    '    after; append "/" when no path remains.
    '
    '    Scheme-less input is FIRST-CLASS, not an error path: the Chromium
    '    omnibox strips "https://" and "www." from the displayed Value when it is
    '    unfocused (see the 18/08/2026 omnibox-facts guide), so "youtube.com/watch"
    '    is the SHAPE this function will usually be handed in the field.
    '
    '    IDN/punycode is left exactly as it arrives - no IdnMapping conversion.
    '    IdnMapping throws on malformed labels, and this function may not throw;
    '    the cost is that a unicode host simply never matches an ASCII pattern
    '    (fail-soft, and the hosts-level block is the real enforcement).
    '
    '    IDEMPOTENT: Normalize(Normalize(x)) = Normalize(x), which is what lets
    '    UrlMatchesPatterns / RedirectTargetFor normalise their inputs defensively
    '    without caring whether the caller already did. Idempotence rests on the
    '    result carrying NO edge whitespace, so the authority and the path are
    '    re-trimmed after the strips that can expose some - see the comments at
    '    those two lines. (Before that they could not: "user@ b.com/x" reduced to
    '    " b.com/x", which a second pass then trimmed to something different, and
    '    which RedirectTargetFor would have sent out as "https:// b.com/".)
    Friend Function NormalizeUrlForMatch(ByVal raw As String) As String
        If raw Is Nothing Then Return ""
        Dim s As String = raw.Trim()
        If s.Length = 0 Then Return ""
        s = s.ToLowerInvariant()

        ' Scheme. Anything that is not http/https is never a hit. "http:host" is
        ' accepted alongside "http://host": the slashes are optional in the
        ' grammar and dropping the authority marker must not turn an http URL
        ' into a miss.
        Dim scheme As String = SchemeOf(s)
        If scheme.Length > 0 Then
            If scheme <> "http" AndAlso scheme <> "https" Then Return ""
            s = s.Substring(scheme.Length + 1)
        End If
        ' Protocol-relative ("//host/path") and the authority marker left by the
        ' scheme strip are the same two characters.
        If s.StartsWith("//", StringComparison.Ordinal) Then s = s.Substring(2)

        ' The authority ends at the first '/', '?' or '#'. Confining the
        ' userinfo and port strips to it is what stops a '@' or ':' inside a
        ' query string ("youtube.com?u=a@b") from eating the host.
        Dim aEnd As Integer = AuthorityEnd(s)
        Dim authority As String = s.Substring(0, aEnd)
        Dim rest As String = s.Substring(aEnd)

        ' userinfo: up to and including the LAST '@' in the authority (RFC 3986 -
        ' a password may itself contain '@').
        Dim at As Integer = authority.LastIndexOf("@"c)
        If at >= 0 Then authority = authority.Substring(at + 1)

        ' :port - everything from the first ':' of the authority to its end, port
        ' digits or not. A host never legitimately carries a colon otherwise, and
        ' dropping a malformed one ("youtube.com:abc") keeps the host matchable,
        ' which is the blocking direction. It is also what makes this function
        ' IDEMPOTENT: leaving "youtube.com:abc" in place would produce a token
        ' that a second pass reads as the scheme "youtube.com:" and discards.
        ' An IPv6 literal is collateral - "[::1]:8080" degrades to "[", a token
        ' that matches nothing. Fail-soft, and IPv6 in the omnibox is out of
        ' scope for a personal blocker.
        Dim colon As Integer = authority.IndexOf(":"c)
        If colon >= 0 Then authority = authority.Substring(0, colon)

        ' Re-trim the authority. The opening Trim only cleans the ENDS of the raw
        ' string; stripping userinfo or a port can expose whitespace that was
        ' interior a moment ago ("user@ b.com/x" -> " b.com"), and a host with a
        ' leading space matches nothing AND would ride into RedirectTargetFor as
        ' "https:// b.com/". Trimmed again after the www. strip for the same
        ' reason ("www. b.com"), which is also what keeps this function
        ' idempotent on those shapes. Interior whitespace is left alone: it is
        ' not recoverable, and a host that matches nothing is the fail-soft
        ' outcome anyway.
        authority = authority.Trim()

        ' A leading "www." only. "m." and every other subdomain is KEPT, because
        ' substring matching already lets "youtube.com/shorts" catch
        ' "m.youtube.com/shorts/x", and because P59's redirect needs to know it
        ' was the mobile host.
        If authority.StartsWith("www.", StringComparison.Ordinal) Then authority = authority.Substring(4).Trim()

        ' F12 (19/08/2026 bug-hunt, P2): the TRAILING ROOT DOT. "youtube.com." is
        ' the same site spelled fully-qualified - the browser reaches it (hosts
        ' matching is exact-name, so the hosts block misses it too), and before
        ' this the token read "youtube.com./shorts/abc", in which the pattern
        ' "youtube.com/" never occurs. The watcher was silent on exactly the case
        ' F2b exists to catch, and the watcher is the ONLY net for that shape.
        ' Stripping it WIDENS what matches, which is the blocking direction (R1).
        ' Dots and whitespace are peeled alternately until the authority stops
        ' changing, because either can expose the other ("youtube.com . " ->
        ' "youtube.com ." -> "youtube.com"): a single pass would leave a token
        ' that is not a fixed point, and IDEMPOTENCE is what lets every caller
        ' normalise defensively. The loop terminates because each iteration that
        ' continues has strictly shortened the string.
        Dim beforePeel As Integer
        Do
            beforePeel = authority.Length
            authority = authority.TrimEnd("."c).Trim()
        Loop While authority.Length <> beforePeel

        ' No host left => nothing real was navigated to. Returning "" (rather
        ' than a hostless "/") keeps RedirectTargetFor from ever emitting
        ' "https:///".
        If authority.Length = 0 Then Return ""

        ' Path: what is left before the first '?' or '#'. Trimmed for the same
        ' reason the authority is - the cut can expose a trailing space that was
        ' interior before it ("b.com/x ?q").
        Dim path As String = rest
        Dim cut As Integer = FirstIndexOfAny(path, "?"c, "#"c)
        If cut >= 0 Then path = path.Substring(0, cut)
        path = path.Trim()
        If Not path.StartsWith("/", StringComparison.Ordinal) Then path = "/"

        Return authority & path
    End Function

    '    The URL's host - everything before the first '/' of a NORMALISED token.
    '    "" for "" or for a token that somehow has no host. Pure, never throws.
    Friend Function HostOfNormalized(ByVal normalized As String) As String
        If String.IsNullOrEmpty(normalized) Then Return ""
        Dim slash As Integer = normalized.IndexOf("/"c)
        If slash < 0 Then Return normalized
        Return normalized.Substring(0, slash)
    End Function

    ' ------------------------------------------------------------------
    ' P58 - the exact-home token
    ' ------------------------------------------------------------------

    '    True when the RAW pattern is exactly "<host>/": a trailing slash and no
    '    further path. Such a pattern matches ONLY the bare home page - it is the
    '    one thing substring matching cannot express, since "youtube.com/" is a
    '    substring of every URL on the host.
    '
    '    Decided on the RAW text, not on the normalised form, and that is
    '    load-bearing. P56 appends "/" when no path remains, so "youtube.com" and
    '    "youtube.com/" NORMALISE to the same token; the trailing slash in the
    '    pattern file is the only surviving signal of the author's intent. Reading
    '    it post-normalisation would silently demote a bare-host pattern
    '    ("youtube.com", plainly meaning the whole site) to home-only - a
    '    narrowing, i.e. the fail-open direction. So:
    '        "youtube.com/"  -> home only          (the P63 shortform token)
    '        "youtube.com"   -> the whole host     (substring, blocks more)
    '    Scheme and case are irrelevant: "https://YouTube.com/" is the same token.
    Friend Function IsExactHomeToken(ByVal rawPattern As String) As Boolean
        If rawPattern Is Nothing Then Return False
        Dim t As String = rawPattern.Trim()
        If Not t.EndsWith("/", StringComparison.Ordinal) Then Return False
        ' A query or fragment anywhere in the pattern disqualifies it. P58 says
        ' EXACTLY "<host>/", and "youtube.com/?x/" only looks like one because
        ' normalisation throws the "?x" away; admitting it would demote a junk
        ' pattern to home-only, which is the narrowing (fail-open) direction.
        ' Refused here, so it stays an ordinary substring pattern and blocks the
        ' whole host instead - wrong in the safe direction.
        If t.IndexOf("?"c) >= 0 OrElse t.IndexOf("#"c) >= 0 Then Return False
        Dim n As String = NormalizeUrlForMatch(t)
        If n.Length = 0 Then Return False
        ' Exactly one '/', in last position: host + bare root, no further path.
        Return n.IndexOf("/"c) = n.Length - 1
    End Function

    ' ------------------------------------------------------------------
    ' P57 - UrlMatchesPatterns
    ' ------------------------------------------------------------------

    '    Is this URL covered by any of these patterns? Case-insensitive ORDINAL
    '    SUBSTRING, except for the P58 home token, which is checked first and
    '    compares for equality.
    '
    '    WIDEN-ONLY, for exactly the reason the app-kill matcher is
    '    (MonkMode.Tests\AppKillMatchTests.cs header): a token-exact URL matcher
    '    would be tidier but would NARROW the matched set, and narrowing on a
    '    blocking path is fail-open. Substring means a pattern catches every
    '    deeper path, every subdomain that ends in the pattern's host, and every
    '    query-stripped variant, with no rule per case.
    '
    '    Empty/blank URL, empty/Nothing pattern set, and patterns that normalise
    '    to "" all yield False. Pure, total, never throws; a Nothing element
    '    inside the collection is skipped, not fatal.
    Friend Function UrlMatchesPatterns(ByVal url As String, ByVal patterns As IEnumerable(Of String)) As Boolean
        Return MatchedPatternFor(url, patterns).Length > 0
    End Function

    '    The first pattern that covers this URL, in its NORMALISED form; "" when
    '    none does. UrlMatchesPatterns is this, reduced to a Boolean; kept public
    '    to the test assembly because "which pattern fired" is what makes a brute-
    '    force table readable when it disagrees with the expectation.
    '
    '    The home tokens are swept BEFORE the substring patterns, as P58 pins.
    '    For a Boolean the order is immaterial (it is an OR either way); it is
    '    pinned so that the reported pattern is stable.
    Friend Function MatchedPatternFor(ByVal url As String, ByVal patterns As IEnumerable(Of String)) As String
        Return MatchedPatternFor(url, patterns, Nothing)
    End Function

    ' Keep the raw rule too: "host" and "host/" normalise alike but block different pages.
    Private Function MatchedPatternFor(ByVal url As String, ByVal patterns As IEnumerable(Of String),
                                       ByRef matched As String) As String
        matched = ""
        If patterns Is Nothing Then Return ""
        Dim u As String = NormalizeUrlForMatch(url)
        If u.Length = 0 Then Return ""

        ' Pass 1: the exact-home tokens.
        For Each p As String In patterns
            If IsExactHomeToken(p) Then
                Dim n As String = NormalizeUrlForMatch(p)
                If n.Length > 0 AndAlso String.Equals(u, n, StringComparison.OrdinalIgnoreCase) Then
                    matched = p.Trim()
                    Return n
                End If
            End If
        Next

        ' Pass 2: substring.
        For Each p As String In patterns
            If Not IsExactHomeToken(p) Then
                Dim n As String = NormalizeUrlForMatch(p)
                If n.Length > 0 AndAlso u.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0 Then
                    matched = p.Trim()
                    Return n
                End If
            End If
        Next

        Return ""
    End Function

    ' ------------------------------------------------------------------
    ' P59 - RedirectTargetFor
    ' ------------------------------------------------------------------

    '    Where to send a browser sitting on a blocked URL: "https://<host>/" for
    '    the host it is already on, except youtube.com / m.youtube.com, which go
    '    to the subscriptions feed (decision 12) rather than the YT home feed.
    '    "" when nothing matched - and "" means the caller does NOTHING, which is
    '    why every no-match path returns it rather than some default page.
    '
    '    The target is built from the URL's OWN host, never from the pattern's:
    '    a pattern may be a bare path fragment, and steering the user to some
    '    other site's home page would be a surprise, not a block.
    '
    '    Loop note (deliberate, and the reason the YT exception exists): if the
    '    pattern set carries the home token for the same host - "instagram.com/"
    '    plus "instagram.com/reels" - then the target IS itself a hit. It is not
    '    repaired in this function: TickDecide marks it (WatchHit.FixedPoint) and
    '    Form1.WatchStep sends the browser to the static block page instead, or,
    '    with no page to show, still here, re-firing once per cooldown. The
    '    shipped preset (P63) pairs the only home token it ships, "youtube.com/",
    '    with the YT exception, so it keeps its target.
    '
    '    The YT exception has its own sub-case, on the same terms: a WHOLE-HOST
    '    "youtube.com" pattern (no trailing slash) blocks every YT path, the
    '    subscriptions feed included, so the target is a fixed point and the
    '    browser gets the block page. A user who wants the feed to survive writes
    '    the "youtube.com/" home token instead.
    '    F13 (19/08/2026 bug-hunt, P2): could this token really be the host of the
    '    page the browser is on? Pure, total.
    '
    '    THE SHAPE THIS EXISTS FOR: the omnibox reports FREE TEXT verbatim, so
    '    typing "why is youtube.com/shorts down" is read as a URL. It matches the
    '    pattern "youtube.com/shorts" (substring - correctly, and the MATCH is not
    '    touched here), and the target was then built from the derived host
    '    "why is youtube.com", i.e. the watcher typed "https://why is youtube.com/"
    '    into the address bar and pressed Enter. Interior whitespace is not
    '    recoverable at normalisation time (see the re-trim note in P56, which only
    '    cleans the EDGES), so the non-empty-authority guard there never fired.
    '
    '    In a FAIL-SOFT layer, no action beats wrong action: the hosts block is the
    '    enforcement and is untouched either way, so refusing to act on a host that
    '    cannot be a host costs one nudge and prevents a navigation the user never
    '    asked for. Deliberately NARROW in what it refuses - only the ACTION is
    '    gated, never the match:
    '      - whitespace and control characters: the free-text case, plus the NULs
    '        and tabs a hostile omnibox can carry;
    '      - any OTHER ASCII character outside [a-z0-9-._] (case-insensitive): the
    '        residue the strips leave behind on malformed input ("[" from an IPv6
    '        literal, a backslash from a UNC path, quotes, braces).
    '    NON-ASCII IS ALLOWED THROUGH: P56 deliberately leaves IDN/unicode hosts
    '    exactly as they arrive, and refusing them here would silently drop the
    '    nudge for a user whose --urls patterns are unicode too.
    Friend Function IsPlausibleRedirectHost(ByVal host As String) As Boolean
        If String.IsNullOrEmpty(host) Then Return False
        For i As Integer = 0 To host.Length - 1
            Dim c As Char = host(i)
            If Char.IsWhiteSpace(c) OrElse Char.IsControl(c) Then Return False
            If c < ChrW(128) Then
                If (c >= "a"c AndAlso c <= "z"c) OrElse (c >= "A"c AndAlso c <= "Z"c) _
                   OrElse (c >= "0"c AndAlso c <= "9"c) _
                   OrElse c = "-"c OrElse c = "."c OrElse c = "_"c Then Continue For
                Return False
            End If
        Next
        Return True
    End Function

    Friend Function RedirectTargetFor(ByVal url As String, ByVal patterns As IEnumerable(Of String)) As String
        Return RedirectTargetFor(url, patterns, Nothing)
    End Function

    Private Function RedirectTargetFor(ByVal url As String, ByVal patterns As IEnumerable(Of String),
                                       ByRef matched As String) As String
        If MatchedPatternFor(url, patterns, matched).Length = 0 Then Return ""
        Dim host As String = HostOfNormalized(NormalizeUrlForMatch(url))
        If host.Length = 0 Then Return ""
        ' F13: a hit whose host is not a plausible host is a hit on free text, not
        ' on a page. The MATCH stands (nothing above this line changed); only the
        ' ACTION is refused, which is always the safe direction here.
        If Not IsPlausibleRedirectHost(host) Then Return ""
        If host = "youtube.com" OrElse host = "m.youtube.com" Then Return YouTubeRedirect
        Return "https://" & host & "/"
    End Function

    ' ------------------------------------------------------------------
    ' P60 - ShouldActOnHit
    ' ------------------------------------------------------------------

    '    May the watcher act now, given when it last acted? Ticks are
    '    Environment.TickCount64 milliseconds; 0 (or any non-positive value)
    '    means "never acted", so the first hit always acts.
    '
    '    Total by construction, including against a caller that hands it
    '    nonsense: a backwards tick pair or a non-positive cooldown returns True
    '    (acting is the blocking direction, R1), and the only subtraction happens
    '    when 0 < last <= now, so no input can overflow it.
    Friend Function ShouldActOnHit(ByVal lastActionTick As Long, ByVal nowTick As Long, ByVal cooldownMs As Long) As Boolean
        If lastActionTick <= 0 Then Return True        ' never acted
        If nowTick < lastActionTick Then Return True   ' time went backwards
        If cooldownMs <= 0 Then Return True            ' no cooldown asked for
        Return (nowTick - lastActionTick) >= cooldownMs
    End Function

    ' ------------------------------------------------------------------
    ' F33 - the in-flight latch's stale bound
    ' ------------------------------------------------------------------

    '    F33 (19/08/2026 bug-hunt, P2): how long a watch pass may hold the
    '    re-entrancy latch before a later beat is allowed to start anyway.
    '
    '    60s = 30 beats of the 2s watcher, i.e. an order of magnitude beyond the
    '    slowest plausible UIA read. Every UIA call in a pass is untimed, and a
    '    provider that never RETURNS (as opposed to one that throws) used to leave
    '    the latch set for the life of the process: the watcher was silently dead
    '    for the whole boot, with no signal anywhere. A non-elevated user can name
    '    a stub "chrome.exe" and publish a hanging UIA provider, so that was one
    '    foreground activation away from switchable-off.
    Friend Const WatchPassStaleMs As Long = 60000

    '    May a new watch pass start? `inFlightSinceTick` is the Environment.TickCount64
    '    at which the pass currently holding the latch started, or 0 for "idle" -
    '    the same 0-means-never convention ShouldActOnHit uses for its mark (on a
    '    machine whose TickCount64 really is 0 the cost is one extra pass, once).
    '
    '    Total, and nonsense answers "start it": a mark from the future, or an
    '    absent bound, means the mark cannot be trusted, and KEEPING THE WATCHER
    '    ALIVE is the direction that preserves the nudge. The cost of a wrong
    '    "start" is one extra concurrent pass; the cost of a wrong "don't" is the
    '    watcher never running again, which is the bug this exists for.
    '
    '    THE HUNG PASS IS NOT KILLED - there is no safe way to abort a thread
    '    blocked in a cross-process UIA call, and Thread.Abort is gone from .NET
    '    anyway. It is simply no longer able to keep newer passes out; if it ever
    '    returns it must not clear a newer pass's mark, so the caller compares its
    '    OWN start tick under the latch lock before clearing it (Form1.UrlWatcher).
    Friend Function ShouldStartWatchPass(ByVal inFlightSinceTick As Long,
                                         ByVal nowTick As Long,
                                         ByVal staleAfterMs As Long) As Boolean
        If inFlightSinceTick <= 0 Then Return True          ' idle - nothing holds the latch
        If nowTick < inFlightSinceTick Then Return True     ' a mark from the future: junk
        If staleAfterMs <= 0 Then Return True               ' no bound asked for
        Return (nowTick - inFlightSinceTick) >= staleAfterMs
    End Function

    ' ------------------------------------------------------------------
    ' helpers (private, pure)
    ' ------------------------------------------------------------------

    '    The URL's scheme, lower-case and without its colon; "" when there is
    '    none. Scheme-less input is the common case (the unfocused omnibox), so
    '    "no scheme" must be an ordinary answer, never an error.
    '
    '    Two ambiguities the grammar cannot settle on its own:
    '      - "youtube.com:8080/watch" - "youtube.com" is a legal scheme token, so
    '        the colon is disambiguated by what FOLLOWS it: all-digits up to the
    '        next '/' means port, not scheme. ("localhost:3000" needs this too.)
    '      - a colon later in the path ("youtube.com/a:b") is not a scheme at all,
    '        so a '/' before the colon settles it immediately.
    Private Function SchemeOf(ByVal s As String) As String
        Dim colon As Integer = s.IndexOf(":"c)
        If colon <= 0 Then Return ""                      ' no colon, or a leading one
        Dim slash As Integer = s.IndexOf("/"c)
        If slash >= 0 AndAlso slash < colon Then Return ""  ' the colon is in the path
        Dim token As String = s.Substring(0, colon)
        If Not IsSchemeToken(token) Then Return ""
        Dim tailEnd As Integer = If(slash >= 0, slash, s.Length)
        Dim tail As String = s.Substring(colon + 1, tailEnd - colon - 1)
        If tail.Length > 0 Then
            If AllDigits(tail) Then Return ""            ' "host:8080/..." - a port, not a scheme
        Else
            ' Nothing between the colon and the path. "scheme://host" and a bare
            ' "about:" are schemes; "host:/path" (an empty port) is not, and
            ' reading it as one would drop a host that is still matchable.
            Dim afterColon As String = s.Substring(colon + 1)
            If afterColon.Length > 0 AndAlso Not afterColon.StartsWith("//", StringComparison.Ordinal) Then Return ""
        End If
        Return token
    End Function

    '    RFC 3986 scheme grammar: ALPHA *( ALPHA / DIGIT / "+" / "-" / "." ).
    '    Input is already lower-cased.
    Private Function IsSchemeToken(ByVal token As String) As Boolean
        If token.Length = 0 Then Return False
        If token(0) < "a"c OrElse token(0) > "z"c Then Return False
        For i As Integer = 1 To token.Length - 1
            Dim c As Char = token(i)
            If (c >= "a"c AndAlso c <= "z"c) OrElse (c >= "0"c AndAlso c <= "9"c) _
               OrElse c = "+"c OrElse c = "-"c OrElse c = "."c Then Continue For
            Return False
        Next
        Return True
    End Function

    '    True for a run of ASCII digits. ASCII deliberately, not Char.IsDigit,
    '    which also accepts unicode digit forms - a port is ASCII, and a host
    '    label carrying eastern-arabic numerals must not be read as one.
    '    Never called with "" (SchemeOf handles the empty tail on its own branch).
    Private Function AllDigits(ByVal s As String) As Boolean
        For i As Integer = 0 To s.Length - 1
            If s(i) < "0"c OrElse s(i) > "9"c Then Return False
        Next
        Return True
    End Function

    '    Index of the first '/', '?' or '#'; the string's length when there is
    '    none (i.e. the whole string is the authority).
    Private Function AuthorityEnd(ByVal s As String) As Integer
        For i As Integer = 0 To s.Length - 1
            Dim c As Char = s(i)
            If c = "/"c OrElse c = "?"c OrElse c = "#"c Then Return i
        Next
        Return s.Length
    End Function

    '    Index of whichever of the two characters appears first; -1 for neither.
    Private Function FirstIndexOfAny(ByVal s As String, ByVal a As Char, ByVal b As Char) As Integer
        For i As Integer = 0 To s.Length - 1
            If s(i) = a OrElse s(i) = b Then Return i
        Next
        Return -1
    End Function

    ' ==================================================================
    ' F2b (v1.1 S7) - the watcher: P54 targeting, the P61 seam, the live UIA
    ' ==================================================================
    '
    '    Everything below is the OUTSIDE of the decision surface: which windows we
    '    look at, how the URL is read, and how the redirect is performed. It obeys
    '    one rule above all others, and every Try in this half exists for it:
    '
    '        A UIA FAILURE MUST NEVER REACH THE NOTIFIER.
    '
    '    The notifier is also the user-session app-kill loop (Form1.appKillTimer),
    '    and mm_notify dying means blocked apps stop being killed - a URL nudge
    '    taking the kill loop down with it would be a bypass manufactured by a
    '    convenience feature (R12). So: every entry point here is TOTAL, every UIA
    '    call sits inside a Try that swallows, and Form1 additionally runs the whole
    '    pass on a POOL THREAD so a UIA call that BLOCKS (a busy browser can hold a
    '    cross-process UIA read for seconds) cannot stall the 2s app-kill beat
    '    either. Nothing here can lift, shorten or weaken a block: the hosts-file
    '    block (B2) is the enforcement, this is a nudge on top of it.

    '    P54: the processes whose foreground window is worth reading. Firefox is out
    '    of scope (it is not a Chromium Views omnibox; documented residual R13).
    Friend ReadOnly BrowserProcessNames As String() = {"chrome", "msedge", "brave"}

    '    Is this foreground process one we watch? Case-insensitive, tolerating a
    '    ".exe" suffix (Process.ProcessName has none; a caller or a test may).
    '
    '    EXACT, not the substring test the BLOCKING predicates use, and that is
    '    deliberate: this is a TARGETING axis, not a blocking one. Widening it does
    '    not block more - it makes the watcher hunt for an address bar inside
    '    unrelated apps, and the redirect actor's SetValue would then be typing a
    '    URL into whatever Edit control that app happens to expose. Narrow is the
    '    safe direction HERE; the cost of a miss is a browser we do not nudge, and
    '    the hosts block still stops the page loading.
    Friend Function IsWatchedBrowser(ByVal processName As String) As Boolean
        If processName Is Nothing Then Return False
        Dim n As String = processName.Trim()
        If n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) Then n = n.Substring(0, n.Length - 4)
        If n.Length = 0 Then Return False
        For Each b As String In BrowserProcessNames
            If String.Equals(n, b, StringComparison.OrdinalIgnoreCase) Then Return True
        Next
        Return False
    End Function

    '    F14 + F34 (19/08/2026 bug-hunt, both P2): the REDIRECT-TIME gate. May we
    '    act on this window? Pure, total - the two findings are one decision.
    '
    '    The redirect re-resolves the foreground window (the user may have
    '    alt-tabbed during the pool-thread UIA read, and typing into a window they
    '    are no longer looking at is indefensible), and everything that made that
    '    re-resolution SAFE used to rest on FindOmnibox:
    '
    '      F34: "a non-Chromium window has no element matching the omnibox id or
    '      class" is NOT a security property. AutomationId and ClassName are values
    '      a process publishes about its OWN controls; any app can expose a
    '      ControlType.Edit with AutomationId "view_1012" or a ClassName ending
    '      "OmniboxViewViews". IsWatchedBrowser was applied at READ time only, so
    '      MonkMode would SetFocus + SetValue + synthesise Enter into a window that
    '      was not a browser at all.
    '
    '      F14: even a genuine browser is the WRONG one if it is not the window the
    '      hit came from. Alt-tabbing from blocked Chrome to Edge on a half-written
    '      form navigated Edge away and lost the page state - the watcher acting on
    '      a window that was never shown to be on a blocked URL.
    '
    '    So BOTH must hold at redirect time: the foreground window is the very
    '    window whose address bar produced the hit, AND its process is a watched
    '    browser NOW (re-read, not carried over). Window identity subsumes "still
    '    on a blocked URL" for the alt-tab case and needs no pattern set down here.
    '    Zero handles are refused on both sides, so "no window was recorded" and
    '    "there is no foreground window" both mean DO NOTHING.
    '
    '    Refusing costs one nudge - the next beat past the cooldown tries again,
    '    and the hosts block never depended on this at all.
    Friend Function MayRedirectToWindow(ByVal readWindow As IntPtr,
                                        ByVal foregroundWindow As IntPtr,
                                        ByVal foregroundProcessName As String) As Boolean
        If readWindow = IntPtr.Zero Then Return False          ' no hit was read from a window
        If foregroundWindow = IntPtr.Zero Then Return False    ' nothing is in the foreground
        If readWindow <> foregroundWindow Then Return False    ' F14: a DIFFERENT window now
        Return IsWatchedBrowser(foregroundProcessName)         ' F34: and it must be a browser
    End Function

    ' ------------------------------------------------------------------
    ' P61 - the seam
    ' ------------------------------------------------------------------

    ' The original hooks let tests supply a whole read or redirect. The live pass
    ' uses the per-window steps below, also testable without loading UIAutomation.
    Friend Delegate Function ForegroundUrlReader() As String
    Friend Delegate Function ForegroundProcessNameReader() As String
    Friend Delegate Sub RedirectPerformer(ByVal target As String)

    '    One step of the live redirect (focus / type / Enter).
    Friend Delegate Sub RedirectStep()
    Friend Delegate Function PostWindowMessage(ByVal h As IntPtr, ByVal message As UInteger,
                                               ByVal key As UIntPtr, ByVal data As UIntPtr) As Boolean

    ' One read, one window. Never share a UIA element between passes (F33).
    Friend Class AddressBar
        Public ReadOnly Window As IntPtr
        Public ReadValue As ForegroundUrlReader
        Public TakeFocus As RedirectStep
        Public SetValue As Action(Of String)
        Public HasFocus As Func(Of Boolean)
        Public Foreground As Func(Of IntPtr)
        Public ProcessName As Func(Of IntPtr, String)
        Public Title As Func(Of String)
        Public Post As PostWindowMessage
        Public Tick As Func(Of Long)
        Public Pause As Action(Of Integer)

        Public Sub New(ByVal h As IntPtr)
            Window = h
        End Sub
    End Class

    Friend UrlReaderHook As ForegroundUrlReader = Nothing
    Friend ProcessNameHook As ForegroundProcessNameReader = Nothing
    Friend RedirectHook As RedirectPerformer = Nothing

    '    The foreground window's process name, or "" for anything unreadable.
    '    Never throws.
    Friend Function ForegroundProcessNameSafe() As String
        Try
            Dim hook As ForegroundProcessNameReader = ProcessNameHook
            If hook IsNot Nothing Then Return If(hook(), "")
            Return LiveForegroundProcessName()
        Catch ex As Exception
            Return ""
        End Try
    End Function

    '    The URL currently shown in the foreground browser's address bar, or "" for
    '    anything unreadable. Never throws.
    Friend Function ReadForegroundUrlSafe() As String
        Try
            Dim hook As ForegroundUrlReader = UrlReaderHook
            If hook IsNot Nothing Then Return If(hook(), "")
            Dim bar As AddressBar = LiveAddressBar()
            If bar Is Nothing Then Return ""
            Return If(bar.ReadValue(), "")
        Catch ex As Exception
            Return ""
        End Try
    End Function

    ' Without a window only an injected actor can run.
    Friend Function PerformRedirect(ByVal target As String) As Boolean
        If String.IsNullOrEmpty(target) Then Return False
        Try
            Dim hook As RedirectPerformer = RedirectHook
            If hook Is Nothing Then Return False
            hook(target)
            Return True
        Catch ex As Exception
            Return False
        End Try
    End Function

    ' ------------------------------------------------------------------
    ' the tick decision (P54 + P57-P60 + the seam, one total function)
    ' ------------------------------------------------------------------

    '    One watch beat: given the foreground process name, the union of the active
    '    slots' URL patterns and the tick pair, return the URL to redirect to, or
    '    "" for "do nothing". Reads the address bar THROUGH THE SEAM, and only
    '    after three gates have passed:
    '
    '      1. the foreground process is a watched browser (P54) - so a non-browser
    '         foreground never causes a UIA read at all;
    '      2. at least one non-blank pattern exists - so a machine with no armed
    '         block, or armed blocks that carry no --urls, never reads either. This
    '         gate is what makes "the watcher does NOTHING when no slot has
    '         patterns" a property of the code rather than of the pattern matcher's
    '         behaviour on an empty set;
    '      3. the P60 cooldown has elapsed - checked BEFORE the read, because a
    '         read we are forbidden to act on is pure cost.
    '
    '    TOTAL: the whole body is wrapped, so a hook that throws, a collection that
    '    throws while enumerating, or any future addition here yields "" (do
    '    nothing) rather than an exception in the notifier. "Do nothing" is the
    '    correct failure value for a nudge - the hosts block is unaffected by it.
    Friend Function TickTarget(ByVal processName As String,
                               ByVal patterns As IEnumerable(Of String),
                               ByVal lastActionTick As Long,
                               ByVal nowTick As Long) As String
        ' Batch 15/12 fix B: the --urls half of TickDecide, with no site slots - so this is
        ' the same four gates and the same RedirectTargetFor it always was.
        Dim hit As WatchHit = TickDecide(processName, patterns, Nothing, "", lastActionTick, nowTick,
                                         AddressOf ReadForegroundUrlSafe)
        If hit.Kind = WatchHitKind.Url Then Return hit.Target
        Return ""
    End Function

    ' ==================================================================
    ' Batch 15/12/2026 fix B - the block page for --sites hosts
    ' ==================================================================
    '
    '    A --sites block sinkholes the host, so the browser shows "This site can't be
    '    reached". The watcher now ALSO notices a front tab whose host the hosts file
    '    blocks, and sends it to a static local page that says until when. DISPLAY ONLY:
    '    the hosts block is the enforcement and nothing here reads or writes it.

    '    How long one host's toast stays latched after it was shown.
    Friend Const SiteToastLatchMs As Long = 5L * 60L * 1000L

    '    The static page shipped beside mm_notify.exe (MM_notify.vbproj content item).
    Friend Const BlockPageFileName As String = "blocked.html"

    '    Parity twin of Blocker.HostsVariantPrefixes (MonkMode\Blocker.vb).
    Private ReadOnly SiteVariantPrefixes As String() = {"www.", "m.", "web.", "mobile."}

    '    The exact host names the hosts file carries for ONE typed site: the parity copy of
    '    Blocker.NormalizeDomain + the BuildHostsEntries expansion (a one-dot domain without
    '    "www." also gets www./m./web./mobile.). Parity-pinned against
    '    Blocker.BuildHostsEntries by SiteRedirectTests. Pure; never throws.
    Friend Function HostsNamesForSite(ByVal site As String) As List(Of String)
        Dim names As New List(Of String)
        If site Is Nothing Then Return names
        Dim d As String = site.Trim().ToLowerInvariant()
        If d.Contains("://") Then d = d.Substring(d.IndexOf("://") + 3)
        Dim slash As Integer = d.IndexOf("/"c)
        If slash >= 0 Then d = d.Substring(0, slash)
        d = d.Trim()
        If d = "" Then Return names
        names.Add(d)
        If Not d.StartsWith("www.") AndAlso d.IndexOf("."c) = d.LastIndexOf("."c) Then
            For Each prefix As String In SiteVariantPrefixes
                names.Add(prefix & d)
            Next
        End If
        Return names
    End Function

    '    Does the hosts file block this front-tab host, for any of these sites? `host` is
    '    HostOfNormalized(NormalizeUrlForMatch(url)), so its leading "www." is already gone -
    '    which is also what the unfocused omnibox shows - hence "www." & host is checked too.
    '    EXACT NAME, never substring: "notinstagram.com" and "instagram.com.evil.example" are
    '    not instagram.com. Pure; never throws.
    Friend Function HostCoveredBySites(ByVal host As String, ByVal sites As IEnumerable(Of String)) As Boolean
        If String.IsNullOrEmpty(host) OrElse sites Is Nothing Then Return False
        Dim h As String = host.Trim().ToLowerInvariant()
        If h = "" Then Return False
        For Each s As String In sites
            For Each n As String In HostsNamesForSite(s)
                If String.Equals(n, h, StringComparison.Ordinal) OrElse
                   String.Equals(n, "www." & h, StringComparison.Ordinal) Then Return True
            Next
        Next
        Return False
    End Function

    '    One slot as the site watcher sees it: its sites and its three stamps, all decrypted
    '    to en-CA plaintext by the reader ("" = absent; anything unparseable = present but
    '    unmeasurable). WindowSites are the slot's ScheduleSpec "sites=" list.
    Friend Class SiteSlot
        Public Sites As New List(Of String)
        Public UntilText As String = ""
        Public StartAtText As String = ""
        Public WindowUntilText As String = ""
        Public WindowSites As New List(Of String)
    End Class

    '    Covered = some live slot blocks the host. Remaining = the LATEST end among them on
    '    the HighWater timeline, or Nothing when any covering slot has no knowable end (a
    '    pending slot, an unmeasurable stamp): printing an earlier end than the real one would
    '    be a false promise, so no time is shown at all.
    Friend Class SiteCoverage
        Public Covered As Boolean = False
        Public Remaining As TimeSpan? = Nothing
    End Class

    '    Does this deadline still hold against the mark? Absent => no; elapsed => no; present
    '    but unmeasurable => yes with no end (fail towards "blocked"); else yes with the span.
    Private Function DeadlineHolds(ByVal deadlineText As String, ByVal highWaterText As String,
                                   ByRef remaining As TimeSpan?) As Boolean
        remaining = Nothing
        If String.IsNullOrEmpty(deadlineText) Then Return False
        Dim r As TimeSpan? = Notifications.RemainingFromMark(deadlineText, highWaterText)
        If r Is Nothing Then Return True
        If r.Value.TotalSeconds <= 0 Then Return False
        remaining = r
        Return True
    End Function

    '    The one fold both questions share. A slot's sites are live when its own Until is
    '    still ahead of HighWater (running), when it is PENDING (StartAt set, no Until - the
    '    service keeps its sites in hosts, Service1.SlotContributesLists), or when its schedule
    '    window is open (ScheduleActiveUntil ahead, which also covers WindowSites). An expired
    '    slot contributes nothing. `test` says whether a site list counts.
    Private Function FoldSlots(ByVal slots As IEnumerable(Of SiteSlot), ByVal highWaterText As String,
                               ByVal test As Func(Of List(Of String), Boolean)) As SiteCoverage
        Dim result As New SiteCoverage
        If slots Is Nothing Then Return result
        Dim latest As TimeSpan? = Nothing
        Dim endUnknown As Boolean = False
        For Each s As SiteSlot In slots
            If s Is Nothing Then Continue For
            Dim spans As New List(Of TimeSpan?)
            Dim r As TimeSpan? = Nothing
            If DeadlineHolds(s.UntilText, highWaterText, r) AndAlso test(s.Sites) Then spans.Add(r)
            If String.IsNullOrEmpty(s.UntilText) AndAlso Not String.IsNullOrEmpty(s.StartAtText) AndAlso test(s.Sites) Then spans.Add(Nothing)
            If DeadlineHolds(s.WindowUntilText, highWaterText, r) AndAlso (test(s.Sites) OrElse test(s.WindowSites)) Then spans.Add(r)
            For Each span As TimeSpan? In spans
                result.Covered = True
                If span Is Nothing Then
                    endUnknown = True
                ElseIf latest Is Nothing OrElse span.Value > latest.Value Then
                    latest = span
                End If
            Next
        Next
        If result.Covered AndAlso Not endUnknown Then result.Remaining = latest
        Return result
    End Function

    '    Is this host blocked by a live slot, and until when? Total: any failure => not
    '    covered, i.e. the watcher does nothing.
    Friend Function SiteCoverageFor(ByVal host As String, ByVal slots As IEnumerable(Of SiteSlot),
                                    ByVal highWaterText As String) As SiteCoverage
        Try
            If String.IsNullOrEmpty(host) Then Return New SiteCoverage
            Return FoldSlots(slots, highWaterText, Function(l) HostCoveredBySites(host, l))
        Catch ex As Exception
            Return New SiteCoverage
        End Try
    End Function

    '    Until when is a --urls target blocked? The same fold, over slots whose Sites hold their
    '    URL PATTERNS (Form1.RawUrlSlots): the latest end among those that match it, Nothing
    '    when it is not known. Total.
    Friend Function UrlRemainingFor(ByVal target As String, ByVal slots As IEnumerable(Of SiteSlot),
                                    ByVal highWaterText As String) As TimeSpan?
        Try
            Return FoldSlots(slots, highWaterText, Function(l) UrlMatchesPatterns(target, l)).Remaining
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    ' Recheck the rule that fired, not the destination or another path on its host.
    Friend Function PatternStillLive(ByVal pattern As String, ByVal slots As IEnumerable(Of SiteSlot),
                                     ByVal highWaterText As String) As Boolean
        Try
            If String.IsNullOrEmpty(pattern) Then Return False
            Return FoldSlots(slots, highWaterText, Function(rules) rules.Exists(
                Function(p) String.Equals(If(p, "").Trim(), pattern, StringComparison.OrdinalIgnoreCase))).Covered
        Catch ex As Exception
            Return False
        End Try
    End Function

    '    Does any live slot carry a site at all? The site half's read gate. Total.
    Friend Function HasLiveSite(ByVal slots As IEnumerable(Of SiteSlot), ByVal highWaterText As String) As Boolean
        Try
            Return FoldSlots(slots, highWaterText, Function(l) HasAnyPattern(l)).Covered
        Catch ex As Exception
            Return False
        End Try
    End Function

    '    The page target: file:///<exe folder>/blocked.html#h=<host>&u=<until>&r=<remaining>,
    '    every path segment and every fragment value percent-encoded. "" (no redirect) for a
    '    folder that is not a plain drive-letter path, or for no host. Pure; never throws.
    Friend Function BlockPageTarget(ByVal exeFolder As String, ByVal host As String,
                                    ByVal untilText As String, ByVal remainingText As String) As String
        Try
            If String.IsNullOrWhiteSpace(exeFolder) OrElse String.IsNullOrEmpty(host) Then Return ""
            If exeFolder.Length < 3 Then Return ""     ' "C:" is drive-relative, not a folder
            Dim full As String = System.IO.Path.Combine(exeFolder, BlockPageFileName)
            Dim drive As Char = Char.ToUpperInvariant(full(0))
            If drive < "A"c OrElse drive > "Z"c OrElse full(1) <> ":"c Then Return ""
            If full(2) <> "\"c AndAlso full(2) <> "/"c Then Return ""
            Dim sb As New System.Text.StringBuilder("file:///")
            sb.Append(drive).Append(":"c)
            For Each seg As String In full.Substring(3).Split("\"c, "/"c)
                If seg = "" OrElse seg = "." OrElse seg = ".." Then Return ""
                sb.Append("/"c).Append(Uri.EscapeDataString(seg))
            Next
            sb.Append("#h=").Append(Uri.EscapeDataString(host))
            sb.Append("&u=").Append(Uri.EscapeDataString(If(untilText, "")))
            sb.Append("&r=").Append(Uri.EscapeDataString(If(remainingText, "")))
            Return sb.ToString()
        Catch ex As Exception
            Return ""
        End Try
    End Function

    '    Remembers when each host's toast was last shown, so one host toasts at most once
    '    per span. Thread-safe (the pass runs on a pool thread).
    Friend Class HostLatch
        ' At most one successful redirect per cooldown can toast. Keep only
        ' the hosts which can still be inside the five-minute span.
        Private Const MaxHosts As Integer = CInt(SiteToastLatchMs \ RedirectCooldownMs)
        Private ReadOnly marks As New List(Of (Host As String, Tick As Long))
        Private ReadOnly gate As New Object()
        Private ReadOnly spanMs As Long

        Public Sub New(ByVal spanMs As Long)
            Me.spanMs = spanMs
        End Sub

        '    True (and the host is latched from nowTick) when it was not taken in the last span.
        Public Function TryTake(ByVal host As String, ByVal nowTick As Long) As Boolean
            If String.IsNullOrEmpty(host) Then Return False
            SyncLock gate
                marks.RemoveAll(Function(m) ShouldActOnHit(m.Tick, nowTick, spanMs))
                If marks.Count >= MaxHosts OrElse marks.Exists(
                    Function(m) String.Equals(m.Host, host, StringComparison.OrdinalIgnoreCase)) Then Return False
                marks.Add((host, nowTick))
                Return True
            End SyncLock
        End Function
    End Class

    '    Is this omnibox text a local path ("C:/...", "C:\...")? Chromium can show the block
    '    page without its file:/// scheme, and NormalizeUrlForMatch would then read the drive
    '    letter as the host "c" - so the site half never acts on one (no redirect loop).
    Friend Function LooksLikeLocalPath(ByVal raw As String) As Boolean
        If raw Is Nothing Then Return False
        Dim s As String = raw.Trim()
        If s.Length < 3 Then Return False
        Dim c As Char = Char.ToLowerInvariant(s(0))
        Return c >= "a"c AndAlso c <= "z"c AndAlso s(1) = ":"c AndAlso (s(2) = "/"c OrElse s(2) = "\"c)
    End Function

    '    Recognize the installed block page without file:/// so a hit on its path cannot loop.
    '    Split before decoding so %2F cannot create a separator. Strip a query or fragment
    '    only from the last part because folder names can contain #. Pure and never throws.
    Friend Function IsBlockPageAddress(ByVal raw As String, ByVal exeFolder As String,
                                       Optional ByVal submittedTarget As String = Nothing) As Boolean
        Try
            If Not LooksLikeLocalPath(raw) OrElse String.IsNullOrEmpty(exeFolder) Then Return False
            Dim shown As String = raw.Trim().Replace("\"c, "/"c)
            Dim page As String = System.IO.Path.Combine(exeFolder, BlockPageFileName).Replace("\"c, "/"c)
            Dim expected As String() = page.Split("/"c)
            Dim parts As String() = shown.Split("/"c, expected.Length)
            If parts.Length <> expected.Length Then Return False

            Dim last As Integer = parts.Length - 1
            Dim cut As Integer = FirstIndexOfAny(parts(last), "?"c, "#"c)
            If cut >= 0 Then
                ' For loop prevention the path alone suffices. For confirmation,
                ' a visible fragment belonging to a different tab must not count.
                If submittedTarget IsNot Nothing Then
                    Dim fragment = submittedTarget.IndexOf("#"c)
                    ' A key just before Enter goes with it, so the fragment may be longer.
                    If fragment < 0 OrElse Not Uri.UnescapeDataString(parts(last).Substring(cut)).StartsWith(
                        Uri.UnescapeDataString(submittedTarget.Substring(fragment)), StringComparison.OrdinalIgnoreCase) Then Return False
                End If
                parts(last) = parts(last).Substring(0, cut)
            End If

            For i As Integer = 0 To last
                ' Try the displayed text first in case the name literally contains an escape like %20.
                If String.Equals(parts(i), expected(i), StringComparison.OrdinalIgnoreCase) Then Continue For
                If Not String.Equals(Uri.UnescapeDataString(parts(i)), expected(i), StringComparison.OrdinalIgnoreCase) Then Return False
            Next
            Return True
        Catch ex As Exception
            Return False
        End Try
    End Function

    Friend Enum WatchHitKind
        None
        Url
        Site
    End Enum

    '    What one beat decided: nothing, a --urls redirect to Target, or a blocked Host with
    '    its Remaining span (Nothing = no knowable end). A --urls hit also carries the Address
    '    it was read from, its Host, and FixedPoint: Target would itself be a hit (never set for
    '    a local file).
    Friend Class WatchHit
        Public Kind As WatchHitKind = WatchHitKind.None
        Public Target As String = ""
        Public Address As String = ""
        Public Pattern As String = ""
        Public FixedPoint As Boolean = False
        Public Host As String = ""
        Public Remaining As TimeSpan? = Nothing
    End Class

    '    One watch beat, both halves, ONE address-bar read. The gates of TickTarget, with the
    '    pattern gate widened to "a pattern OR a live site"; then a --urls match wins with its
    '    exact present target, and only a URL no pattern redirects is tested against the
    '    sites. `readUrl` is the address-bar reader (production: ReadForegroundUrlSafe), taken
    '    as a parameter so a test needs no process-global hook. Total: any throw => None.
    Friend Function TickDecide(ByVal processName As String,
                               ByVal patterns As IEnumerable(Of String),
                               ByVal siteSlots As IEnumerable(Of SiteSlot),
                               ByVal highWaterText As String,
                               ByVal lastActionTick As Long,
                               ByVal nowTick As Long,
                               ByVal readUrl As ForegroundUrlReader) As WatchHit
        Try
            If Not IsWatchedBrowser(processName) Then Return New WatchHit
            Dim hasPatterns As Boolean = HasAnyPattern(patterns)
            Dim hasSites As Boolean = HasLiveSite(siteSlots, highWaterText)
            If Not hasPatterns AndAlso Not hasSites Then Return New WatchHit
            If Not ShouldActOnHit(lastActionTick, nowTick, RedirectCooldownMs) Then Return New WatchHit
            If readUrl Is Nothing Then Return New WatchHit
            Dim url As String = readUrl()
            If url Is Nothing OrElse url.Length = 0 Then Return New WatchHit
            Dim hit As New WatchHit
            If hasPatterns Then
                Dim t As String = RedirectTargetFor(url, patterns, hit.Pattern)
                If t.Length > 0 Then
                    hit.Kind = WatchHitKind.Url
                    hit.Target = t
                    hit.Address = url
                    hit.Host = HostOfNormalized(NormalizeUrlForMatch(url))
                    hit.FixedPoint = Not LooksLikeLocalPath(url) AndAlso UrlMatchesPatterns(t, patterns)
                    Return hit
                End If
            End If
            If hasSites AndAlso Not LooksLikeLocalPath(url) Then
                Dim host As String = HostOfNormalized(NormalizeUrlForMatch(url))
                If host.Length = 0 OrElse Not IsPlausibleRedirectHost(host) Then Return hit
                Dim cov As SiteCoverage = SiteCoverageFor(host, siteSlots, highWaterText)
                If cov.Covered Then
                    hit.Kind = WatchHitKind.Site
                    hit.Host = host
                    hit.Remaining = cov.Remaining
                End If
            End If
            Return hit
        Catch ex As Exception
            Return New WatchHit
        End Try
    End Function

    '    v1.1 S7b (P45), DISPLAY-ONLY: does this pattern set name the same HOST the
    '    redirect target points at? Used solely to decide WHICH SLOT gets credited
    '    with a redirect in the stats sidecar - it steers no browser and gates no
    '    action, so a wrong answer mislabels a number and nothing else.
    '
    '    Host equality, not pattern matching, because the target is where the browser
    '    was SENT, not what it hit: RedirectTargetFor emits "https://<matched host>/",
    '    whose host is the one piece of the original hit that survives. Both sides go
    '    through NormalizeUrlForMatch first, so the P59 YouTube special case still
    '    resolves ("https://www.youtube.com/feed/subscriptions" and "youtube.com/shorts"
    '    both reduce to host "youtube.com").
    '
    '    KNOWN under-attribution, accepted: a slot whose only pattern is a subdomain
    '    form ("m.youtube.com/shorts") does not own a target on "youtube.com", so its
    '    redirect lands in the lifetime and day totals with no slot label. Widening the
    '    comparison to a suffix match would credit the wrong block instead, which is
    '    worse. Pure; never throws.
    Friend Function PatternsOwnTarget(ByVal target As String, ByVal patterns As IEnumerable(Of String)) As Boolean
        Try
            Dim targetHost As String = HostOfNormalized(NormalizeUrlForMatch(target))
            If targetHost = "" Then Return False
            If patterns Is Nothing Then Return False
            For Each p As String In patterns
                If p Is Nothing Then Continue For
                If String.Equals(HostOfNormalized(NormalizeUrlForMatch(p)), targetHost, StringComparison.Ordinal) Then Return True
            Next
            Return False
        Catch ex As Exception
            Return False
        End Try
    End Function

    '    Does this set carry at least one pattern with any content? Nothing entries
    '    and blanks do not count - a slot armed with no --urls stores "", which
    '    splits to a list of empties, and acting on that would mean "read the
    '    address bar forever for nothing".
    Friend Function HasAnyPattern(ByVal patterns As IEnumerable(Of String)) As Boolean
        If patterns Is Nothing Then Return False
        For Each p As String In patterns
            If p IsNot Nothing AndAlso p.Trim().Length > 0 Then Return True
        Next
        Return False
    End Function

    ' ------------------------------------------------------------------
    ' the live UIA layer - NEVER reached from a test (the hooks stand in)
    ' ------------------------------------------------------------------

    '    The Chromium omnibox's UIA AutomationId. NOT a contract and NOT the same
    '    across the three browsers - it is a Views view-class ordinal, so it shifts
    '    with the build. Measured 18/08/2026 by tools\smoke\f2-url-smoke.ps1:
    '    Brave "view_1012" (and Chrome the same, per the research note), but Edge
    '    "view_1021". Hence the ClassName pass below, which is what actually catches
    '    Edge.
    Private Const OmniboxAutomationId As String = "view_1012"

    '    The omnibox's Views class name - the SUFFIX, not the whole string: Chrome
    '    and Edge report "OmniboxViewViews" and Brave reports
    '    "BraveOmniboxViewViews" (both measured 18/08/2026 by the same probe). A
    '    suffix test covers all three and any similarly-prefixed fork; an equality
    '    test would have silently missed Brave.
    Private Const OmniboxClassNameSuffix As String = "OmniboxViewViews"

    Private Const WmKeyDown As UInteger = &H100UI
    Private Const WmKeyUp As UInteger = &H101UI
    Private ReadOnly VkReturn As New UIntPtr(13UI)

    <DllImport("user32.dll")>
    Private Function GetForegroundWindow() As IntPtr
    End Function

    <DllImport("user32.dll", SetLastError:=True)>
    Private Function GetWindowThreadProcessId(ByVal hWnd As IntPtr, ByRef lpdwProcessId As UInteger) As UInteger
    End Function

    <DllImport("user32.dll", EntryPoint:="PostMessageW", ExactSpelling:=True)>
    Private Function PostMessage(ByVal h As IntPtr, ByVal message As UInteger,
                                 ByVal key As UIntPtr, ByVal data As UIntPtr) As Boolean
    End Function

    <DllImport("user32.dll", EntryPoint:="GetWindowTextW", ExactSpelling:=True, CharSet:=CharSet.Unicode)>
    Private Function GetWindowText(ByVal h As IntPtr, ByVal text As System.Text.StringBuilder, ByVal size As Integer) As Integer
    End Function

    '    Not UIA, and for another process's window not a message either: Windows
    '    returns the title it holds, so a busy browser cannot stall this.
    Private Function LiveWindowTitle(ByVal h As IntPtr) As String
        Dim text As New System.Text.StringBuilder(512)
        GetWindowText(h, text, text.Capacity)
        Return text.ToString()
    End Function

    '    The process name (no ".exe") behind a window handle, "" when the handle is
    '    Zero or the process has already gone. Callers wrap.
    Private Function ProcessNameOfWindow(ByVal h As IntPtr) As String
        If h = IntPtr.Zero Then Return ""
        Dim pid As UInteger = 0UI
        GetWindowThreadProcessId(h, pid)
        If pid = 0UI Then Return ""
        Using p As Process = Process.GetProcessById(CInt(pid))
            Return If(p.ProcessName, "")
        End Using
    End Function

    '    The foreground window's process name (no ".exe"), "" when there is no
    '    foreground window or the process has already gone. Callers wrap.
    Private Function LiveForegroundProcessName() As String
        Return ProcessNameOfWindow(GetForegroundWindow())
    End Function

    '    Read the FOREGROUND window's address bar. Foreground only, by design: a
    '    background window's omnibox would be a different browser window the user
    '    is not looking at, and a background TAB has no omnibox of its own at all
    '    (one Views omnibox per window, showing the ACTIVE tab). So a blocked page
    '    sitting in a background tab is a documented F2 residual - it is the hosts
    '    block's job, not the watcher's.
    '
    '    POLL, NEVER SUBSCRIBE. Chrome's native UIA provider floods property-change
    '    events on every keystroke (it froze NVDA for seconds); this is called once
    '    per 2s beat from a pool thread and holds no subscription.
    Friend Function LiveAddressBar() As AddressBar
        Try
            Dim h As IntPtr = GetForegroundWindow()
            If h = IntPtr.Zero OrElse Not IsWatchedBrowser(ProcessNameOfWindow(h)) Then Return Nothing
            Dim root As AutomationElement = AutomationElement.FromHandle(h)
            If root Is Nothing Then Return Nothing
            Dim box As AutomationElement = FindOmnibox(root)
            If box Is Nothing Then Return Nothing
            Dim vp As ValuePattern = TryCast(box.GetCurrentPattern(ValuePattern.Pattern), ValuePattern)
            If vp Is Nothing OrElse vp.Current.IsReadOnly Then Return Nothing
            Return New AddressBar(h) With {
                .ReadValue = Function() vp.Current.Value, .TakeFocus = AddressOf box.SetFocus,
                .SetValue = AddressOf vp.SetValue, .HasFocus = Function() box.Current.HasKeyboardFocus,
                .Foreground = AddressOf GetForegroundWindow, .ProcessName = AddressOf ProcessNameOfWindow,
                .Title = Function() LiveWindowTitle(h),
                .Post = AddressOf PostMessage, .Tick = Function() Environment.TickCount64,
                .Pause = AddressOf System.Threading.Thread.Sleep
            }
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

    ' Which page is showing, whatever is typed in the bar. "(3) WhatsApp" is the same
    ' page as "WhatsApp". "" when unreadable. Never throws.
    Friend Function PageTitle(ByVal bar As AddressBar) As String
        Try
            If bar Is Nothing OrElse bar.Title Is Nothing Then Return ""
            Return Regex.Replace(If(bar.Title(), ""), "^\(\d+\+?\)\s*", "")
        Catch ex As Exception
            Return ""
        End Try
    End Function

    ' Could a page be showing this in the bar? A page's address never has a space in it.
    Friend Function LooksLikeAddress(ByVal text As String) As Boolean
        If text Is Nothing Then Return False
        Return text.Contains("://") OrElse LooksLikeLocalPath(text) OrElse Regex.IsMatch(text, "^\S*[\w\]][.:]\w\S*$")
    End Function

    ' "direct/inbox" after a site's home is another page of it. "kk" or "what?" is typing.
    Friend Function ExtendsAddress(ByVal suffix As String) As Boolean
        Return Regex.IsMatch(suffix, "^\S*[/?#=]\w\S*$")
    End Function

    ' F14/F34: recheck the foreground and its process after any slow UIA work.
    Friend Function IsForegroundBrowser(ByVal bar As AddressBar) As Boolean
        Dim process As String = bar.ProcessName(bar.Window)
        Return MayRedirectToWindow(bar.Window, bar.Foreground(), process)
    End Function

    Friend Function CanAct(ByVal bar As AddressBar, ByVal ownsPass As Func(Of Boolean)) As Boolean
        Return IsForegroundBrowser(bar) AndAlso ownsPass()
    End Function

    ' SetValue only edits. Post directly to the window that passed the gate. The
    ' unsigned scan/transition bits must also survive widening to 64 bits.
    Friend Function PressEnter(ByVal h As IntPtr, ByVal post As PostWindowMessage) As Boolean
        Return post(h, WmKeyDown, VkReturn, New UIntPtr(&H1C0001UI)) AndAlso
               post(h, WmKeyUp, VkReturn, New UIntPtr(&HC01C0001UI))
    End Function

    ' Queuing the key isn't confirmation. Poll briefly on the pool thread.
    Friend Function SawSubmission(ByVal bar As AddressBar, ByVal ownsPass As Func(Of Boolean)) As Boolean
        Const waitMs As Integer = 500
        Const pollMs As Integer = 50
        Const lastProbe As Integer = waitMs \ pollMs
        Dim started As Long = bar.Tick()
        For probe As Integer = 0 To lastProbe
            If Not bar.HasFocus() Then Return CanAct(bar, ownsPass)
            Dim left As Long = waitMs - (bar.Tick() - started)
            If probe = lastProbe OrElse left <= 0 OrElse Not ownsPass() Then Exit For
            bar.Pause(CInt(Math.Min(CLng(pollMs), left)))
        Next
        Return False
    End Function

    ' IF FOCUS FAILS, NOTHING IS TYPED AND NO KEY IS SENT. Even a window-targeted
    ' Enter could activate a button on the page if the address bar did not get focus.
    Friend Function PerformRedirectSteps(ByVal takeFocus As RedirectStep,
                                         ByVal typeTarget As RedirectStep,
                                         ByVal pressEnter As RedirectStep) As Boolean
        If takeFocus Is Nothing OrElse typeTarget Is Nothing OrElse pressEnter Is Nothing Then Return False
        Try
            takeFocus()
            typeTarget()
            pressEnter()
            Return True
        Catch ex As Exception
            Return False
        End Try
    End Function

    '    The address-bar element inside a browser window, or Nothing.
    '
    '    Two ways in, most specific first, each isolated so a provider that throws
    '    on one still gets the other tried:
    '      1. ControlType=Edit AND AutomationId="view_1012" - Chrome and Brave;
    '      2. ControlType=Edit AND a ClassName ending "OmniboxViewViews" - Edge
    '         (whose id ordinal is view_1021) and Brave's "BraveOmniboxViewViews".
    '    Neither pass alone covers all three browsers - that is the measured fact
    '    behind having both (18/08/2026 probe).
    '
    '    THERE IS DELIBERATELY NO "just take the first Edit control" FALLBACK. If
    '    neither pass identifies the box, we do not know we are looking at an
    '    address bar, and the actor's next move is to TYPE INTO whatever we hand it
    '    - a find bar, a search field, a form on the page. Giving up costs the
    '    nudge; the hosts block still stops the page, and the probe script (which
    '    DOES print the first-Edit fallback) is what would show a future Chromium
    '    renaming this. Name is not matched on either ("Address and search bar" is
    '    localised, so it would miss on a non-English Windows).
    '
    '    Both passes are scoped to the browser WINDOW's subtree, and the browser
    '    CHROME (toolbar/omnibox) is a Views tree separate from the page's renderer
    '    tree, so this does not force renderer accessibility on.
    Private Function FindOmnibox(ByVal root As AutomationElement) As AutomationElement
        Dim isEdit As New PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit)
        Dim byId As AutomationElement = TryFindFirst(root, New AndCondition(isEdit,
            New PropertyCondition(AutomationElement.AutomationIdProperty, OmniboxAutomationId)))
        If byId IsNot Nothing Then Return byId

        ' The class test is a suffix comparison, which no PropertyCondition can
        ' express, so this pass enumerates the window's Edit controls instead. One
        ' extra tree walk at most, and only on the browsers the id pass misses.
        Dim edits As AutomationElementCollection = Nothing
        Try
            edits = root.FindAll(TreeScope.Descendants, isEdit)
        Catch ex As Exception
            Return Nothing
        End Try
        If edits Is Nothing Then Return Nothing
        For Each el As AutomationElement In edits
            Try
                Dim cls As String = If(el.Current.ClassName, "")
                If cls.EndsWith(OmniboxClassNameSuffix, StringComparison.OrdinalIgnoreCase) Then Return el
            Catch ex As Exception
                ' This element's provider faulted; the next one may not.
            End Try
        Next
        Return Nothing
    End Function

    '    FindFirst over the window's descendants, Nothing on any provider failure.
    Private Function TryFindFirst(ByVal root As AutomationElement, ByVal cond As Condition) As AutomationElement
        Try
            Return root.FindFirst(TreeScope.Descendants, cond)
        Catch ex As Exception
            Return Nothing
        End Try
    End Function

End Module
