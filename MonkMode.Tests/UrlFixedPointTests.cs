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

// MonkMode.Tests - WhatsApp block E (25/12/2026): a --urls hit whose redirect target is itself a
// hit (a fixed point: "web.whatsapp.com" -> https://web.whatsapp.com/) only reloaded the blocked
// page once per cooldown. The watcher now sends that browser to the static block page instead.
//
// Every test drives the real Form1.WatchStep with an injected reader and redirector: no browser,
// no UIA, no process-global hook, no file outside a fresh temp folder, no service, no hosts file.

namespace MonkMode.Tests;

public class UrlFixedPointTests : IDisposable
{
    private static readonly System.Globalization.CultureInfo CA = new("en-CA");
    private static readonly DateTime Mark = new(2026, 12, 25, 18, 46, 0);       // the HighWater mark
    private static readonly DateTime NowUtc = new(2026, 12, 25, 18, 46, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo UK = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    private static readonly mm_notify.Simple3Des Enc = new("mm_textbox");
    private static readonly DateTime End = Mark.Add(new TimeSpan(2, 14, 0));    // 21:00

    // A folder with a space, so the page's address really is percent-encoded.
    private readonly string dir = Path.Combine(Path.GetTempPath(), "mm fixedpoint-" + Guid.NewGuid().ToString("N"));
    private readonly mm_notify.Form1 form = new();
    private readonly List<string> sent = new();
    private long tick = 100_000;

    public UrlFixedPointTests()
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "blocked.html"), "<!DOCTYPE html>");
    }

    public void Dispose() => Directory.Delete(dir, true);

    private static string E(DateTime dt) => Enc.EncryptData(dt.ToString(CA));

    private static mm_notify.IniFile Config(string urlPatterns, DateTime? until = null, string sites = "")
    {
        var ini = new mm_notify.IniFile();
        ini.SetKeyValue("Time", "HighWater", E(Mark));
        Slot(ini, 1, urlPatterns, until ?? End);
        ini.SetKeyValue("Slot1", "Sites", sites);
        return ini;
    }

    private static void Slot(mm_notify.IniFile ini, int pos, string urlPatterns, DateTime until)
    {
        ini.SetKeyValue("Slot" + pos, "Id", pos.ToString());
        ini.SetKeyValue("Slot" + pos, "Until", E(until));
        ini.SetKeyValue("Slot" + pos, "UrlPatterns", urlPatterns);
    }

    // One beat, always past the cooldown.
    private mm_notify.Form1.WatchOutcome Beat(mm_notify.IniFile ini, string omnibox, string? folder = null, string proc = "chrome")
        => form.WatchStep(ini, proc, tick += 10_000, NowUtc, UK, folder ?? dir, () => omnibox, t => { sent.Add(t); return true; });

    private string Page(string host, string until = "21%3A00", string left = "2%20h%2014%20m")
        => new Uri(Path.Combine(dir, "blocked.html")).AbsoluteUri + "#h=" + host + "&u=" + until + "&r=" + left;

    // ---------------------------------------------------------------
    // The bug, and the fix
    // ---------------------------------------------------------------

    [Theory]
    [InlineData("https://web.whatsapp.com/")]
    [InlineData("web.whatsapp.com")]                       // the unfocused omnibox
    [InlineData("https://web.whatsapp.com/send?phone=1")]
    [InlineData("HTTPS://WEB.WHATSAPP.COM:443/")]
    [InlineData("web.whatsapp.com./")]
    public void WhatsAppWeb_IsMovedOff_ToTheBlockPage(string omnibox)
    {
        var o = Beat(Config("web.whatsapp.com"), omnibox);
        Assert.Equal(new[] { Page("web.whatsapp.com") }, sent);
        Assert.True(o.Performed);
        Assert.Equal(sent[0], o.Target);
        Assert.Equal("", o.Toast);                         // a --urls redirect never toasts
    }

    // Decided by the live patterns, not by a WhatsApp special case.
    [Theory]
    [InlineData("youtube.com", "https://www.youtube.com/watch?v=x", "youtube.com")]
    [InlineData("instagram.com/|instagram.com/reels", "instagram.com/reels/xyz", "instagram.com")]
    [InlineData("instagram.com/", "https://www.instagram.com/", "instagram.com")]
    [InlineData("example.org", "sub.example.org/a/b", "sub.example.org")]
    public void AnyFixedPoint_GetsThePage(string patterns, string omnibox, string host)
    {
        Beat(Config(patterns), omnibox);
        Assert.Equal(new[] { Page(host) }, sent);
    }

    // The target must be a hit under the UNION of every slot's patterns, not just its own slot's.
    [Fact]
    public void AFixedPointMadeByAnotherSlot_GetsThePage()
    {
        var ini = Config("instagram.com/reels");
        Slot(ini, 2, "instagram.com/", Mark.AddHours(1));
        Beat(ini, "instagram.com/reels/1");
        Assert.Equal(new[] { Page("instagram.com", "19%3A46", "1%20h") }, sent);   // the home page's own end
    }

    // ---------------------------------------------------------------
    // No loop: the page's own address is never a hit
    // ---------------------------------------------------------------

    [Theory]
    [InlineData("web.whatsapp.com", "https://web.whatsapp.com/")]
    [InlineData("web.whatsapp.com|whatsapp.com", "https://web.whatsapp.com/")]
    // Patterns that name parts of the page's own path, one of them the drive letter.
    [InlineData("web.whatsapp.com|blocked.html|c|d|DIR", "https://web.whatsapp.com/")]
    public void AfterTheRedirect_TheNextBeatDoesNothing(string patterns, string omnibox)
    {
        var ini = Config(patterns.Replace("DIR", Path.GetFileName(dir)));
        Beat(ini, omnibox);
        var target = Assert.Single(sent);
        Assert.StartsWith("file:///", target);
        var bare = target.Substring("file:///".Length);
        foreach (var shown in new[]
        {
            target, Uri.UnescapeDataString(target), bare, Uri.UnescapeDataString(bare),
            Uri.UnescapeDataString(bare).Replace('/', '\\'), bare.ToLowerInvariant(),
            bare.Substring(0, bare.IndexOf('#')), " " + bare + " ",
        })
        {
            Assert.False(Beat(ini, shown).Performed, "acted on its own page, shown as: " + shown);
            Assert.Single(sent);
        }
        // The watcher is not stuck: going back to the site is a hit again.
        Assert.True(Beat(ini, omnibox).Performed);
    }

    [Fact]
    public void AFolderNameHoldingAPercentEscape_StillDoesNotLoop()
    {
        var folder = Path.Combine(dir, "MM%20Test");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "blocked.html"), "<!DOCTYPE html>");
        var ini = Config("web.whatsapp.com|" + folder[0]);     // the drive letter: a hit on the page's own path
        Beat(ini, "https://web.whatsapp.com/", folder);
        var bare = Assert.Single(sent).Substring("file:///".Length);
        foreach (var shown in new[] { bare, Uri.UnescapeDataString(bare), Uri.UnescapeDataString(bare).Replace('/', '\\') })
            Assert.False(Beat(ini, shown, folder).Performed, "acted on its own page, shown as: " + shown);
        Assert.Single(sent);
    }

    [Fact]
    public void AHashInTheInstalledFolder_DoesNotLoop()
    {
        var folder = Path.Combine(dir, "MM#Test");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "blocked.html"), "<!DOCTYPE html>");
        var ini = Config("web.whatsapp.com|" + folder[0]);
        Beat(ini, "https://web.whatsapp.com/", folder);
        var target = Assert.Single(sent);
        Assert.Contains("/MM%23Test/blocked.html#h=web.whatsapp.com", target);
        var bare = target.Substring("file:///".Length);
        var decoded = Uri.UnescapeDataString(bare);
        foreach (var shown in new[] { bare, decoded, decoded.Replace('/', '\\') })
        {
            Assert.False(Beat(ini, shown, folder).Performed, shown);
            // Backslashes can already stop URL matching before WatchStep reaches the guard.
            Assert.True(mm_notify.UrlWatch.IsBlockPageAddress(shown, folder), shown);
        }
        Assert.Single(sent);
    }

    // ---------------------------------------------------------------
    // Everything that keeps today's answer
    // ---------------------------------------------------------------

    [Theory]
    [InlineData("instagram.com/reels", "https://www.instagram.com/reels/abc", "https://instagram.com/")]
    [InlineData("youtube.com/|youtube.com/shorts", "youtube.com/", "https://www.youtube.com/feed/subscriptions")]
    [InlineData("youtube.com/shorts", "m.youtube.com/shorts/x", "https://www.youtube.com/feed/subscriptions")]
    // The pattern is only in the path; the host's own home page is not a hit.
    [InlineData("web.whatsapp.com", "example.com/web.whatsapp.com/x", "https://example.com/")]
    // A local file never gets the page; the odd target it has always had is left as it was.
    [InlineData("web.whatsapp.com|c", "C:/saved/web.whatsapp.com/a.html", "https://c/")]
    // Only the installed page is let off, never another file of the same name.
    [InlineData("c", "C:/elsewhere/blocked.html", "https://c/")]
    public void ATargetThatIsNotAHit_AndALocalFile_KeepTheirExactTarget(string patterns, string omnibox, string expected)
    {
        Assert.Equal(expected, Beat(Config(patterns), omnibox).Target);
        Assert.Equal(new[] { expected }, sent);
    }

    [Theory]
    [InlineData("monkmode", "C:/Program Files%2FMonkMode/blocked.html", "https://c/")]
    [InlineData("c", "C:/Program Files/MonkMode/blocked.html/child", "https://c/")]
    [InlineData("c", "C:/Program Files/MonkMode/blocked.html.bak", "https://c/")]
    [InlineData("d", "D:/Program Files/MonkMode/blocked.html", "https://d/")]
    [InlineData("c", "C:/Program Files/MonkMode", "https://c/")]
    public void OtherLocalPaths_KeepTheirExactTarget(string pattern, string shown, string expected)
    {
        var outcome = Beat(Config(pattern), shown, @"C:\Program Files\MonkMode");
        Assert.Equal(expected, outcome.Target);
        Assert.Equal(new[] { expected }, sent);
    }

    [Theory]
    [InlineData("why is web.whatsapp.com")]                // free text in the address bar
    [InlineData("why is web.whatsapp.com down")]
    [InlineData("https://www.google.com/search?q=web.whatsapp.com")]
    [InlineData("https://example.com/#web.whatsapp.com/")]
    [InlineData("https://faq.whatsapp.com/")]
    [InlineData("web.whatsapp.community/")]
    [InlineData("file:///C:/saved/web.whatsapp.com/a.html")]
    [InlineData(@"C:\saved\web.whatsapp.com\a.html")]
    [InlineData("chrome://settings")]
    [InlineData("")]
    public void AnAddressThatIsNotTheSite_IsLeftAlone(string omnibox)
    {
        Assert.False(Beat(Config("web.whatsapp.com"), omnibox).Performed);
        Assert.Empty(sent);
    }

    [Fact]
    public void TheBrowserGate_AndTheCooldown_StillHold()
    {
        var ini = Config("web.whatsapp.com");
        Assert.False(Beat(ini, "web.whatsapp.com", proc: "notepad").Performed);
        Assert.True(Beat(ini, "web.whatsapp.com").Performed);
        var soon = form.WatchStep(ini, "chrome", tick + 4_999, NowUtc, UK, dir, () => "web.whatsapp.com", t => { sent.Add(t); return true; });
        Assert.False(soon.Performed);
        Assert.Single(sent);
    }

    // No page to show is never "no action": today's target stays.
    [Fact]
    public void NoPageOnDisk_OrNoUsableFolder_KeepsTodaysTarget()
    {
        var ini = Config("web.whatsapp.com");
        File.Delete(Path.Combine(dir, "blocked.html"));
        Assert.Equal("https://web.whatsapp.com/", Beat(ini, "web.whatsapp.com").Target);
        Assert.Equal("https://web.whatsapp.com/", Beat(ini, "web.whatsapp.com", "MonkMode").Target);
        Assert.Equal("https://web.whatsapp.com/", form.WatchStep(ini, "chrome", tick + 10_000, NowUtc, UK, null,
            () => "web.whatsapp.com", _ => true).Target);
    }

    [Fact]
    public void ASitesHit_IsUnchanged_BesideAUrlsBlock()
    {
        var ini = Config("web.whatsapp.com", sites: "instagram.com;");
        var o = Beat(ini, "https://www.instagram.com/");
        Assert.Equal(Page("instagram.com"), o.Target);
        Assert.Equal("instagram.com is blocked until 21:00 — 2 h 14 m left", o.Toast);
    }

    // ---------------------------------------------------------------
    // The stats, and the end shown (the real one, or none)
    // ---------------------------------------------------------------

    // The stats still name the slot that owns the pattern; the page's file path never gets there.
    [Fact]
    public void TheStatsCredit_StaysWithTheSlot_NeverTheFilePath()
    {
        var ini = Config("web.whatsapp.com");
        var o = Beat(ini, "https://web.whatsapp.com/");
        Assert.StartsWith("file:///", o.Target);
        Assert.Equal("https://web.whatsapp.com/", o.CreditTarget);
        Assert.Equal("1", mm_notify.Form1.SlotIdOwningTarget(ini, o.CreditTarget));
        // A --sites hit credits exactly as before (its page target, which names no slot).
        var site = Beat(Config("", sites: "instagram.com;"), "instagram.com");
        Assert.Equal(site.Target, site.CreditTarget);
    }

    [Fact]
    public void TheEndShown_IsTheLatestSlotCoveringTheHost()
    {
        var ini = Config("web.whatsapp.com");
        Slot(ini, 2, "whatsapp.com", Mark.AddHours(3));
        Slot(ini, 3, "reddit.com", Mark.AddHours(4));       // another host's block says nothing here
        Beat(ini, "web.whatsapp.com");
        Assert.Equal(new[] { Page("web.whatsapp.com", "21%3A46", "3%20h") }, sent);
    }

    [Fact]
    public void AnEndThatCannotBeRead_ShowsNoTime_AndStillMovesOff()
    {
        var garbled = Config("web.whatsapp.com");
        garbled.SetKeyValue("Slot1", "Until", "!!!not base64!!!");
        var pending = Config("web.whatsapp.com");
        pending.SetKeyValue("Slot1", "Until", "");
        pending.SetKeyValue("Slot1", "StartAt", E(Mark.AddHours(1)));
        Slot(pending, 2, "web.whatsapp.com", End);          // a running slot's end would be too early
        var noMark = Config("web.whatsapp.com");
        noMark.SetKeyValue("Time", "HighWater", "");
        var elapsed = Config("web.whatsapp.com", Mark.AddMinutes(-1));   // over, not yet retired: still acted on today
        foreach (var ini in new[] { garbled, pending, noMark, elapsed }) Beat(ini, "web.whatsapp.com");
        Assert.Equal(Enumerable.Repeat(Page("web.whatsapp.com", "", ""), 4), sent);
    }
}
