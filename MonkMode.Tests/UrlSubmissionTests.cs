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

// All input, time and delivery are local to a test. No form, UIA, user32 or global hooks.
using System.Globalization;
using Form = mm_notify.Form1;
using Ini = mm_notify.IniFile;
using Watch = mm_notify.UrlWatch;

namespace MonkMode.Tests;

public class UrlSubmissionTests
{
    private const long Start = 100_000;
    private const string Host = "web.whatsapp.com";
    private const string Home = "https://web.whatsapp.com/";
    private static readonly DateTime Now = new(2026, 12, 26, 18, 0, 0, DateTimeKind.Utc);
    private static readonly string Folder = AppContext.BaseDirectory;
    private static readonly string Page = new Uri(Path.Combine(Folder, "blocked.html")).AbsoluteUri
        + "#h=" + Host + "&u=19%3A00&r=1%20h";

    private static string Stamp(int minutes) => Now.AddMinutes(minutes).ToString(CultureInfo.GetCultureInfo("en-CA"));

    private static Ini Block(string patterns = Host, string sites = "")
    {
        var ini = new Ini();
        ini.SetKeyValue("Time", "HighWater", Stamp(0));
        ini.SetKeyValue("Slot1", "Id", "42");
        ini.SetKeyValue("Slot1", "UrlPatterns", patterns);
        ini.SetKeyValue("Slot1", "Sites", sites);
        ini.SetKeyValue("Slot1", "Until", Stamp(60));
        return ini;
    }

    // One new bar per read. The window, its contents and its focus can outlive the pass.
    private sealed class Browser
    {
        public nint Window = 0x1234, Front = 0x1234;
        public string Process = "brave", Text = Home;
        public bool Focused, CanFocus = true;
        public int? LoseFocusAfter = 0;
        public int Opens, FocusCalls, Waited, Probes;
        public uint RefuseMessage;
        public Action<string>? At;
        public readonly List<string> Writes = new();
        public readonly List<(nint Window, uint Message, ulong Key, ulong Data)> Posts = new();

        public Watch.AddressBar Open()
        {
            Opens++;
            At?.Invoke("open");
            int? posted = null;
            return new Watch.AddressBar(Window)
            {
                Foreground = () => { At?.Invoke("foreground"); return Front; },
                ProcessName = _ => { At?.Invoke("process"); return Process; },
                ReadValue = () => { At?.Invoke("read"); return Text; },
                TakeFocus = () => { FocusCalls++; At?.Invoke("focus"); Focused = CanFocus; },
                SetValue = value =>
                {
                    At?.Invoke("write");
                    Writes.Add(value);
                    Text = value;
                    At?.Invoke("typed");
                },
                HasFocus = () =>
                {
                    if (posted is int start)
                    {
                        Probes++;
                        At?.Invoke("probe");
                        if (LoseFocusAfter is int ms && Waited - start >= ms) Focused = false;
                    }
                    else At?.Invoke("focused");
                    return Focused;
                },
                Post = (h, message, key, data) =>
                {
                    Posts.Add((h, message, key.ToUInt64(), data.ToUInt64()));
                    At?.Invoke(message == 0x100 ? "down" : "up");
                    if (message == RefuseMessage) return false;
                    if (message == 0x101) posted = Waited;
                    return true;
                },
                Tick = () => Waited,
                Pause = ms => { At?.Invoke("wait"); Waited += ms; }
            };
        }
    }

    // Stamps are already plaintext. Run the real latch, step and delivery gate.
    private Form.UrlWatcher watcher = new(s => s);
    private readonly Browser browser = new();
    private readonly List<string> credits = new(), toasts = new();

    private Form.WatchOutcome Beat(Ini? ini, long tick = Start, string process = "brave",
        Browser? window = null, string? folder = null, Func<Ini?>? readConfig = null,
        Func<Watch.AddressBar?>? readBar = null)
    {
        Assert.True(watcher.TryStart(tick));
        try
        {
            var result = watcher.WatchStep(tick, readConfig ?? (() => ini), process, tick, Now, TimeZoneInfo.Utc,
                folder ?? Folder, readBar ?? (window ?? browser).Open);
            result.Deliver(credits.Add, toasts.Add);
            return result;
        }
        finally { watcher.Release(tick); }
    }

    private void Miss(Ini ini)
    {
        browser.LoseFocusAfter = null;
        var result = Beat(ini);
        Assert.False(result.Performed);
        Assert.Equal("", result.CreditTarget);
        Assert.Equal("", result.Toast);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        Assert.True(browser.Focused);
        Assert.Equal(500, browser.Waited);
        Assert.InRange(browser.Probes, 2, 21);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(browser.Writes);
        browser.LoseFocusAfter = 0;
    }

    [Theory]
    [InlineData("typed", "k", 1)]
    [InlineData("focused", "k", 1)]   // a key during the first focus check after writing
    [InlineData("typed", "%2014%20m", 1)]   // inline completion of an earlier block page
    [InlineData("typed", "k", 2)]
    public void StrayTypingIsCorrectedBeforeTheOnlyEnterOnThisBeat(string when, string suffix, int collisions)
    {
        var ini = Block();
        browser.Text = Host;
        var posted = new List<string>();
        browser.At = step =>
        {
            if (step == when && browser.Text == Page && browser.Writes.Count <= collisions) browser.Text += suffix;
            if (step is "down" or "up") posted.Add(browser.Text);
        };

        Assert.True(Beat(ini).Performed);
        Assert.Equal(Enumerable.Repeat(Page, collisions + 1), browser.Writes);
        Assert.Equal(new[] { Page, Page }, posted);
        Assert.Equal(0, browser.Waited);
        Assert.Equal(Home, Assert.Single(credits));
        Assert.Empty(toasts);

        browser.Focused = true;
        browser.Text += suffix;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(collisions + 1, browser.Writes.Count);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(credits);
    }

    [Fact]
    public void ThreeStrayKeysLeaveTheEditForTheCooldownAndNeverSubmitASuffix()
    {
        var ini = Block("", Host);
        var actions = new List<string>();
        browser.At = step =>
        {
            if (step == "typed" && browser.Writes.Count <= 4) browser.Text += "k";
            if (step is "focus" or "write") actions.Add(step);
            if (step is "down" or "up") actions.Add(step + " " + browser.Text);
        };
        Assert.False(Beat(ini).Performed);
        Assert.Equal(Page + "k", browser.Text);
        Assert.Equal(Enumerable.Repeat(Page, 3), browser.Writes);
        foreach (int ms in new[] { 2_000, 4_000, 4_999 }) Assert.False(Beat(ini, Start + ms).Performed);
        Assert.Equal(new[] { "focus", "write", "write", "write" }, actions);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        Assert.Empty(toasts);

        // One more key on the next attempt. It gets its own bounded corrections.
        actions.Clear();
        ini.SetKeyValue("Time", "HighWater", Stamp(1));
        Assert.True(Beat(ini, Start + 5_000).Performed);
        Assert.Equal(new[] { "focus", "write", "write", "down " + Page, "up " + Page }, actions);
        Assert.Equal(Enumerable.Repeat(Page, 5), browser.Writes);
        Assert.Equal(Page, Assert.Single(credits));
        Assert.Single(toasts);
        Assert.False(Beat(ini, Start + 11_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
    }

    [Fact]
    public void ClickingBackIntoThePageLeavesAnExtendedEditForTheNextAttempt()
    {
        var ini = Block();
        browser.At = step =>
        {
            if (step != "typed") return;
            browser.Text += "k";
            browser.Focused = false;
        };
        Assert.False(Beat(ini).Performed);
        Assert.Single(browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        browser.At = null;
        Assert.False(Beat(ini, Start + 4_999).Performed);
        Assert.Equal(Page + "k", browser.Text);
        Assert.False(browser.Focused);
        Assert.True(Beat(ini, Start + 5_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(Page, browser.Text);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData("tab")]
    [InlineData("other block page")]
    [InlineData("typing")]
    public void LosingFocusWhileWaitingForEnterCanStillLeaveTheEditUnsent(string reason)
    {
        var ini = Block("", Host);
        browser.At = step =>
        {
            if (step != "probe") return;
            browser.Text = reason switch
            {
                "tab" => "other.example",
                "other block page" => Page.Replace(Host, "instagram.com"),
                _ => Page + "k"
            };
        };
        Assert.False(Beat(ini).Performed);
        Assert.False(browser.Focused);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);

        browser.At = null;
        if (reason != "typing") browser.Text = Page;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Equal(Page, Assert.Single(credits));
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALoadedBlockPageCanDropItsSchemeOrDecodeItsEscapes(bool bare)
    {
        var ini = Block();
        browser.At = step =>
        {
            if (step == "probe") browser.Text = bare ? Page["file:///".Length..] : Uri.UnescapeDataString(Page);
        };
        Assert.True(Beat(ini).Performed);
        browser.At = null;
        browser.Text = Page + "k";
        browser.Focused = true;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData(1, "")]
    [InlineData(30, "key")]
    public void ReturningToTheSameTabFinishesItsEditOnce(int beatsAway, string suffix)
    {
        var ini = Block();
        Miss(ini);
        browser.Focused = false;
        long tick = Start + 4_000;
        for (int i = 0; i < beatsAway; ++i)
        {
            browser.Text = i % 2 == 0 ? "https://example.org/" : "draft " + Page;
            Assert.False(Beat(ini, tick += 2_000).Performed);
        }
        Assert.Equal(1, browser.FocusCalls);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);

        // Returning to this tab and reaching the same block page manually look alike.
        browser.Text = Page + suffix;
        Assert.True(Beat(ini, tick += 2_000).Performed);
        browser.Focused = true;
        Assert.False(Beat(ini, tick + 6_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Fact]
    public void ANewMissInTheSameWindowReplacesTheOldTabAndKeepsItsOwnCredit()
    {
        var ini = Block(Host + "|instagram.com/reels");
        Miss(ini);
        browser.Text = "instagram.com/reels/42";
        browser.LoseFocusAfter = null;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        const string target = "https://instagram.com/";
        Assert.Equal(new[] { Page, target }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        browser.LoseFocusAfter = 0;
        browser.Text = Page;
        Assert.False(Beat(ini, Start + 12_000).Performed);
        Assert.Empty(credits);
        browser.Text = target + "extra";
        Assert.True(Beat(ini, Start + 14_000).Performed);
        Assert.Equal(new[] { Page, target, target }, browser.Writes);
        Assert.Equal(6, browser.Posts.Count);
        Assert.Equal(target, Assert.Single(credits));
        Assert.Empty(toasts);
    }

    [Fact]
    public void AnExtendedEditBelongsOnlyToTheWindowThatMissed()
    {
        var ini = Block();
        Miss(ini);
        var other = new Browser { Window = 12, Front = 12, Text = Page + "k", Focused = true };
        Assert.False(Beat(ini, Start + 6_000, window: other).Performed);
        Assert.Equal(0, other.FocusCalls);
        Assert.Empty(other.Writes);
        Assert.Empty(other.Posts);
        browser.Text = other.Text;
        Assert.True(Beat(ini, Start + 8_000).Performed);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("front")]
    [InlineData("process")]
    [InlineData("other text")]
    [InlineData("expired")]
    [InlineData("config fault")]
    [InlineData("write fault")]
    public void AnImmediateCorrectionRechecksTheRuleAndBarBeforeWriting(string change)
    {
        var ini = Block();
        bool sawSuffix = false, rechecked = false;
        browser.At = step =>
        {
            if (step == "typed") browser.Text += "k";
            if (step == "read" && browser.Writes.Count == 1) sawSuffix = true;
            if (step == "write" && sawSuffix && change == "write fault") throw new IOException();
        };
        Ini Read()
        {
            if (!sawSuffix) return ini;
            rechecked = true;
            switch (change)
            {
                case "focus": browser.Focused = false; break;
                case "front": browser.Front++; break;
                case "process": browser.Process = "notepad"; break;
                case "other text": browser.Text = "my draft"; break;
                case "expired": return new Ini();
                case "config fault": throw new IOException();
            }
            return ini;
        }
        Assert.False(Beat(ini, readConfig: Read).Performed);
        Assert.True(rechecked);
        // Any text in a bar we hold is his stray key, so it gets the full three writes.
        Assert.Equal(change == "other text" ? 3 : 1, browser.Writes.Count);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);

        browser.At = null;
        browser.Writes.Clear();
        browser.Writes.Add(Page);
        browser.Front = browser.Window;
        browser.Process = "brave";
        browser.Text = Page + "k";
        bool live = change != "expired";
        Assert.Equal(live, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(live ? 2 : 1, browser.Writes.Count);
        Assert.Equal(live ? 2 : 0, browser.Posts.Count);
        Assert.Equal(live ? 1 : 0, credits.Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void ExpiryAfterACorrectionStopsEnterAndRetiresTheEdit(int lastWrite)
    {
        var ini = Block("", Host);
        var ended = Block("", Host);
        ended.SetKeyValue("Time", "HighWater", Stamp(60));
        browser.At = step =>
        {
            if (step == "typed" && browser.Writes.Count < lastWrite) browser.Text += "k";
        };
        Assert.False(Beat(ini, readConfig: () => browser.Writes.Count == lastWrite ? ended : ini).Performed);
        Assert.Equal(Page, browser.Text);
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(lastWrite, browser.Writes.Count);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        Assert.Empty(toasts);
    }

    [Fact]
    public void AProviderThatThrowsAfterLeavingAnExtendedEditCanStillRecover()
    {
        var ini = Block();
        browser.At = step =>
        {
            if (step != "typed") return;
            browser.Text += "k";
            throw new IOException();
        };
        Assert.False(Beat(ini).Performed);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        browser.At = null;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData("tab")]
    [InlineData("ended")]
    [InlineData("scheme revealed")]
    public void FocusStillNeedsTheBlockedPageAndTheFirstWriteALiveRule(string change)
    {
        var ini = Block();
        int reads = 0;
        browser.Text = Host;
        browser.At = step =>
        {
            if (change == "tab" && step == "read" && ++reads == 2) browser.Text = "https://example.org/";
            if (step != "focus") return;
            if (change == "ended") ini.SetKeyValue("Time", "HighWater", Stamp(60));
            if (change == "scheme revealed") browser.Text = Home;
        };
        bool sameHit = change == "scheme revealed";
        Assert.Equal(sameHit, Beat(ini).Performed);
        Assert.Equal(change == "tab" ? 0 : 1, browser.FocusCalls);
        Assert.Equal(sameHit ? 1 : 0, browser.Writes.Count);
        Assert.Equal(sameHit ? 2 : 0, browser.Posts.Count);
        Assert.Equal(sameHit ? 1 : 0, credits.Count);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("click after focus check")]
    [InlineData("front")]
    [InlineData("process")]
    public void LosingTheBarDuringReadbackStopsACorrectedEnter(string change)
    {
        var ini = Block();
        bool checkedFocus = false;
        browser.At = step =>
        {
            if (step == "typed" && browser.Writes.Count == 1) browser.Text += "k";
            if (browser.Writes.Count != 2) return;
            if (step == "focused") checkedFocus = true;
            if (step != "read") return;
            if (change == "focus" || (change == "click after focus check" && checkedFocus)) browser.Focused = false;
            if (change == "front") browser.Front++;
            if (change == "process") browser.Process = "notepad";
        };
        Assert.False(Beat(ini).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        browser.At = null;
        browser.Front = browser.Window;
        browser.Process = "brave";
        browser.Text = Page;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 76)]
    [InlineData(true, 500)]
    public void OnlyObservedSubmissionCreditsTheHit(bool site, int delay)
    {
        var ini = site ? Block("", Host) : Block();
        browser.LoseFocusAfter = delay;
        var result = Beat(ini);
        Assert.True(result.Performed);
        Assert.Equal(Page, result.Target);
        Assert.Equal(new[] { Page }, browser.Writes);
        Assert.Equal(new (nint, uint, ulong, ulong)[]
        {
            (0x1234, 0x100, 13, 0x001C0001),
            (0x1234, 0x101, 13, 0xC01C0001)
        }, browser.Posts);
        Assert.InRange(browser.Waited, delay, Math.Min(delay + 49, 500));
        Assert.Equal(site ? Page : Home, Assert.Single(credits));
        if (site) Assert.Equal(Host + " is blocked until 19:00 — 1 h left", Assert.Single(toasts));
        else
        {
            Assert.Equal("42", Form.SlotIdOwningTarget(ini, result.CreditTarget));
            Assert.Empty(toasts);
        }
        result.Deliver(credits.Add, toasts.Add);   // Re-delivery cannot count the hit twice.
        browser.Focused = true;     // The user clicks into the address bar afterwards.
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(credits);
        Assert.Equal(site ? 1 : 0, toasts.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ExactEditRunsAllThreeStepsAtTheCooldown(bool site, bool focused)
    {
        var ini = site ? Block("", Host) : Block();
        Miss(ini);
        Assert.Equal(Page, browser.Text);
        Assert.Equal(2_000, Form.UrlWatchIntervalMs);
        Assert.Equal(5_000, Watch.RedirectCooldownMs);
        // Clicking back into WhatsApp and manually submitting the edit look identical here.
        browser.Focused = focused;
        var actions = new List<string>();
        browser.At = step => { if (step is "focus" or "write" or "down" or "up") actions.Add(step); };
        foreach (var ms in new[] { 2_000, 4_000, 4_999 }) Assert.False(Beat(ini, Start + ms).Performed);
        Assert.Empty(actions);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);

        ini.SetKeyValue("Time", "HighWater", Stamp(1));   // rebuilding would change the fragment
        var result = Beat(ini, Start + 5_000);
        Assert.True(result.Performed);
        Assert.Equal(Page, result.Target);
        Assert.Equal(new[] { "focus", "write", "down", "up" }, actions);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Equal(browser.Posts.Take(2), browser.Posts.Skip(2));
        Assert.Equal(site ? Page : Home, Assert.Single(credits));
        if (site) Assert.Equal(Host + " is blocked until 19:00 — 1 h left", Assert.Single(toasts));
        else Assert.Empty(toasts);
        browser.Focused = true;
        Assert.False(Beat(ini, Start + 11_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(2, browser.Writes.Count);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Single(credits);
        Assert.Equal(site ? 1 : 0, toasts.Count);
    }

    [Fact]
    public void MissesKeepRetryingAtTheCooldownUntilSeen()
    {
        var ini = Block("", Host);
        Miss(ini);
        browser.LoseFocusAfter = null;
        for (int i = 1; i <= 20; i++)
        {
            browser.Focused = i % 2 == 0;
            long tick = Start + i * 5_000;
            Assert.False(Beat(ini, tick - 1).Performed);
            Assert.Equal(i, browser.FocusCalls);
            Assert.False(Beat(ini, tick).Performed);
            Assert.Equal(i + 1, browser.FocusCalls);
            Assert.Equal(i + 1, browser.Writes.Count);
            Assert.Equal(2 * (i + 1), browser.Posts.Count);
            Assert.Empty(credits);
            Assert.Empty(toasts);
        }
        browser.LoseFocusAfter = 50;
        Assert.True(Beat(ini, Start + 105_000).Performed);
        browser.Focused = true;
        Assert.False(Beat(ini, Start + 405_000).Performed);
        Assert.Equal(22, browser.FocusCalls);
        Assert.Equal(Enumerable.Repeat(Page, 22), browser.Writes);
        Assert.Equal(44, browser.Posts.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("focus refused")]
    [InlineData("write")]
    [InlineData("front changed")]
    [InlineData("process changed")]
    [InlineData("switch during focus")]
    [InlineData("quit during focus")]
    [InlineData("zero handle")]
    [InlineData("not watched")]
    public void CannotTypeOrPostWithoutFocusAndTheReadWindow(string reason)
    {
        browser.At = step =>
        {
            if (step == reason) throw new InvalidOperationException();
            if (step == "read" && reason == "front changed") browser.Front++;
            if (step == "read" && reason == "process changed") browser.Process = "notepad";
            if (step == "focus" && reason == "switch during focus") browser.Front++;
            if (step == "focus" && reason == "quit during focus") browser.Process = "notepad";
        };
        if (reason == "focus refused") browser.CanFocus = false;
        if (reason == "zero handle") browser.Front = browser.Window = 0;
        var ini = Block();
        Assert.False(Beat(ini, process: reason == "not watched" ? "firefox" : "brave").Performed);
        if (reason == "not watched") Assert.Equal(0, browser.Opens);
        Assert.Empty(browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);

        browser.At = null;
        browser.Window = browser.Front = 0x1234;
        browser.Process = "brave";
        browser.CanFocus = true;
        browser.Focused = true;
        browser.Text = Page;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Empty(browser.Writes);
        Assert.Empty(browser.Posts);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("focus")]
    [InlineData("front")]
    [InlineData("process")]
    [InlineData("read fault")]
    [InlineData("focus fault")]
    public void ARefusalAfterTypingStopsEnterButKeepsTheAttempt(string change)
    {
        browser.At = step =>
        {
            if (step != "typed") return;
            if (change == "text") browser.Text += " ";
            if (change == "focus") browser.Focused = false;
            if (change == "front") browser.Front++;
            if (change == "process") browser.Process = "explorer";
            if (change == "read fault") browser.At = s => { if (s == "read") throw new IOException(); };
            if (change == "focus fault") browser.At = s => { if (s == "focused") throw new IOException(); };
        };
        var ini = Block();
        Assert.False(Beat(ini).Performed);
        int writes = change == "text" ? 3 : 1;   // a space after every write is still our prefix
        Assert.Equal(Enumerable.Repeat(Page, writes), browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        browser.At = null;
        browser.Focused = false;
        browser.Text = Page;
        browser.Front = browser.Window;
        browser.Process = "brave";
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(Enumerable.Repeat(Page, writes + 1), browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData("case")]
    [InlineData("space")]
    [InlineData("decoded")]
    [InlineData("fragment")]
    [InlineData("other page")]
    public void OnlyTheLiteralPrefixRetriesAndOtherTextLeavesTheAttemptPending(string reason)
    {
        var ini = Block();
        Miss(ini);
        switch (reason)
        {
            case "case": browser.Text = Page.ToUpperInvariant(); break;
            case "space": browser.Text += " "; break;
            case "decoded": browser.Text = Uri.UnescapeDataString(Page); break;
            case "fragment": browser.Text = Page.Replace("19%3A00", "20%3A00"); break;
            case "other page": browser.Text = "https://example.com/"; break;
        }
        browser.Focused = false;
        bool extended = reason == "space";
        Assert.Equal(extended, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(extended ? 2 : 1, browser.FocusCalls);
        Assert.Equal(extended ? 2 : 1, browser.Writes.Count);
        Assert.Equal(extended ? 4 : 2, browser.Posts.Count);
        browser.Text = Page;
        browser.Focused = true;
        Assert.Equal(!extended, Beat(ini, Start + 12_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
        Assert.Empty(toasts);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("read")]
    [InlineData("foreground")]
    [InlineData("process")]
    [InlineData("no bar")]
    [InlineData("no value")]
    [InlineData("empty value")]
    [InlineData("no foreground")]
    [InlineData("front changed")]
    [InlineData("process changed")]
    [InlineData("no config")]
    [InlineData("config fault")]
    [InlineData("reload missing")]
    [InlineData("reload fault")]
    public void AnUnreliableReadOnlySkipsThatBeat(string reason)
    {
        var ini = Block();
        Miss(ini);
        int loads = 0;
        Ini? Config()
        {
            loads++;
            if (reason == "no config" || (reason == "reload missing" && loads == 2)) return null;
            if (reason == "config fault" || (reason == "reload fault" && loads == 2)) throw new IOException();
            return ini;
        }
        // A different string is only evidence of an edit in the right foreground browser.
        if (reason is "front changed" or "process changed") browser.Text = "other.example";
        browser.At = step =>
        {
            if (step == reason) throw new IOException();
            if (step == "read" && reason == "front changed") browser.Front++;
            if (step == "read" && reason == "process changed") browser.Process = "bravery";
        };
        if (reason == "no value") browser.Text = null!;
        if (reason == "empty value") browser.Text = "";
        if (reason == "no foreground") browser.Front = 0;
        Assert.False(Beat(ini, Start + 6_000, readConfig: Config,
            readBar: () => reason == "no bar" ? null : browser.Open()).Performed);
        Assert.Equal(1, browser.FocusCalls);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        browser.At = null;
        browser.Front = browser.Window;
        browser.Process = "brave";
        browser.Text = Page;
        Assert.True(Beat(ini, Start + 8_000).Performed);   // a skipped read spent no cooldown
        Assert.Equal(2, browser.FocusCalls);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Single(credits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASlotReadFaultCannotRetireAnAttempt(bool site)
    {
        bool fault = false;
        watcher = new(s => fault && s == Stamp(60) ? throw new IOException() : s);
        var ini = site ? Block("", Host) : Block();
        Miss(ini);
        fault = true;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Single(browser.Writes);
        fault = false;
        Assert.True(Beat(ini, Start + 12_000).Performed);
        Assert.Single(credits);
    }

    [Fact]
    public void OtherWindowsAndProgramsCanStayInFrontForManyBeats()
    {
        var ini = Block();
        Miss(ini);
        var other = new Browser { Window = 123, Front = 123, Text = Page, Focused = true };
        for (int i = 1; i <= 12; i++)
        {
            string process = i % 2 == 0 ? "chrome" : "notepad";
            Assert.False(Beat(ini, Start + i * 2_000, process, other).Performed);
        }
        Assert.InRange(other.Opens, 1, 6);
        Assert.Equal(0, other.FocusCalls);
        Assert.Empty(other.Writes);
        Assert.Empty(other.Posts);
        Assert.Empty(credits);
        browser.Focused = false;
        Assert.True(Beat(ini, Start + 26_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        Assert.All(browser.Posts, key => Assert.Equal(browser.Window, key.Window));
        Assert.Single(credits);
    }

    [Fact]
    public void ASecondWindowCanHaveItsOwnHitAndMissWithoutReplacingTheFirst()
    {
        var ini = Block(Host + "|instagram.com/reels");
        Miss(ini);
        var other = new Browser { Window = 123, Front = 123, Text = "instagram.com/reels/42", LoseFocusAfter = null };
        Assert.False(Beat(ini, Start + 4_999, window: other).Performed);
        Assert.Empty(other.Writes);
        Assert.False(Beat(ini, Start + 5_000, window: other).Performed);
        Assert.Equal("https://instagram.com/", Assert.Single(other.Writes));
        Assert.False(Beat(ini, Start + 9_999).Performed);
        Assert.Single(browser.Writes);
        Assert.True(Beat(ini, Start + 10_000).Performed);
        other.LoseFocusAfter = 0;
        Assert.True(Beat(ini, Start + 15_000, window: other).Performed);
        Assert.Equal(new[] { Home, "https://instagram.com/" }, credits);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(new[] { "https://instagram.com/", "https://instagram.com/" }, other.Writes);
        Assert.All(other.Posts, key => Assert.Equal(other.Window, key.Window));
    }

    [Fact]
    public void PendingWindowsAreBoundedAndRepeatedMissesUseOneSlot()
    {
        var ini = Block();
        long tick = Start;
        var windows = Enumerable.Range(1, 17)
            .Select(i => new Browser { Window = i, Front = i, LoseFocusAfter = null }).ToList();
        foreach (var w in windows)
        {
            Assert.False(Beat(ini, tick += 5_000, window: w).Performed);
            Assert.False(Beat(ini, tick += 5_000, window: w).Performed);
            Assert.Equal(new[] { Page, Page }, w.Writes);
            w.LoseFocusAfter = 0;
        }
        Assert.False(Beat(ini, tick += 5_000, window: windows[0]).Performed);
        Assert.Equal(4, windows[0].Posts.Count);
        foreach (var w in windows.Skip(1)) Assert.True(Beat(ini, tick += 5_000, window: w).Performed);
        Assert.Equal(16, credits.Count);
    }

    [Fact]
    public void ARefusedOrFinishedWriteCannotEvictAnUnsubmittedOne()
    {
        var ini = Block();
        long tick = Start;
        var windows = Enumerable.Range(1, 16)
            .Select(i => new Browser { Window = i, Front = i, LoseFocusAfter = null }).ToList();
        foreach (var w in windows) Assert.False(Beat(ini, tick += 5_000, window: w).Performed);
        browser.At = step => { if (step == "write") throw new IOException(); };
        Assert.False(Beat(ini, tick += 5_000).Performed);
        Assert.Empty(browser.Writes);
        browser.At = null;
        Assert.True(Beat(ini, tick += 5_000).Performed);
        foreach (var w in windows)
        {
            w.LoseFocusAfter = 0;
            Assert.True(Beat(ini, tick += 5_000, window: w).Performed);
        }
        Assert.Equal(17, credits.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABlockedAddressBackInTheBarGetsANormalHitOnThatBeat(bool sameSite)
    {
        var ini = Block(Host + "|instagram.com/reels");
        browser.At = step => { if (step == "typed") browser.Focused = false; };
        Assert.False(Beat(ini).Performed);
        Assert.Empty(browser.Posts);
        browser.At = null;
        browser.Text = sameSite ? Home : "instagram.com/reels/42";
        ini.SetKeyValue("Time", "HighWater", Stamp(1));
        var hit = Beat(ini, Start + 5_000);
        Assert.True(hit.Performed);
        string target = sameSite ? Page.Replace("19%3A00&r=1%20h", "18%3A59&r=59%20m") : "https://instagram.com/";
        Assert.Equal(new[] { Page, target }, browser.Writes);
        Assert.Equal(sameSite ? Home : target, Assert.Single(credits));
        Assert.Equal(2, browser.Posts.Count);
        browser.Text = Page;
        Assert.False(Beat(ini, Start + 10_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
    }

    [Fact]
    public void ClickingInTheBlockPageNeverCreatesARetry()
    {
        var ini = Block(Host + "|" + Folder[0] + "|blocked.html");
        browser.Focused = true;
        long tick = Start;
        var bare = Page["file:///".Length..];
        foreach (var text in new[] { Page, bare, Uri.UnescapeDataString(bare), bare.Replace('/', '\\') })
        {
            browser.Text = text;
            Assert.False(Beat(ini, tick += 6_000).Performed);
        }
        Assert.Empty(browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
    }

    [Theory]
    [InlineData(false, "expired")]
    [InlineData(true, "expired")]
    [InlineData(false, "retired")]
    [InlineData(true, "retired")]
    [InlineData(false, "unrelated")]
    [InlineData(true, "unrelated")]
    [InlineData(false, "no deadline")]
    [InlineData(true, "no deadline")]
    public void OnlyALiveSlotHoldingTheRuleCanRetry(bool site, string reason)
    {
        var ini = site ? Block("", Host) : Block();
        Miss(ini);
        var next = site ? Block("", Host) : Block();
        if (reason == "expired") next.SetKeyValue("Time", "HighWater", Stamp(60));
        if (reason == "retired") next = new Ini();
        if (reason == "no deadline") next.SetKeyValue("Slot1", "Until", "");
        if (reason == "unrelated") next = Block(Host + "/send", "other.example");
        next.SetKeyValue("Slot2", "Sites", "example.net");
        next.SetKeyValue("Slot2", "Until", Stamp(120));
        Assert.False(Beat(next, Start + 6_000).Performed);
        Assert.False(Beat(ini, Start + 12_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(browser.Writes);
        Assert.Empty(credits);
        Assert.Empty(toasts);
    }

    [Fact]
    public void TheRawUrlUnionStillPermitsAFreshHitButCannotAuthorizeARetry()
    {
        var ini = Block();
        ini.SetKeyValue("Slot1", "Until", "");
        Miss(ini);
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.False(Beat(Block(), Start + 12_000).Performed);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Theory]
    [InlineData("notepad")]
    [InlineData("msedge")]
    public void ExpiryWhileAwayCannotLeakIntoALaterBlock(string process)
    {
        var ini = Block();
        Miss(ini);
        var ended = Block();
        ended.SetKeyValue("Time", "HighWater", Stamp(60));
        var other = new Browser { Front = 123, Window = 123, Text = "other.example" };
        Assert.False(Beat(ended, Start + 2_000, process, other).Performed);
        Assert.Empty(other.Writes);
        Assert.Empty(other.Posts);
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Fact]
    public void AReloadCanRetireAnotherWindowsRule()
    {
        var both = Block(Host + "|instagram.com/reels");
        Miss(both);
        var other = new Browser { Window = 123, Front = 123, Text = "instagram.com/reels/one" };
        var remaining = Block("instagram.com/reels");
        Assert.True(Beat(both, Start + 6_000, window: other,
            readConfig: () => other.Writes.Count == 0 ? both : remaining).Performed);
        Assert.False(Beat(both, Start + 12_000).Performed);   // even though WhatsApp is armed again
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Equal("https://instagram.com/", Assert.Single(credits));
    }

    [Fact]
    public void AHomeRuleIsNotTheWholeHostRuleThatFired()
    {
        browser.Text = Home + "send";
        Miss(Block());
        Assert.False(Beat(Block(Host + "/"), Start + 6_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Fact]
    public void RetryChecksTheOriginalPathNotTheHomePageOrTheStatsOwner()
    {
        browser.Text = "instagram.com/reels/one";
        var ini = Block("instagram.com/reels");
        ini.SetKeyValue("Slot2", "UrlPatterns", "instagram.com/");
        ini.SetKeyValue("Slot2", "Until", Stamp(120));
        Miss(ini);
        Assert.StartsWith("file:///", browser.Text);
        ini.SetKeyValue("Time", "HighWater", Stamp(60));
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Theory]
    [InlineData("instagram.com/reels", "instagram.com/reels/42", "https://instagram.com/")]
    [InlineData("youtube.com/shorts", "m.youtube.com/shorts/42", Watch.YouTubeRedirect)]
    public void OrdinaryUrlTargetsCanRetryWhenAnotherSlotStillHasThePattern(string pattern, string url, string target)
    {
        browser.Text = url;
        var ini = Block(pattern);
        Miss(ini);
        Assert.Equal(target, browser.Text);
        ini.SetKeyValue("Time", "HighWater", Stamp(60));
        ini.SetKeyValue("Slot2", "UrlPatterns", "  " + pattern.ToUpperInvariant() + "  |abc");
        ini.SetKeyValue("Slot2", "Until", Stamp(120));
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(target, Assert.Single(credits));
        Assert.Equal(new[] { target, target }, browser.Writes);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Empty(toasts);
    }

    [Theory]
    [InlineData("pending url")]
    [InlineData("scheduled url")]
    [InlineData("scheduled site")]
    [InlineData("site variant")]
    public void TheExistingSlotAndHostRulesAlsoApplyAfterAMiss(string kind)
    {
        var ini = kind.EndsWith("url") ? Block() : Block("", "whatsapp.com");
        if (kind != "site variant") ini.SetKeyValue("Slot1", "Until", "");
        if (kind == "pending url") ini.SetKeyValue("Slot1", "StartAt", Stamp(15));
        if (kind.StartsWith("scheduled")) ini.SetKeyValue("Slot1", "ScheduleActiveUntil", Stamp(60));
        if (kind == "scheduled site")
        {
            ini.SetKeyValue("Slot1", "Sites", "");
            ini.SetKeyValue("Slot1", "ScheduleSpec", "v2;12345:0900-1900;sites=whatsapp.com");
        }
        Miss(ini);
        var target = Assert.Single(browser.Writes);
        Assert.Contains("#h=" + Host, target);
        browser.Focused = false;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(new[] { target, target }, browser.Writes);
        Assert.Equal(kind.EndsWith("url") ? Home : target, Assert.Single(credits));
        Assert.Equal(kind.EndsWith("url") ? 0 : 1, toasts.Count);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("read")]
    [InlineData("foreground")]
    [InlineData("process")]
    [InlineData("focus")]
    [InlineData("focused")]
    [InlineData("write")]
    [InlineData("typed")]
    [InlineData("down")]
    [InlineData("up")]
    [InlineData("probe")]
    [InlineData("wait")]
    public void ProviderFailuresEarnNoCreditAndLeaveLaterBeatsRunning(string fault)
    {
        var ini = Block("", Host);
        browser.LoseFocusAfter = null;
        browser.At = step => { if (step == fault) throw new InvalidOperationException(); };
        Assert.False(Beat(ini).Performed);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        int written = browser.Writes.Count;
        browser.At = null;
        browser.LoseFocusAfter = 0;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(written + 1, browser.Writes.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
        Assert.Equal(Host, ini.GetKeyValue("Slot1", "Sites"));
        Assert.Equal(Stamp(60), ini.GetKeyValue("Slot1", "Until"));
        Assert.Equal(Stamp(0), ini.GetKeyValue("Time", "HighWater"));
    }

    [Theory]
    [InlineData(0x100)]
    [InlineData(0x101)]
    public void ARefusedPostCannotEarnCredit(int message)
    {
        browser.RefuseMessage = (uint)message;
        var ini = Block();
        Assert.False(Beat(ini).Performed);
        Assert.Empty(credits);
        Assert.Equal(message == 0x100 ? 1 : 2, browser.Posts.Count);
        browser.RefuseMessage = 0;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Single(credits);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
    }

    [Theory]
    [InlineData("focus")]
    [InlineData("focus refused")]
    [InlineData("focused")]
    [InlineData("write")]
    [InlineData("switch during focus")]
    [InlineData("quit during focus")]
    public void FailingBeforeRetypingLeavesThePreviousEditPending(string reason)
    {
        var ini = Block();
        Miss(ini);
        browser.Focused = false;
        browser.CanFocus = reason != "focus refused";
        browser.At = step =>
        {
            if (step == reason) throw new IOException();
            if (step == "focus" && reason == "switch during focus") browser.Front++;
            if (step == "focus" && reason == "quit during focus") browser.Process = "notepad";
        };
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        browser.At = null;
        browser.Front = browser.Window;
        browser.Process = "brave";
        browser.CanFocus = true;
        Assert.False(Beat(ini, Start + 10_999).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.True(Beat(ini, Start + 11_000).Performed);
        Assert.Equal(3, browser.FocusCalls);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Single(credits);
    }

    [Theory]
    [InlineData("read", false)]    // he typed it himself before we touched the bar
    [InlineData("focus", true)]    // his key fell into the bar we had just selected
    public void ARetryOverwritesOnlyWhatLandsAfterItTakesFocus(string when, bool ours)
    {
        var ini = Block();
        Miss(ini);
        int reads = 0;
        browser.At = step => { if (step == when && (ours || ++reads == 3)) browser.Text = "new draft"; };
        Assert.Equal(ours, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(ours ? Page : "new draft", browser.Text);
        Assert.Equal(ours ? 2 : 1, browser.FocusCalls);
        Assert.Equal(ours ? 2 : 1, browser.Writes.Count);
        Assert.Equal(ours ? 1 : 0, credits.Count);
        browser.At = null;
        browser.Text = Page;
        Assert.Equal(!ours, Beat(ini, Start + 12_000).Performed);
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Theory]
    [InlineData("switch")]
    [InlineData("quit")]
    public void LosingFocusInTheWrongForegroundCannotConfirmSubmission(string change)
    {
        var ini = Block("", Host);
        browser.At = step =>
        {
            if (step != "probe") return;
            if (change == "switch") browser.Front++;
            else browser.Process = "explorer";
        };
        Assert.False(Beat(ini).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        browser.At = null;
        browser.Process = "brave";
        browser.Front = browser.Window;
        Assert.True(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(2, browser.FocusCalls);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Fact]
    public void RetrySharesTheAttemptCooldownAndSiteToastLatchWithFreshHits()
    {
        var ini = Block("", Host);
        Miss(ini);
        Assert.True(Beat(ini, Start + 6_000).Performed);
        browser.Text = Home;
        int opens = browser.Opens;
        Assert.False(Beat(ini, Start + 10_999).Performed);
        Assert.Equal(opens, browser.Opens);
        Assert.True(Beat(ini, Start + 11_000).Performed);
        Assert.Equal(2, credits.Count);
        Assert.Single(toasts);
        browser.Text = Home;
        Assert.True(Beat(ini, Start + 306_000).Performed);
        Assert.Equal(2, toasts.Count);
    }

    [Fact]
    public void ToastHistoryIsBoundedWithoutDroppingALiveLatch()
    {
        var latch = new Watch.HostLatch(Watch.SiteToastLatchMs);
        for (int i = 0; i < 60; i++) Assert.True(latch.TryTake($"site{i}", Start + i * 5_000));
        Assert.False(latch.TryTake("extra", Start + 299_999));   // faster than the watcher can fire
        Assert.True(latch.TryTake("extra", Start + 300_000));
        Assert.False(latch.TryTake("SITE1", Start + 304_999));
        Assert.True(latch.TryTake("site1", Start + 305_000));
        Assert.False(latch.TryTake("extra", Start + 305_000));
    }

    [Fact]
    public void MissingPageKeepsTheUrlFallbackAndSkipsASite()
    {
        string absent = Path.Combine(Folder, "absent-page");
        Assert.False(Beat(Block("", Host), folder: absent).Performed);
        Assert.Empty(browser.Posts);
        Assert.Equal(Home, Beat(Block(), Start + 2_000, folder: absent).Target);
        Assert.Equal(Home, Assert.Single(credits));
        Assert.Empty(toasts);
    }

    [Fact]
    public void ARefusedWriteOfTextAlreadyInTheBarIsNotOurEdit()
    {
        var ini = Block();
        browser.At = step => { if (step == "write") throw new IOException(); };
        Assert.False(Beat(ini, folder: Path.Combine(Folder, "absent-page")).Performed);
        Assert.Equal(Home, browser.Text);   // the fallback was already there before the refusal
        Assert.Empty(browser.Writes);
        Assert.Empty(browser.Posts);
        browser.At = null;
        Assert.Equal(Page, Beat(ini, Start + 6_000).Target);   // a fresh hit uses the available page
        Assert.Equal(Page, Assert.Single(browser.Writes));
        Assert.Equal(Home, Assert.Single(credits));
    }

    [Fact]
    public void ExpiringAMissedFallbackCannotTurnItIntoAFreshHitOnThatBeat()
    {
        var ini = Block();
        browser.LoseFocusAfter = null;
        Assert.False(Beat(ini, folder: Path.Combine(Folder, "absent-page")).Performed);
        Assert.Equal(Home, Assert.Single(browser.Writes));
        browser.LoseFocusAfter = 0;
        ini.SetKeyValue("Time", "HighWater", Stamp(60));  // plaintext pattern still present
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(1, browser.FocusCalls);
        Assert.Single(browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Fact]
    public void AnExtendedFallbackCannotBeReusedAsAFreshHitAtExpiry()
    {
        var ini = Block();
        browser.LoseFocusAfter = null;
        Assert.False(Beat(ini, folder: Path.Combine(Folder, "absent-page")).Performed);
        browser.Text = Home + "k";   // still matches the raw pattern
        browser.LoseFocusAfter = 0;
        ini.SetKeyValue("Time", "HighWater", Stamp(60));
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal(1, browser.FocusCalls);
        Assert.Equal(Home, Assert.Single(browser.Writes));
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TakeoverOnTheFinalForegroundCheckStopsEnterUnderTheLock(bool strayKey)
    {
        const long next = Start + 60_000;
        var ini = Block("", Host);
        bool tookOver = false;
        browser.At = step =>
        {
            if (step == "typed" && strayKey && browser.Writes.Count == 1) browser.Text += "k";
            // The bar has returned the exact target and still reports the right
            // window. Only the owner check beside the posts can veto them now.
            if (step == "foreground" && browser.Text == Page && !tookOver)
                tookOver = watcher.TryStart(next);
        };
        Assert.False(Beat(ini).Performed);
        Assert.True(tookOver);
        Assert.Equal(strayKey ? 2 : 1, browser.Writes.Count);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        Assert.False(watcher.TryStart(next + 2_000));

        browser.At = null;
        watcher.Release(next);
        Assert.True(Beat(ini, next + 2_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    // The old pass is inside a provider call when the other one takes over.
    private async Task StallPass(Ini ini, long tick, string stalledAt, Action duringStall, bool failOnReturn = false)
    {
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        browser.At = step =>
        {
            if (step != stalledAt) return;
            browser.At = null;
            waiting.SetResult();
            resume.Wait(TimeSpan.FromSeconds(15));
            if (failOnReturn) throw new IOException();
        };
        var old = Task.Run(() => Beat(ini, tick));
        Form.WatchOutcome result;
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            duringStall();
        }
        finally
        {
            resume.Set();
            result = await old;
        }
        Assert.False(result.Performed);
    }

    [Theory]
    [InlineData("read", false)]
    [InlineData("focus", false)]
    [InlineData("typed", false)]
    [InlineData("probe", false)]
    [InlineData("probe", true)]
    public async Task LatePassCannotPostOrOverwriteItsReplacement(string stalledAt, bool sawBlur)
    {
        browser.LoseFocusAfter = sawBlur ? 0 : null;
        var next = new Browser { Window = 0x5678, Front = 0x5678, LoseFocusAfter = null };
        const long takeover = Start + 60_000;
        var ini = Block("", Host);
        await StallPass(Block(), Start, stalledAt, () =>
        {
            Assert.False(watcher.TryStart(takeover - 1));
            Assert.True(watcher.TryStart(takeover));
            var result = watcher.WatchStep(takeover, () => ini, "chrome", takeover, Now, TimeZoneInfo.Utc, Folder, next.Open);
            Assert.False(result.Performed);
            Assert.Equal(2, next.Posts.Count);
        });

        Assert.Empty(credits);
        Assert.Equal(stalledAt == "probe" ? 2 : 0, browser.Posts.Count);
        if (stalledAt is "read" or "focus") Assert.Empty(browser.Writes);
        Assert.False(watcher.TryStart(takeover + 2_000));  // old finally did not release the new pass
        watcher.Release(takeover);
        next.LoseFocusAfter = 0;
        Assert.False(Beat(ini, takeover + 4_999, window: next).Performed);
        Assert.True(Beat(ini, takeover + 5_000, window: next).Performed);
        Assert.Equal(new[] { Page, Page }, next.Writes);
        Assert.Equal(4, next.Posts.Count);
        Assert.All(next.Posts, key => Assert.Equal(next.Window, key.Window));
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("back to blocked address")]
    [InlineData("ended")]
    public void OnlyExpiryDiscardsTheAttemptDuringCooldown(string change)
    {
        var ini = Block();
        Miss(ini);
        if (change == "edit") browser.Text += "x";
        if (change == "back to blocked address") browser.Text = Home;
        Assert.False(Beat(change == "ended" ? Block("other.example") : ini, Start + 2_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(browser.Writes);
        Assert.Empty(credits);
        browser.Focused = true;
        browser.Text = Page;
        bool live = change != "ended";
        Assert.Equal(live, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(live ? 4 : 2, browser.Posts.Count);
        Assert.Equal(live ? 2 : 1, browser.Writes.Count);
        Assert.Equal(live ? 1 : 0, credits.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RetiringTheSlotDuringARetryReadPreventsEnter(bool site)
    {
        var ini = site ? Block("", Host) : Block();
        Miss(ini);
        bool retired = false;
        browser.At = step => { if (step == "read") retired = true; };
        Assert.False(Beat(ini, Start + 6_000, readConfig: () => retired ? new Ini() : ini).Performed);
        Assert.True(retired);
        browser.At = null;
        Assert.False(Beat(ini, Start + 12_000).Performed);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EndedAfterTypingMeansNoEnterAndNoLaterRetry(bool retry, bool site)
    {
        var ini = site ? Block("", Host) : Block();
        var expired = site ? Block("", Host) : Block();
        expired.SetKeyValue("Time", "HighWater", Stamp(60));
        if (retry) Miss(ini);
        bool ended = false;
        browser.At = step => { if (step == "typed") ended = true; };
        Assert.False(Beat(ini, Start + 6_000, readConfig: () => ended ? expired : ini).Performed);
        Assert.True(ended);
        browser.At = null;
        Assert.False(Beat(ini, Start + 12_000).Performed);
        Assert.Equal(retry ? 2 : 1, browser.Writes.Count);
        Assert.Equal(retry ? 2 : 0, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AConfigFailureAfterTypingSkipsEnterAndKeepsTheEdit(bool retry)
    {
        var ini = Block("", Host);
        if (retry) Miss(ini);
        bool typed = false;
        browser.At = step => { if (step == "typed") typed = true; };
        Assert.False(Beat(ini, Start + 6_000, readConfig: () => typed ? throw new IOException() : ini).Performed);
        Assert.True(typed);
        Assert.Equal(retry ? 2 : 0, browser.Posts.Count);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        browser.At = null;
        Assert.True(Beat(ini, Start + 12_000).Performed);
        Assert.Equal(retry ? 3 : 2, browser.Writes.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("window")]
    [InlineData("fault")]
    public void TheRetryRechecksTheBarAfterReloadingTheSlot(string change)
    {
        var ini = Block();
        Miss(ini);
        int reads = 0;
        Ini Read()
        {
            if (++reads == 2)
            {
                if (change == "text") browser.Text += "!";
                if (change == "window") browser.Front++;
                if (change == "fault") throw new IOException();
            }
            return ini;
        }
        bool extended = change == "text";
        Assert.Equal(extended, Beat(ini, Start + 6_000, readConfig: Read).Performed);
        Assert.Equal(extended ? 4 : 2, reads);
        Assert.Equal(extended ? 4 : 2, browser.Posts.Count);
        Assert.Equal(extended ? 2 : 1, browser.Writes.Count);
        Assert.Equal(extended ? 1 : 0, credits.Count);
        browser.Text = Home;
        browser.Front = browser.Window;
        Assert.True(Beat(ini, Start + 12_000).Performed);   // a new hit still works
    }

    [Fact]
    public void AnEditDuringReloadGetsMatchedAgainstTheReloadedRules()
    {
        var ini = Block();
        Miss(ini);
        var added = Block(Host + "|instagram.com/reels");
        int reads = 0;
        Ini Read()
        {
            if (++reads == 1) return ini;
            if (reads == 2) browser.Text = "instagram.com/reels/one";
            return added;
        }
        var result = Beat(ini, Start + 6_000, readConfig: Read);
        Assert.True(result.Performed);
        Assert.Equal(new[] { Page, "https://instagram.com/" }, browser.Writes);
        Assert.Equal("https://instagram.com/", Assert.Single(credits));
    }

    [Fact]
    public void SlowProbesUseTheSameHalfSecondBudget()
    {
        browser.LoseFocusAfter = null;
        browser.At = step => { if (step == "probe") browser.Waited += 100; };
        Assert.False(Beat(Block()).Performed);
        Assert.InRange(browser.Waited, 500, 600);
        Assert.Empty(credits);
    }

    [Theory]
    [InlineData("read")]
    [InlineData("focus")]
    [InlineData("typed")]
    [InlineData("probe")]
    public async Task AStalledRetryCannotPostOrCreditAfterItsReplacementSucceeds(string stalledAt)
    {
        var ini = Block("", Host);
        Miss(ini);
        await StallPass(ini, Start + 6_000, stalledAt, () =>
            Assert.True(Beat(ini, Start + 66_000).Performed));
        browser.Focused = true;
        Assert.False(Beat(ini, Start + 72_000).Performed);
        Assert.Equal(stalledAt == "probe" ? 6 : 4, browser.Posts.Count);
        Assert.Equal(stalledAt is "typed" or "probe" ? 3 : 2, browser.Writes.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData("typed")]
    [InlineData("probe")]
    public async Task AnOvertakenWriteSurvivesAnUnrelatedPass(string stalledAt)
    {
        var ini = Block();
        await StallPass(ini, Start, stalledAt, () =>
            Assert.False(Beat(ini, Start + 60_000, "notepad").Performed));
        Assert.Equal(stalledAt == "probe" ? 2 : 0, browser.Posts.Count);
        Assert.Empty(credits);
        browser.Focused = false;
        Assert.True(Beat(ini, Start + 62_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Single(credits);
    }

    [Fact]
    public async Task TakeoverCanSubmitTheVisibleEditBeforeSetValueReturns()
    {
        var ini = Block("", Host);
        await StallPass(ini, Start, "typed", () =>
        {
            Assert.Empty(browser.Posts);
            Assert.True(Beat(ini, Start + 60_000).Performed);
        });
        browser.Focused = true;
        Assert.False(Beat(ini, Start + 66_000).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Fact]
    public async Task AStalledWriteThatNeverTypedLeavesNoAttempt()
    {
        var ini = Block();
        await StallPass(ini, Start, "write", () =>
            Assert.False(Beat(ini, Start + 60_000, "notepad").Performed), failOnReturn: true);
        browser.Focused = true;
        browser.Text = Page;
        Assert.False(Beat(ini, Start + 66_000).Performed);
        Assert.Empty(browser.Writes);
        Assert.Empty(browser.Posts);
        Assert.Empty(credits);
    }

    [Fact]
    public async Task AStaleWriteFailureCannotCancelItsReplacementsMiss()
    {
        var ini = Block();
        browser.LoseFocusAfter = null;
        await StallPass(ini, Start, "typed", () =>
        {
            Assert.False(Beat(ini, Start + 60_000).Performed);
            // The late provider can't confirm its own edit, even by reading it back.
            browser.At = step => { if (step == "read") throw new IOException(); };
        }, failOnReturn: true);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Empty(credits);
        browser.At = null;
        browser.LoseFocusAfter = 0;
        Assert.True(Beat(ini, Start + 66_000).Performed);
        Assert.Equal(3, browser.Writes.Count);
        Assert.Equal(4, browser.Posts.Count);
        Assert.Single(credits);
    }

    // ---- Build 5: his keys and clicks at every step of an attempt ----

    // One tab in a real-enough browser: focus selects everything, a key replaces the
    // selection, a click leaves the bar, and Enter goes to whatever has focus.
    private sealed class Tab
    {
        public string Text = Host, Title = Host + " WhatsApp - Brave";
        public bool Focused, Selected, HasTitle = true, Reached, EnterInPage;
        public int Taps, FocusCalls, Writes, Waited;
        public Action<int>? Hands;
        public Action? BeforeEnter;
        public readonly List<string> Sent = new();

        public void Key(char c) { if (Focused) { Text = Selected ? c.ToString() : Text + c; Selected = false; } }
        public void Backspace() { if (Focused) { Text = Selected || Text == "" ? "" : Text[..^1]; Selected = false; } }
        public void Click() => Focused = Selected = false;
        public void Do(string act)
        {
            foreach (char c in act)
                if (c == '<') Backspace(); else if (c == '!') Click(); else Key(c);
        }

        // Before and after the effect of every call the watcher makes.
        private T Step<T>(Func<T> effect)
        {
            Hands?.Invoke(++Taps);
            T result = effect();
            Hands?.Invoke(++Taps);
            return result;
        }

        public Watch.AddressBar Open() => new((nint)7)
        {
            Foreground = () => Step(() => (nint)7),
            ProcessName = _ => Step(() => "brave"),
            ReadValue = () => Step(() => Text),
            Title = HasTitle ? () => Step(() => Title) : null,
            TakeFocus = () => Step(() => { FocusCalls++; if (!Focused) Focused = Selected = true; return 0; }),
            SetValue = v => Step(() => { Writes++; Text = v; Selected = false; return 0; }),
            HasFocus = () => Step(() => Focused),
            Post = (h, m, k, d) => Step(() =>
            {
                if (m != 0x100) return true;
                BeforeEnter?.Invoke();
                if (!Focused) { EnterInPage = true; return true; }
                Sent.Add(Text);
                Reached = Text.StartsWith("file:///") && Text.Contains("blocked.html#h=" + Host);
                Text = Text.Replace("file:///", "");
                Title = Host + " blocked - MonkMode - Brave";
                Click();
                return true;
            }),
            Tick = () => Waited,
            Pause = ms => Waited += ms
        };
    }

    private long TabBeats(Tab tab, Func<Ini?> config, long tick, int beats)
    {
        for (int i = 0; i < beats && !tab.Reached; i++, tick += 2_000) Beat(null, tick, readConfig: config, readBar: tab.Open);
        return tick;
    }

    [Theory]
    [InlineData("k", false)]
    [InlineData("<", false)]
    [InlineData("!", false)]
    [InlineData("k!", false)]
    [InlineData("<!", false)]
    [InlineData("hello<<", false)]
    [InlineData("<<<<<!", false)]
    [InlineData("k", true)]
    [InlineData("<", true)]
    [InlineData("!", true)]
    [InlineData("k!", true)]
    [InlineData("<!", true)]
    [InlineData("hello<<", true)]
    [InlineData("<<<<<!", true)]
    public void WhateverHeDoesAtAnyStepThePageStillMoves(string act, bool title)
    {
        for (int at = 1; ; at++)
        {
            watcher = new(s => s);
            credits.Clear();
            var tab = new Tab { HasTitle = title };
            tab.Hands = n => { if (n == at) tab.Do(act); };
            var ini = Block();
            long tick = TabBeats(tab, () => { tab.Hands?.Invoke(++tab.Taps); return ini; }, Start, 8);
            string where = $"step {at}: text={tab.Text} writes={tab.Writes}";
            // Without the title a click between the last check and Enter still looks sent.
            if (!title && act == "!" && tab.EnterInPage) continue;
            Assert.True(tab.Reached, where);
            Assert.All(tab.Sent, s => Assert.StartsWith(Page[..^5], s));
            Assert.True(credits.Count <= 1, where);
            int writes = tab.Writes;
            bool acted = tab.Taps >= at;
            tab.Hands = null;
            tab.Reached = false;
            TabBeats(tab, () => ini, tick + 6_000, 8);     // the block page is left alone
            Assert.False(tab.Reached, where);
            Assert.Equal(writes, tab.Writes);
            if (!acted) { Assert.True(at > 20); return; }  // walked past the last step
        }
    }

    [Theory]
    [InlineData("k", "!")]
    [InlineData("k", "k")]
    [InlineData("<", "!")]
    [InlineData("<", "<")]
    [InlineData("k", "<")]
    [InlineData("k", "h!")]
    public void TwoSeparateActsAtAnyTwoStepsStillMoveThePage(string first, string second)
    {
        bool acted = true;
        for (int a = 1; acted; a++)
            for (int b = a + 1; ; b++)
            {
                watcher = new(s => s);
                credits.Clear();
                var tab = new Tab();
                tab.Hands = n => { if (n == a) tab.Do(first); if (n == b) tab.Do(second); };
                var ini = Block();
                TabBeats(tab, () => { tab.Hands(++tab.Taps); return ini; }, Start, 12);
                Assert.True(tab.Reached, $"steps {a},{b}: text={tab.Text} writes={tab.Writes}");
                Assert.True(credits.Count <= 1);
                acted = tab.Taps >= a;
                if (tab.Taps < b) break;
            }
    }

    // The two reported dead ends, with him clicking back into the page after every beat.
    [Theory]
    [InlineData("", "")]
    [InlineData("k", "")]
    [InlineData("", "k")]
    [InlineData("", "%2014%20m")]
    [InlineData("", "<")]
    [InlineData("<", "<")]
    public void TheReportedStrandingsMoveOnTheFirstBeat(string afterFocus, string afterWrite)
    {
        int writes = 0;
        browser.At = step =>
        {
            if (step == "foreground" && browser.Focused && browser.Writes.Count == 0 && afterFocus != "")
                browser.Text = afterFocus == "<" ? "" : afterFocus;
            if (step == "typed" && writes++ == 0) browser.Text = afterWrite == "<" ? Page[..^1] : Page + afterWrite;
        };
        Assert.True(Beat(Block()).Performed);
        Assert.Equal(Page, browser.Text);
        Assert.Equal(2, browser.Posts.Count);
        Assert.Equal(Home, Assert.Single(credits));
    }

    // An attempt that never got to write, because the rules could not be read just then.
    private void LeaveInBar(string text, Ini ini)
    {
        browser.At = step => { if (step == "focus") browser.Text = text; };
        Assert.False(Beat(ini, readConfig: () => browser.FocusCalls > 0 ? null : ini).Performed);
        Assert.Empty(browser.Writes);
        browser.At = null;
        browser.Focused = false;
    }

    [Theory]
    [InlineData("k", "k", true)]
    [InlineData("k", "kettle on?", true)]
    [InlineData("k", "K", false)]
    [InlineData("k", "my k", false)]
    [InlineData("k", "https://kayak.com/", false)]
    [InlineData("k", "kayak.com/flights", false)]   // a page, not more typing
    [InlineData("", "", true)]
    [InlineData("", "hello", false)]
    [InlineData("", "https://example.org/", false)]
    [InlineData("kayak.com", "kayak.com", true)]     // inline completion
    [InlineData("kayak.com", "kayak.com/flights", false)]
    public void OnlyTheTextLeftOrMoreTypingAfterItIsOurs(string left, string later, bool ours)
    {
        var ini = Block();
        LeaveInBar(left, ini);
        browser.Text = later;
        Assert.False(Beat(ini, Start + 4_000).Performed);
        Assert.Equal(1, browser.FocusCalls);
        Assert.Equal(ours, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(ours ? 1 : 0, browser.Writes.Count);
        Assert.Equal(ours ? 2 : 1, browser.FocusCalls);
        if (!ours) Assert.Equal(later, browser.Text);
    }

    [Fact]
    public void ALeftKeyIsDroppedWhenTheRuleEnds()
    {
        var ini = Block();
        LeaveInBar("k", ini);
        Assert.False(Beat(Block("other.example"), Start + 6_000).Performed);
        Assert.False(Beat(ini, Start + 12_000).Performed);
        Assert.Equal("k", browser.Text);
        Assert.Empty(browser.Writes);
    }

    [Fact]
    public void AKeyAsTheRuleEndsIsLeftAlone()
    {
        var ini = Block();
        var ended = Block();
        ended.SetKeyValue("Time", "HighWater", Stamp(60));
        browser.At = step => { if (step == "focus") browser.Text = "k"; };
        Assert.False(Beat(ini, readConfig: () => browser.FocusCalls > 0 ? ended : ini).Performed);
        browser.At = null;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal("k", browser.Text);
        Assert.Equal(1, browser.FocusCalls);
        Assert.Empty(browser.Writes);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(40, true)]
    [InlineData(int.MaxValue, false)]     // down to "file:///": too little to call ours
    public void BackspacesAfterAMissStillBelongToTheAttempt(int removed, bool ours)
    {
        var ini = Block();
        Miss(ini);
        browser.Text = Page[..Math.Max("file:///".Length - 1, Page.Length - Math.Min(removed, Page.Length))];
        Assert.Equal(ours, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(ours ? 2 : 1, browser.Writes.Count);
    }

    [Theory]
    [InlineData("kk", true)]
    [InlineData("what?", true)]
    [InlineData("so / or ok", true)]
    [InlineData("direct/inbox/", false)]
    [InlineData("p/abc?x=1", false)]
    public void AnAddressPastedOnTheAllowedSiteIsNotTheMissedOne(string suffix, bool ours)
    {
        const string target = "https://instagram.com/";
        var ini = Block("instagram.com/reels");
        browser.Text = "instagram.com/reels/42";
        Miss(ini);
        browser.Text = target + suffix;
        Assert.Equal(ours, Beat(ini, Start + 6_000).Performed);
        Assert.Equal(ours ? 2 : 1, browser.Writes.Count);
        if (!ours) Assert.Equal(target + suffix, browser.Text);
    }

    [Theory]
    [InlineData("hello", "(3) WhatsApp - Brave", true)]        // the same page, now with unread messages
    [InlineData("", "WhatsApp - Brave", true)]
    [InlineData("hello", "Example - Brave", false)]
    [InlineData("hello", "", false)]
    [InlineData("https://example.org/", "WhatsApp - Brave", false)]
    [InlineData("example.org/a", "WhatsApp - Brave", false)]
    [InlineData("C:/notes.txt", "WhatsApp - Brave", false)]
    public void TheUnchangedPageTitleShowsTheBlockedPageIsStillBehindTheBar(string text, string title, bool ours)
    {
        // Focus was taken and the pass ended there. Only later did his typing replace the address.
        var ini = Block();
        var tab = new Tab { Title = "(1) WhatsApp - Brave", Text = Home };
        Beat(null, Start, readConfig: () => tab.FocusCalls > 0 ? null : ini, readBar: tab.Open);
        Assert.Equal(1, tab.FocusCalls);
        Assert.Equal(0, tab.Writes);
        tab.Text = text;
        tab.Title = title;
        Beat(ini, Start + 6_000, readBar: tab.Open);
        Assert.Equal(ours, tab.Reached);
        Assert.Equal(ours ? 1 : 0, tab.Writes);
        Assert.Equal(ours ? 2 : 1, tab.FocusCalls);
    }

    [Fact]
    public void AnotherTabsAddressIsNeverRememberedAsWhatWasLeft()
    {
        var ini = Block();
        browser.At = step =>
        {
            if (step != "focused") return;
            browser.Focused = false;                  // a click on another tab
            browser.Text = "https://example.org/";
        };
        Assert.False(Beat(ini).Performed);
        browser.At = null;
        Assert.False(Beat(ini, Start + 6_000).Performed);
        Assert.Equal("https://example.org/", browser.Text);
        Assert.Empty(browser.Writes);
        browser.Text = Home;
        Assert.True(Beat(ini, Start + 12_000).Performed);
    }

    [Fact]
    public void AClickJustBeforeEnterIsNotCountedAsSent()
    {
        var ini = Block("", Host);
        var tab = new Tab();
        tab.BeforeEnter = tab.Click;
        Assert.False(Beat(ini, readBar: tab.Open).Performed);
        Assert.True(tab.EnterInPage);
        Assert.InRange(tab.Waited, 500, 550);
        Assert.Empty(credits);
        Assert.Empty(toasts);
        tab.BeforeEnter = null;
        Assert.True(Beat(ini, Start + 6_000, readBar: tab.Open).Performed);
        Assert.Equal(Page, Assert.Single(tab.Sent));
        Assert.Single(credits);
        Assert.Single(toasts);
    }

    [Theory]
    [InlineData("")]
    [InlineData("k")]
    public void ABrowserThatKeepsTheSchemeIsConfirmedByTheNewTitle(string gap)
    {
        var ini = Block();
        string title = "WhatsApp - Brave";
        browser.At = step =>
        {
            if (step == "down") browser.Text += gap;
            if (step == "wait" && browser.Waited >= 100) title = "blocked - Brave";
        };
        Watch.AddressBar Open() { var bar = browser.Open(); bar.Title = () => title; return bar; }
        Assert.True(Beat(ini, readBar: Open).Performed);
        Assert.False(Beat(ini, Start + 6_000, readBar: Open).Performed);
        Assert.Single(credits);
        Assert.Single(browser.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnUntouchedAttemptNeverDisplacesARealEdit(bool title)
    {
        var ini = Block(Host + "|instagram.com/reels");
        Miss(ini);
        browser.Text = "instagram.com/reels/42";
        browser.CanFocus = browser.Focused = false;
        Watch.AddressBar Open() { var bar = browser.Open(); if (title) bar.Title = () => "Instagram"; return bar; }
        Assert.False(Beat(ini, Start + 6_000, readBar: Open).Performed);
        browser.CanFocus = true;
        browser.Text = Page + "k";
        Assert.True(Beat(ini, Start + 12_000, readBar: Open).Performed);
        Assert.Equal(new[] { Page, Page }, browser.Writes);
        Assert.Equal(Home, Assert.Single(credits));
    }
}
