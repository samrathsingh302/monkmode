// Copyright (C) 2026 Samrath Singh
//
// This file is part of MonkMode, a fork of Cold Turkey.
// Source: https://github.com/samrathsingh302/monkmode
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

// MonkMode.Tests - batch 15/12/2026 fix B: the "blocked until HH:MM" page and toast for --sites
// hosts. The notifier's URL watcher now also sends a front tab whose host a --sites block
// sinkholes to a static file:/// page beside mm_notify.exe.
//
// NO GLOBAL HOOK IS TOUCHED HERE. UrlWatch.TickDecide and Form1.WatchStep take the address-bar
// reader and the redirector as parameters, so these tests can run beside UrlWatchSeamTests (which
// owns the process-global hooks) without racing it. No browser, no UIA, no file outside a fresh
// temp folder, no service, no hosts file, no registry.

namespace MonkMode.Tests;

public class SiteRedirectTests
{
    private static readonly System.Globalization.CultureInfo CA = new("en-CA");
    private static readonly DateTime Mark = new(2026, 12, 15, 18, 46, 0);       // the HighWater mark
    // The wall clock, as UTC, shown in the UK zone (18:46 GMT in December) - never the machine's zone.
    private static readonly DateTime NowUtc = new(2026, 12, 15, 18, 46, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo UK = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    private static readonly mm_notify.Simple3Des Enc = new("mm_textbox");
    private static readonly string HW = Mark.ToString(CA);

    private static string S(DateTime dt) => dt.ToString(CA);
    private static string E(DateTime dt) => Enc.EncryptData(dt.ToString(CA));

    private static mm_notify.UrlWatch.SiteSlot Running(DateTime until, params string[] sites)
    {
        var s = new mm_notify.UrlWatch.SiteSlot { UntilText = S(until) };
        s.Sites.AddRange(sites);
        return s;
    }

    private static mm_notify.UrlWatch.SiteSlot Pending(params string[] sites)
    {
        var s = new mm_notify.UrlWatch.SiteSlot { StartAtText = S(Mark.AddHours(5)) };
        s.Sites.AddRange(sites);
        return s;
    }

    // One beat, with a counting reader, so a test can assert the address bar was (not) read.
    private static mm_notify.UrlWatch.WatchHit Decide(string url, IEnumerable<string> patterns,
        IEnumerable<mm_notify.UrlWatch.SiteSlot>? slots, out int reads, long last = 0, long now = 100_000,
        string? highWater = null)
    {
        int n = 0;
        var hit = mm_notify.UrlWatch.TickDecide("brave", patterns, slots, highWater ?? HW, last, now,
            () => { n++; return url; });
        reads = n;
        return hit;
    }

    // ---------------------------------------------------------------
    // The hosts-file expansion rule, exactly
    // ---------------------------------------------------------------

    // Parity: for every site shape, the names this watcher treats as blocked are EXACTLY the names
    // Blocker.BuildHostsEntries writes into the hosts file, in the same order.
    [Theory]
    [InlineData("instagram.com")]
    [InlineData("www.instagram.com")]
    [InlineData("m.instagram.com")]
    [InlineData("web.snapchat.com")]
    [InlineData("bbc.co.uk")]
    [InlineData("  YouTube.COM ")]
    [InlineData("https://reddit.com/r/all")]
    [InlineData("localhost")]
    [InlineData("x.com")]
    [InlineData("")]
    public void HostsNames_AreExactlyTheLinesBlockerBuildHostsEntriesWrites(string site)
    {
        var hostsNames = MonkMode.Blocker.BuildHostsEntries(new[] { site })
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Substring("127.0.0.1 ".Length))
            .ToList();
        Assert.Equal(hostsNames, mm_notify.UrlWatch.HostsNamesForSite(site));
    }

    [Theory]
    [InlineData("instagram.com", true)]
    [InlineData("m.instagram.com", true)]
    [InlineData("web.instagram.com", true)]
    [InlineData("mobile.instagram.com", true)]
    [InlineData("INSTAGRAM.COM", true)]
    // Exact name, never substring or suffix:
    [InlineData("notinstagram.com", false)]
    [InlineData("instagram.com.evil.example", false)]
    [InlineData("evil.instagram.com", false)]      // the hosts file does not carry it either
    [InlineData("instagram.co", false)]
    [InlineData("m.m.instagram.com", false)]
    [InlineData("", false)]
    public void HostCoverage_IsExactNameOverTheExpansion(string host, bool expected)
    {
        Assert.Equal(expected, mm_notify.UrlWatch.HostCoveredBySites(host, new[] { "instagram.com" }));
    }

    // The unfocused omnibox drops "www.", and NormalizeUrlForMatch strips it too, so a site typed
    // as www.x.com must still be recognised from the host "x.com" the watcher sees.
    [Fact]
    public void AWwwTypedSite_CoversTheOmniboxStrippedHost()
    {
        Assert.True(mm_notify.UrlWatch.HostCoveredBySites("instagram.com", new[] { "www.instagram.com" }));
        Assert.False(mm_notify.UrlWatch.HostCoveredBySites("m.instagram.com", new[] { "www.instagram.com" }));
    }

    [Theory]
    [InlineData("https://www.instagram.com/p/abc/", true)]
    [InlineData("instagram.com", true)]
    [InlineData("m.instagram.com/stories", true)]
    [InlineData("notinstagram.com/", false)]
    [InlineData("https://instagram.com.evil.example/", false)]
    [InlineData("why is instagram.com down", false)]     // free text, not a host
    [InlineData("https://google.com/search?q=instagram.com", false)]
    public void TheWatcher_MatchesTheFrontTabHostExactly(string url, bool expected)
    {
        var hit = Decide(url, Array.Empty<string>(), new[] { Running(Mark.AddHours(2), "instagram.com") }, out _);
        Assert.Equal(expected ? mm_notify.UrlWatch.WatchHitKind.Site : mm_notify.UrlWatch.WatchHitKind.None, hit.Kind);
    }

    // ---------------------------------------------------------------
    // Which slots count, and which end is shown
    // ---------------------------------------------------------------

    // The headline bug: a --sites-only block (no --urls patterns) used to stop at TickTarget's
    // pattern gate and never read the address bar.
    [Fact]
    public void ASitesOnlyBlock_NowReachesTheReader_AndYieldsASiteHit()
    {
        var hit = Decide("instagram.com/", Array.Empty<string>(), new[] { Running(Mark.AddHours(2), "instagram.com") }, out int reads);
        Assert.Equal(1, reads);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.Site, hit.Kind);
        Assert.Equal("instagram.com", hit.Host);
        Assert.Equal(TimeSpan.FromHours(2), hit.Remaining);
    }

    [Fact]
    public void NoPatternAndNoLiveSite_NeverReadsTheAddressBar()
    {
        Decide("instagram.com/", Array.Empty<string>(), Array.Empty<mm_notify.UrlWatch.SiteSlot>(), out int none);
        Decide("instagram.com/", Array.Empty<string>(), null, out int nul);
        Decide("instagram.com/", Array.Empty<string>(), new[] { Running(Mark.AddHours(-1), "instagram.com") }, out int expired);
        Assert.Equal(0, none);
        Assert.Equal(0, nul);
        Assert.Equal(0, expired);
    }

    [Fact]
    public void SeveralSlotsCoveringOneHost_ShowTheLatestEnd()
    {
        var slots = new[]
        {
            Running(Mark.AddHours(1), "instagram.com"),
            Running(Mark.AddHours(3), "reddit.com", "instagram.com"),
            Running(Mark.AddHours(2), "instagram.com"),
            Running(Mark.AddHours(9), "reddit.com"),          // does not cover the host
        };
        var cov = mm_notify.UrlWatch.SiteCoverageFor("instagram.com", slots, HW);
        Assert.True(cov.Covered);
        Assert.Equal(TimeSpan.FromHours(3), cov.Remaining);
    }

    [Fact]
    public void APendingSlot_CoversTheHost_ButShowsNoTime()
    {
        var alone = mm_notify.UrlWatch.SiteCoverageFor("instagram.com", new[] { Pending("instagram.com") }, HW);
        Assert.True(alone.Covered);
        Assert.Null(alone.Remaining);

        // Beside a running slot it still shows no time: the pending slot will hold the host past
        // the running slot's end, so printing that end would understate the block.
        var mixed = mm_notify.UrlWatch.SiteCoverageFor("instagram.com",
            new[] { Running(Mark.AddHours(1), "instagram.com"), Pending("instagram.com") }, HW);
        Assert.True(mixed.Covered);
        Assert.Null(mixed.Remaining);
    }

    [Fact]
    public void AnExpiredSlot_NeverMatches()
    {
        var cov = mm_notify.UrlWatch.SiteCoverageFor("instagram.com",
            new[] { Running(Mark.AddSeconds(-1), "instagram.com"), Running(Mark, "instagram.com") }, HW);
        Assert.False(cov.Covered);

        // ...and an expired slot beside a live one does not lend it its end either way.
        var mixed = mm_notify.UrlWatch.SiteCoverageFor("instagram.com",
            new[] { Running(Mark.AddHours(-5), "instagram.com"), Running(Mark.AddMinutes(30), "instagram.com") }, HW);
        Assert.Equal(TimeSpan.FromMinutes(30), mixed.Remaining);
    }

    [Fact]
    public void AnOpenScheduleWindow_CoversItsSpecSites_UntilTheWindowEnds()
    {
        var open = new mm_notify.UrlWatch.SiteSlot { UntilText = S(Mark.AddDays(-30)), WindowUntilText = S(Mark.AddMinutes(45)) };
        open.WindowSites.Add("reddit.com");
        var cov = mm_notify.UrlWatch.SiteCoverageFor("reddit.com", new[] { open }, HW);
        Assert.True(cov.Covered);
        Assert.Equal(TimeSpan.FromMinutes(45), cov.Remaining);

        var closed = new mm_notify.UrlWatch.SiteSlot { WindowUntilText = S(Mark.AddMinutes(-1)) };
        closed.WindowSites.Add("reddit.com");
        Assert.False(mm_notify.UrlWatch.SiteCoverageFor("reddit.com", new[] { closed }, HW).Covered);
        var never = new mm_notify.UrlWatch.SiteSlot();
        never.WindowSites.Add("reddit.com");
        Assert.False(mm_notify.UrlWatch.SiteCoverageFor("reddit.com", new[] { never }, HW).Covered);
    }

    // An unreadable stamp or mark says "blocked" with no time, never a guessed one.
    [Fact]
    public void AnUnmeasurableStamp_CoversWithNoTime()
    {
        var garbled = mm_notify.UrlWatch.SiteCoverageFor("instagram.com",
            new[] { new mm_notify.UrlWatch.SiteSlot { UntilText = "?", Sites = { "instagram.com" } } }, HW);
        Assert.True(garbled.Covered);
        Assert.Null(garbled.Remaining);

        var noMark = mm_notify.UrlWatch.SiteCoverageFor("instagram.com", new[] { Running(Mark.AddHours(1), "instagram.com") }, "");
        Assert.True(noMark.Covered);
        Assert.Null(noMark.Remaining);
    }

    // ---------------------------------------------------------------
    // The line and the target
    // ---------------------------------------------------------------

    [Fact]
    public void TheLine_NamesTheHostTheEndAndWhatIsLeft()
    {
        Assert.Equal("instagram.com is blocked until 21:00 — 2 h 14 m left",
            mm_notify.Notifications.SiteBlockedMessage("instagram.com", new TimeSpan(2, 14, 0), NowUtc, UK));
        Assert.Equal("instagram.com is blocked",
            mm_notify.Notifications.SiteBlockedMessage("instagram.com", null, NowUtc, UK));
        Assert.Equal("instagram.com is blocked",
            mm_notify.Notifications.SiteBlockedMessage("instagram.com", TimeSpan.Zero, NowUtc, UK));
        // An end on another day carries the day and date.
        Assert.Equal("reddit.com is blocked until Thu 17/12 09:00 — 1 d 14 h 14 m left",
            mm_notify.Notifications.SiteBlockedMessage("reddit.com", new TimeSpan(1, 14, 14, 0), NowUtc, UK));
        Assert.Equal("reddit.com is blocked until 18:46 — <1 m left",
            mm_notify.Notifications.SiteBlockedMessage("reddit.com", TimeSpan.FromSeconds(30), NowUtc, UK));
        // A span past the calendar cannot throw; it drops the time.
        Assert.Equal("reddit.com is blocked",
            mm_notify.Notifications.SiteBlockedMessage("reddit.com", TimeSpan.MaxValue, NowUtc, UK));
    }

    // The end is now + remaining added in UTC, then shown in the zone. Adding in local time was an
    // hour wrong on a clock-change night.
    [Fact]
    public void TheShownEnd_IsHonestAcrossAClockChange()
    {
        // Spring forward, 28/03/2027: 00:30 GMT with 2 h left ends 02:30 UTC = 03:30 BST (not 02:30).
        var spring = new DateTime(2027, 3, 28, 0, 30, 0, DateTimeKind.Utc);
        Assert.Equal("03:30", mm_notify.Notifications.SiteUntilText(TimeSpan.FromHours(2), spring, UK));
        Assert.Equal("instagram.com is blocked until 03:30 — 2 h left",
            mm_notify.Notifications.SiteBlockedMessage("instagram.com", TimeSpan.FromHours(2), spring, UK));

        // Autumn back, 25/10/2026: 00:30 BST (23:30 UTC the day before) with 2 h left ends
        // 01:30 UTC = 01:30 GMT (not 02:30).
        var autumn = new DateTime(2026, 10, 24, 23, 30, 0, DateTimeKind.Utc);
        Assert.Equal("01:30", mm_notify.Notifications.SiteUntilText(TimeSpan.FromHours(2), autumn, UK));

        // "Today" is the zone's date, not UTC's: 23:30 UTC on 24/10 is already 25/10 in the UK.
        Assert.Equal("Mon 26/10 00:30",
            mm_notify.Notifications.SiteUntilText(TimeSpan.FromHours(25), autumn, UK));

        Assert.Equal("", mm_notify.Notifications.SiteUntilText(TimeSpan.FromHours(2), spring, null));
    }

    [Fact]
    public void TheTarget_IsAPercentEncodedFileUrl_WithTheFragment()
    {
        Assert.Equal(
            "file:///C:/Program%20Files/MonkMode/blocked.html#h=instagram.com&u=21%3A00&r=2%20h%2014%20m",
            mm_notify.UrlWatch.BlockPageTarget(@"C:\Program Files\MonkMode", "instagram.com", "21:00", "2 h 14 m"));
        Assert.Equal(
            "file:///C:/Program%20Files/MonkMode/blocked.html#h=x.com&u=&r=",
            mm_notify.UrlWatch.BlockPageTarget(@"c:\Program Files\MonkMode\", "x.com", "", null));
        // The path half agrees with the framework's own encoder.
        Assert.StartsWith(new Uri(@"C:\Program Files\MonkMode\blocked.html").AbsoluteUri + "#",
            mm_notify.UrlWatch.BlockPageTarget(@"C:\Program Files\MonkMode", "x.com", "", ""));
    }

    [Fact]
    public void TheTarget_EncodesEveryHostileFragmentCharacter()
    {
        var t = mm_notify.UrlWatch.BlockPageTarget(@"C:\MM", "a&r=b#c<script>\"'", "x&h=evil", "1 h");
        var fragment = t.Substring(t.IndexOf('#') + 1);
        Assert.Equal(new[] { "h", "u", "r" }, fragment.Split('&').Select(p => p.Split('=')[0]));
        foreach (var c in new[] { "<", ">", "\"", "'", "#", " " }) Assert.DoesNotContain(c, fragment);
        Assert.Equal("a&r=b#c<script>\"'", Uri.UnescapeDataString(fragment.Split('&')[0].Substring(2)));
    }

    [Theory]
    [InlineData(@"\\server\share\MonkMode")]
    [InlineData(@"MonkMode")]
    [InlineData(@"C:")]
    [InlineData(@"C:\a\..\b")]
    [InlineData("")]
    [InlineData(null)]
    public void TheTarget_RefusesAnythingButAPlainDrivePath(string? folder)
    {
        Assert.Equal("", mm_notify.UrlWatch.BlockPageTarget(folder, "x.com", "21:00", "1 h"));
    }

    // ---------------------------------------------------------------
    // No loop, and the stats path
    // ---------------------------------------------------------------

    // Once the tab is on the page, the omnibox shows the page's own address. It must never be a hit
    // for either half, or the watcher would redirect the page to itself every 5 s.
    [Theory]
    [InlineData("file:///C:/Program%20Files/MonkMode/blocked.html#h=instagram.com&u=21%3A00&r=2%20h%2014%20m")]
    [InlineData("C:/Program Files/MonkMode/blocked.html#h=instagram.com&u=21%3A00&r=2%20h%2014%20m")]
    [InlineData(@"C:\Program Files\MonkMode\blocked.html#h=instagram.com")]
    public void ThePageTarget_NeverReMatches(string omnibox)
    {
        var patterns = new[] { "youtube.com/shorts", "instagram.com/reels", "facebook.com/reel", "youtube.com/", "instagram.com" };
        var slots = new[] { Running(Mark.AddHours(2), "instagram.com", "monkmode", "c", "program files") };
        var hit = Decide(omnibox, patterns, slots, out int reads);
        Assert.Equal(1, reads);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.None, hit.Kind);
    }

    [Fact]
    public void AFileTarget_InTheStatsPath_DoesNotThrow_AndCreditsNoSlot()
    {
        const string target = "file:///C:/Program%20Files/MonkMode/blocked.html#h=instagram.com&u=&r=";
        var ini = new mm_notify.IniFile();
        ini.SetKeyValue("Slot1", "Id", "1");
        ini.SetKeyValue("Slot1", "UrlPatterns", "instagram.com/reels");
        ini.SetKeyValue("Slot1", "Sites", "instagram.com;");
        Assert.Equal("", mm_notify.Form1.SlotIdOwningTarget(ini, target));
        Assert.False(mm_notify.UrlWatch.PatternsOwnTarget(target, new[] { "instagram.com/reels" }));
    }

    // ---------------------------------------------------------------
    // --urls keeps priority; failures stay inside
    // ---------------------------------------------------------------

    [Fact]
    public void AUrlsMatch_KeepsPriority_AndItsExactTarget()
    {
        var slots = new[] { Running(Mark.AddHours(2), "instagram.com", "youtube.com") };
        var reels = Decide("https://www.instagram.com/reels/abc/", new[] { "instagram.com/reels" }, slots, out int r1);
        Assert.Equal(1, r1);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.Url, reels.Kind);
        Assert.Equal("https://instagram.com/", reels.Target);
        var shorts = Decide("youtube.com/shorts/x", new[] { "youtube.com/shorts" }, slots, out _);
        Assert.Equal(mm_notify.UrlWatch.YouTubeRedirect, shorts.Target);
        // A URL no pattern takes falls through to the sites.
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.Site,
            Decide("instagram.com/explore", new[] { "instagram.com/reels" }, slots, out _).Kind);
    }

    [Fact]
    public void TheCooldown_GatesASiteHitBeforeAnyRead()
    {
        var slots = new[] { Running(Mark.AddHours(2), "instagram.com") };
        var hit = Decide("instagram.com", Array.Empty<string>(), slots, out int reads, last: 100_000, now: 104_999);
        Assert.Equal(0, reads);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.None, hit.Kind);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.Site,
            Decide("instagram.com", Array.Empty<string>(), slots, out _, last: 100_000, now: 105_000).Kind);
    }

    private sealed class ThrowingSlots : IEnumerable<mm_notify.UrlWatch.SiteSlot>
    {
        public IEnumerator<mm_notify.UrlWatch.SiteSlot> GetEnumerator() => throw new InvalidOperationException("boom");
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public void AThrowAnywhere_NeverLeavesTheDecision()
    {
        var slots = new[] { Running(Mark.AddHours(2), "instagram.com") };
        var hit = mm_notify.UrlWatch.TickDecide("brave", Array.Empty<string>(), slots, HW, 0, 100_000,
            () => throw new InvalidOperationException("uia died"));
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.None, hit.Kind);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.None,
            Decide("instagram.com", Array.Empty<string>(), new ThrowingSlots(), out _).Kind);
        Assert.False(mm_notify.UrlWatch.SiteCoverageFor("instagram.com", new ThrowingSlots(), HW).Covered);
        Assert.Equal(mm_notify.UrlWatch.WatchHitKind.None,
            mm_notify.UrlWatch.TickDecide("brave", Array.Empty<string>(), slots, HW, 0, 100_000, null).Kind);
    }

    // ---------------------------------------------------------------
    // The toast latch
    // ---------------------------------------------------------------

    [Fact]
    public void TheHostLatch_HoldsEachHostForFiveMinutes()
    {
        Assert.Equal(300_000L, mm_notify.UrlWatch.SiteToastLatchMs);
        var latch = new mm_notify.UrlWatch.HostLatch(mm_notify.UrlWatch.SiteToastLatchMs);
        Assert.True(latch.TryTake("instagram.com", 1_000));
        Assert.False(latch.TryTake("instagram.com", 6_000));
        Assert.False(latch.TryTake("INSTAGRAM.COM", 300_999));
        Assert.True(latch.TryTake("reddit.com", 6_000));             // per host
        Assert.True(latch.TryTake("instagram.com", 301_000));
        Assert.False(latch.TryTake("instagram.com", 301_001));
        Assert.False(latch.TryTake("", 999_999));
    }

    // ---------------------------------------------------------------
    // Form1: the real step over a real config
    // ---------------------------------------------------------------

    private static string NewPageFolder(bool withPage = true)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mm-siteredirect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (withPage) File.WriteAllText(Path.Combine(dir, "blocked.html"), "<!DOCTYPE html>");
        return dir;
    }

    private static mm_notify.IniFile SitesConfig(string sites, DateTime until, string urlPatterns = "")
    {
        var ini = new mm_notify.IniFile();
        ini.SetKeyValue("Time", "HighWater", E(Mark));
        ini.SetKeyValue("Slot1", "Id", "1");
        ini.SetKeyValue("Slot1", "Until", E(until));
        ini.SetKeyValue("Slot1", "Sites", sites);
        ini.SetKeyValue("Slot1", "UrlPatterns", urlPatterns);
        return ini;
    }

    [Fact]
    public void WatchStep_ASitesBlock_RedirectsToThePage_AndToastsTheSameLine()
    {
        var dir = NewPageFolder();
        try
        {
            var form = new mm_notify.Form1();
            var sent = new List<string>();
            var o = form.WatchStep(SitesConfig("instagram.com;reddit.com;", Mark.Add(new TimeSpan(2, 14, 0))),
                "brave", 100_000, NowUtc, UK, dir, () => "https://www.instagram.com/", t => { sent.Add(t); return true; });

            var expected = new Uri(Path.Combine(dir, "blocked.html")).AbsoluteUri + "#h=instagram.com&u=21%3A00&r=2%20h%2014%20m";
            Assert.Equal(new[] { expected }, sent);
            Assert.True(o.Performed);
            Assert.Equal(expected, o.Target);
            Assert.Equal("instagram.com is blocked until 21:00 — 2 h 14 m left", o.Toast);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WatchStep_ToastsOncePerHostPerFiveMinutes_ButRedirectsEveryCooldown()
    {
        var dir = NewPageFolder();
        try
        {
            var form = new mm_notify.Form1();
            var ini = SitesConfig("instagram.com;", Mark.AddHours(2));
            int redirects = 0;
            mm_notify.Form1.WatchOutcome Step(long tick) =>
                form.WatchStep(ini, "chrome", tick, NowUtc, UK, dir, () => "instagram.com", _ => { redirects++; return true; });

            Assert.NotEqual("", Step(100_000).Toast);
            Assert.False(Step(102_000).Performed);                     // inside the 5 s cooldown
            var again = Step(105_000);
            Assert.True(again.Performed);
            Assert.Equal("", again.Toast);                             // latched
            Assert.Equal("", Step(399_999).Toast);
            Assert.NotEqual("", Step(405_000).Toast);                  // 5 min after the first
            Assert.Equal(4, redirects);
        }
        finally { Directory.Delete(dir, true); }
    }

    // --urls and --sites share ONE cooldown, and a --urls redirect never toasts.
    [Fact]
    public void WatchStep_UrlsAndSitesShareTheCooldown_AndAUrlsRedirectDoesNotToast()
    {
        var dir = NewPageFolder();
        try
        {
            var form = new mm_notify.Form1();
            var ini = SitesConfig("instagram.com;", Mark.AddHours(2), "instagram.com/reels");
            var sent = new List<string>();
            var url = "instagram.com/reels/1";
            mm_notify.Form1.WatchOutcome Step(long tick) =>
                form.WatchStep(ini, "msedge", tick, NowUtc, UK, dir, () => url, t => { sent.Add(t); return true; });

            var first = Step(100_000);
            Assert.Equal("https://instagram.com/", first.Target);
            Assert.Equal("", first.Toast);
            url = "instagram.com/";
            Assert.False(Step(103_000).Performed);
            Assert.StartsWith("file:///", Step(105_000).Target);
            Assert.Equal(2, sent.Count);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WatchStep_AFailedRedirect_IsNotPerformed_AndShowsNoToast()
    {
        var dir = NewPageFolder();
        try
        {
            var form = new mm_notify.Form1();
            var ini = SitesConfig("instagram.com;", Mark.AddHours(2));
            var refused = form.WatchStep(ini, "brave", 100_000, NowUtc, UK, dir, () => "instagram.com", _ => false);
            Assert.False(refused.Performed);
            Assert.Equal("", refused.Toast);
            var threw = form.WatchStep(ini, "brave", 200_000, NowUtc, UK, dir, () => "instagram.com",
                _ => throw new InvalidOperationException("uia died"));
            Assert.False(threw.Performed);
            Assert.Equal("", threw.Toast);
            // Neither took the toast latch: the next real redirect still toasts.
            Assert.NotEqual("", form.WatchStep(ini, "brave", 300_000, NowUtc, UK, dir, () => "instagram.com", _ => true).Toast);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WatchStep_NoPageOnDisk_NoRedirect_AndNoCooldownStamp()
    {
        var dir = NewPageFolder(withPage: false);
        try
        {
            var form = new mm_notify.Form1();
            var ini = SitesConfig("instagram.com;", Mark.AddHours(2), "reddit.com/r/all");
            int calls = 0;
            Assert.False(form.WatchStep(ini, "brave", 100_000, NowUtc, UK, dir, () => "instagram.com", _ => { calls++; return true; }).Performed);
            Assert.Equal(0, calls);
            // Not stamped: a --urls hit one beat later is not held back by the cooldown.
            Assert.True(form.WatchStep(ini, "brave", 102_000, NowUtc, UK, dir, () => "reddit.com/r/all", _ => { calls++; return true; }).Performed);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void WatchStep_NeverThrows_OnANullConfigOrFolder()
    {
        var form = new mm_notify.Form1();
        Assert.False(form.WatchStep(null, "brave", 100_000, NowUtc, UK, @"C:\x", () => "instagram.com", _ => true).Performed);
        Assert.False(form.WatchStep(SitesConfig("instagram.com;", Mark.AddHours(1)), "brave", 100_000, NowUtc, UK, null,
            () => "instagram.com", _ => true).Performed);
    }

    [Fact]
    public void RawSiteSlots_ReadsTheConfigTheCliAndServiceWrite()
    {
        var ini = new mm_notify.IniFile();
        ini.SetKeyValue("Time", "HighWater", E(Mark));
        ini.SetKeyValue("Slots", "SlotCount", "1");                               // forged low
        ini.SetKeyValue("Slot1", "Until", E(Mark.AddHours(1)));
        ini.SetKeyValue("Slot1", "Sites", "instagram.com;");
        ini.SetKeyValue("Slot2", "StartAt", E(Mark.AddDays(1)));                  // pending
        ini.SetKeyValue("Slot2", "Sites", "tiktok.com;");
        ini.SetKeyValue("Slot3", "ScheduleSpec", "v2;12345:0900-1700;sites=reddit.com|x.com");
        ini.SetKeyValue("Slot3", "ScheduleActiveUntil", E(Mark.AddMinutes(20)));
        ini.SetKeyValue("Slot4", "Until", E(Mark.AddHours(1)));                   // apps only
        ini.SetKeyValue("Slot4", "Apps", "steam.exe;");
        ini.SetKeyValue("Slot5", "Until", "!!!not base64!!!");                     // undecryptable
        ini.SetKeyValue("Slot5", "Sites", "youtube.com;");

        var form = new mm_notify.Form1();
        var slots = form.RawSiteSlots(ini);
        Assert.Equal(4, slots.Count);
        string hw = Mark.ToString(CA);
        Assert.Equal(TimeSpan.FromHours(1), mm_notify.UrlWatch.SiteCoverageFor("instagram.com", slots, hw).Remaining);
        var pending = mm_notify.UrlWatch.SiteCoverageFor("tiktok.com", slots, hw);
        Assert.True(pending.Covered);
        Assert.Null(pending.Remaining);
        Assert.Equal(TimeSpan.FromMinutes(20), mm_notify.UrlWatch.SiteCoverageFor("x.com", slots, hw).Remaining);
        var garbled = mm_notify.UrlWatch.SiteCoverageFor("youtube.com", slots, hw);
        Assert.True(garbled.Covered);
        Assert.Null(garbled.Remaining);
        Assert.False(mm_notify.UrlWatch.SiteCoverageFor("steam.com", slots, hw).Covered);
        Assert.Empty(form.RawSiteSlots(null));
    }

    // ---------------------------------------------------------------
    // The page itself, and the schema
    // ---------------------------------------------------------------

    private static string SourcePage()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "MM_notify", "MM_notify", "blocked.html");
            if (File.Exists(p)) return File.ReadAllText(p);
        }
        throw new FileNotFoundException("MM_notify\\MM_notify\\blocked.html not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void ThePage_RendersTheFragmentAsTextOnly_AndLoadsNothingExternal()
    {
        var html = SourcePage();
        Assert.Contains("textContent", html);
        Assert.Contains("decodeURIComponent", html);
        Assert.Contains("This site is blocked by MonkMode", html);
        Assert.Contains("prefers-color-scheme: dark", html);
        Assert.Contains("default-src 'none'", html);
        foreach (var sink in new[] { "innerHTML", "outerHTML", "insertAdjacentHTML", "document.write", "eval(",
                                     "setAttribute", "href=", "src=", "http://", "https://", "@import", "url(" })
            Assert.DoesNotContain(sink, html);
    }

    [Fact]
    public void ThePage_IsCopiedBesideTheNotifier()
    {
        var notifierDir = Path.GetDirectoryName(typeof(mm_notify.Form1).Assembly.Location)!;
        Assert.True(File.Exists(Path.Combine(notifierDir, mm_notify.UrlWatch.BlockPageFileName)));
    }

    [Fact]
    public void NoMacdSchemaChange_TheVersionStaysV12()
    {
        Assert.Equal("v12", mm_notify.ConfigIntegrity.CurrentSchemaVersion);
    }
}
