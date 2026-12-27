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

// MonkMode.Tests - typed web addresses in the arm door (26/12/2026).
//
// fixtures\typed-sites.json is shared with the arm script that writes the requests: both sides
// run every case, so the two can never drift. Same harness as ArmDoorTests: a GUID temp folder,
// an injected clock and an ARM ACTION that only records its arguments, so nothing is ever armed.

using System.Text;
using System.Text.Json;

namespace MonkMode.Tests;

public class ArmDoorTypedTests : IDisposable
{
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private const string End = "2026-12-26T21:00";
    private const string Id = "0123456789abcdef";
    private const string Apps = "WhatsApp.exe,WhatsApp.Root.exe";
    private const string BadCharacter = "a word holds a character outside a-z 0-9 : T . / _ @ -";
    private const string NotAnAddress = "not a web address";
    private const string Never = "an address that is never blocked";
    private const string WhatsAppAddress = "a WhatsApp address, use the name whatsapp";

    // The protected list, frozen HERE: the product's own copy is held to it below.
    private static readonly string[] Protected = (
        "whatsapp.com whatsapp.net wa.me " +
        "claude.ai claude.com anthropic.com " +
        "github.com githubusercontent.com githubassets.com " +
        "ac.uk gov.uk gradescope.com panopto.com panopto.eu turnitin.com turnitinuk.com " +
        "microsoft.com cloud.microsoft microsoftonline.com live.com office.com office365.com outlook.com " +
        "sharepoint.com onedrive.com msauth.net msftauth.net windows.net office.net skype.com " +
        "gmail.com googlemail.com mail.google.com accounts.google.com accounts.google.co.uk googleapis.com gstatic.com " +
        "apple.com cloudflare.com " +
        "local localhost lan home internal intranet corp arpa ts.net tailscale.com syncthing.net").Split(' ');

    // The seven names as they stood before typed addresses (9f095c8), frozen HERE.
    private static readonly (string Name, string Domains)[] OldTable =
    {
        ("snapchat", "snapchat.com,snap.com"),
        ("tiktok", "tiktok.com,vm.tiktok.com"),
        ("instagram", "instagram.com"),
        ("reddit", "reddit.com,old.reddit.com,new.reddit.com,sh.reddit.com,np.reddit.com,redd.it,i.redd.it"),
        ("x", "x.com,twitter.com"),
        ("youtube", "youtube.com,youtu.be"),
        ("whatsapp", ""),
    };

    private sealed record Case(string[] Words, string[] Args, string Reason);

    private static Case[] Shared(string list)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", "typed-sites.json")));
        static string[] Texts(JsonElement e, string name) => !e.TryGetProperty(name, out var a)
            ? Array.Empty<string>()
            : a.EnumerateArray().Select(w => w.GetString() == "END" ? End : w.GetString()!).ToArray();
        return doc.RootElement.GetProperty(list).EnumerateArray()
            .Select(e => new Case(Texts(e, "words"), Texts(e, "args"), e.TryGetProperty("reason", out var r) ? r.GetString()! : ""))
            .ToArray();
    }

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mm-armdoor-typed-" + Guid.NewGuid().ToString("N"));
    private readonly List<string[]> _arms = new();

    public ArmDoorTypedTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        Directory.CreateDirectory(Path.Combine(_root, "outbox"));
        File.WriteAllBytes(Path.Combine(_root, "door.lock"), Array.Empty<byte>());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>One request through the whole door: its result file (null when none) and its log, both fresh.</summary>
    private (string? Result, string Log) Answer(string line)
    {
        _arms.Clear();
        var result = Path.Combine(_root, "outbox", Id + ".txt");
        var log = Path.Combine(_root, "door.log");
        File.Delete(result);
        File.Delete(log);
        File.WriteAllBytes(Path.Combine(_root, "inbox", Id + ".req"), Encoding.ASCII.GetBytes(line + "\n"));
        Assert.Equal(0, MonkMode.ArmDoor.Run(new[] { "door" }, _root, () => Now, Uk, a => { _arms.Add(a); return 0; }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "inbox")));
        return (File.Exists(result) ? File.ReadAllText(result) : null, File.ReadAllText(log));
    }

    private string[] Armed(string words)
    {
        Assert.Equal($"armed {End}\n", Answer($"v1 {words} {End}").Result);
        return Assert.Single(_arms);
    }

    /// <summary>Refused, with nothing armed, and the result and the whole log are the fixed reason alone.</summary>
    private void Refused(string line, string reason)
    {
        var (result, log) = Answer(line);
        Assert.Equal($"refused {reason}\n", result);
        Assert.Equal($"2026-12-26T12:00:00Z {Id} refused {reason}\r\n", log);
        Assert.Empty(_arms);
    }

    private static string Flag(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i < 0 ? "" : args[i + 1];
    }

    private static string[] List(string[] args, string name) => Flag(args, name).Split(',', StringSplitOptions.RemoveEmptyEntries);

    private static string[] HostsWritten(IEnumerable<string> sites) => MonkMode.Blocker.BuildHostsEntries(sites)
        .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')[1]).ToArray();

    private static bool IsProtected(string host) => Protected.Any(e => host == e || host.EndsWith("." + e));

    private static bool IsWhatsApp(string host) => host.Contains("whatsapp") || host == "wa.me" || host.EndsWith(".wa.me");

    // ---- the shared cases ----

    [Fact]
    public void EverySharedAccept_ArmsExactlyItsLine()
    {
        var cases = Shared("accept");
        Assert.Equal(22, cases.Length);
        foreach (var c in cases)
        {
            Assert.Equal($"armed {End}\n", Answer("v1 " + string.Join(' ', c.Words)).Result);
            Assert.Equal(c.Args, Assert.Single(_arms));
        }
    }

    [Fact]
    public void EverySharedRefusal_ArmsNothing_WithItsReason_NeverQuoted()
    {
        var cases = Shared("refuse");
        Assert.Equal(83, cases.Length);
        foreach (var c in cases) Refused("v1 " + string.Join(' ', c.Words), c.Reason);
    }

    // ---- what an accepted case blocks ----

    [Fact]
    public void EveryHostAnAcceptedCaseWrites_IsOutsideTheProtectedList_AndNoWhatsAppHost()
    {
        int seen = 0;
        foreach (var c in Shared("accept"))
        {
            Armed(string.Join(' ', c.Words[..^1]));
            var sites = List(_arms[0], "--sites");
            var hosts = HostsWritten(sites);
            Assert.True(hosts.Length >= sites.Length);
            Assert.DoesNotContain(sites.Concat(hosts), h => IsProtected(h) || IsWhatsApp(h));
            seen += hosts.Length;
        }
        Assert.True(seen > 100, seen + " hosts");
    }

    [Fact]
    public void AnAcceptedPart_NeverMatchesAProtectedPage_WithTheSamePath()
    {
        foreach (var c in Shared("accept"))
        {
            Armed(string.Join(' ', c.Words[..^1]));
            foreach (var part in List(_arms[0], "--urls").Where(u => u != "web.whatsapp.com"))
            {
                Assert.True(mm_notify.UrlWatch.UrlMatchesPatterns("https://www." + part, new[] { part }), part);
                foreach (var e in Protected)
                    foreach (var url in new[] { "https://" + e, "https://portal." + e })
                        Assert.False(mm_notify.UrlWatch.UrlMatchesPatterns(url + part[part.IndexOf('/')..], new[] { part }), url + " " + part);
            }
        }
    }

    [Fact]
    public void BlocksOwnGates_TakeEveryAcceptedLine_AsItIs()
    {
        foreach (var c in Shared("accept"))
        {
            Armed(string.Join(' ', c.Words[..^1]));
            var args = _arms[0];
            string[] sites = List(args, "--sites"), apps = List(args, "--apps"), urls = List(args, "--urls");
            string packed = "", err = "";

            Assert.Empty(MonkMode.Program.UnknownOptions(args, MonkMode.Program.BlockOptionNames()));
            Assert.True(MonkMode.Blocker.TryBuildUrlPatterns(Flag(args, "--urls"), ref packed, ref err), err);
            Assert.Equal(string.Join("|", urls), packed);
            Assert.Equal("", MonkMode.Blocker.UrlGlobWarningLine(Flag(args, "--urls")));
            Assert.True(MonkMode.Blocker.TryRejectControlChars("site", sites, ref err), err);
            Assert.True(MonkMode.Blocker.TryRejectControlChars("app", apps, ref err), err);
            Assert.True(MonkMode.Program.TryRejectWhitespaceSites(sites, ref err), err);
            Assert.False(MonkMode.Blocker.HasNothingToBlock(sites.Length, apps.Length, packed != ""));
            // `block` keeps every site as it was typed: none is trimmed, cut or merged away.
            Assert.Equal(sites.Length, sites.Distinct().Count());
            Assert.Empty(sites.Except(HostsWritten(sites)));
        }
    }

    [Theory]
    [InlineData("quora.com")]       // one dot: `block` adds the four forms itself
    [InlineData("bbc.co.uk")]       // more dots: the door lists them
    [InlineData("en.wikipedia.org")]
    public void AWholeSite_IsBlockedWithItsFourMirrors_HoweverManyDots(string site)
    {
        Assert.Equal(new[] { "", "www.", "m.", "web.", "mobile." }.Select(p => p + site),
            HostsWritten(List(Armed(site), "--sites")));
    }

    [Fact]
    public void AWordThatLooksLikeAProgram_IsASite_NeverAnApp()
    {
        Assert.Equal(new[] { "block", "--sites", "chrome.exe", "--until", End }, Armed("chrome.exe"));
        Assert.Equal(new[] { "block", "--sites", "chrome.exe", "--apps", Apps, "--urls", "web.whatsapp.com", "--until", End },
            Armed("whatsapp chrome.exe"));
    }

    // ---- what can never be blocked ----

    [Fact]
    public void TheProtectedList_IsTheContracts()
    {
        Assert.Equal(Protected, MonkMode.ArmDoor.ProtectedHosts);
    }

    [Fact]
    public void EveryProtectedHost_AndAnythingUnderIt_IsRefused_AndABareTailOfIt_AsAPartOnly()
    {
        int seen = 0, whole = 0;
        foreach (var e in Protected)
        {
            // Every tail that is still a host of two labels: `hub.com` and `b.com` of `github.com`.
            var hosts = Enumerable.Range(0, e.Length).Select(i => e[i..])
                .Where(t => t[0] != '.' && t[0] != '-' && t.Contains('.'))
                .Append("a." + e).Append("a.b." + e);
            foreach (var host in hosts)
            {
                foreach (var word in new[] { host, host + "/x" })
                {
                    var p = MonkMode.ArmDoor.PlanRequestLine($"v1 {word} {End}", Now, Uk);
                    // `hub.com` whole is a site of its own; `google.com` is what mail.google.com sits under.
                    if (word == host && host != "co.uk" && !IsProtected(host) && !Protected.Any(x => x.EndsWith("." + host)))
                    {
                        Assert.True(p.Ok, word + ": " + p.Reason);
                        Assert.DoesNotContain(HostsWritten(p.Domains), h => IsProtected(h) || IsWhatsApp(h));
                        foreach (var x in Protected.SelectMany(x => new[] { x, "www." + x, "login." + x }))
                            Assert.False(mm_notify.UrlWatch.HostCoveredBySites(x, p.Domains), word + " covers " + x);
                        whole++;
                        continue;
                    }
                    Assert.False(p.Ok, word);
                    Assert.Contains(p.Reason, new[] { Never, WhatsAppAddress, "only the ending of an address" });
                    seen++;
                }
            }
        }
        Assert.True(seen > 300, seen + " addresses");
        Assert.True(whole > 150, whole + " whole sites");
    }

    [Theory]
    [InlineData("a-claude.ai")]
    [InlineData("notgithub.com/x")]
    [InlineData("github.com.example")]
    [InlineData("homes.example")]
    [InlineData("news.google.com/home")]
    public void AnAddressThatOnlyResemblesAProtectedOne_IsArmed(string address)
    {
        Armed(address);
    }

    [Theory]
    [InlineData("whatsapp.com")]
    [InlineData("whatsapp.com/")]
    [InlineData("whatsapp.com/x")]
    [InlineData("a.b.whatsapp.net")]
    [InlineData("mywhatsapp.example")]
    [InlineData("whatsapp-web.example/x")]
    [InlineData("whatsapp.example.org")]
    [InlineData("api.wa.me/x")]
    public void AWhatsAppAddress_InAnyShape_IsRefused_AloneAndBesideTheName(string address)
    {
        Refused($"v1 {address} {End}", WhatsAppAddress);
        Refused($"v1 whatsapp {address} {End}", WhatsAppAddress);
        Refused($"v1 quora.com {address} {End}", WhatsAppAddress);
    }

    [Theory]
    [InlineData("quora.com,b.example", BadCharacter)]
    [InlineData("quora.com/*", BadCharacter)]
    [InlineData("quora.com/a?b", BadCharacter)]
    [InlineData("quora.com/a#b", BadCharacter)]
    [InlineData("quora.com/%2e", BadCharacter)]
    [InlineData("quora.com/A", BadCharacter)]
    [InlineData("quora.com\tb.example", BadCharacter)]
    [InlineData("quora.com ", BadCharacter)]
    [InlineData(" quora.com", BadCharacter)]
    [InlineData("quora.com|b.example", BadCharacter)]
    [InlineData("quora.com;b.example", BadCharacter)]
    [InlineData("quora.com\\a", BadCharacter)]
    [InlineData("\"quora.com\"", BadCharacter)]
    [InlineData("quora.com:80", NotAnAddress)]
    [InlineData("quora.com/a:b", NotAnAddress)]
    [InlineData("quora.com/T", NotAnAddress)]
    [InlineData("quora.com/...", NotAnAddress)]
    [InlineData("xn--.xn--", NotAnAddress)]
    [InlineData("quora.xn--", NotAnAddress)]
    [InlineData("quora.c0m", NotAnAddress)]
    public void AnAddressWithAStrayCharacter_IsRefused(string words, string reason)
    {
        Refused($"v1 {words} {End}", reason);
    }

    // ---- requests without a typed address ----

    [Fact]
    public void All127SetsOfTheNames_ArmExactlyTheLineTheyArmedBefore()
    {
        int seen = 0;
        foreach (int bits in Enumerable.Range(1, 127))
        {
            var set = OldTable.Where((_, i) => (bits & (1 << i)) != 0).ToArray();
            var sites = string.Join(",", set.Where(t => t.Domains != "").Select(t => t.Domains));
            var expected = new List<string> { "block" };
            if (sites != "") expected.AddRange(new[] { "--sites", sites });
            if (set.Any(t => t.Name == "whatsapp")) expected.AddRange(new[] { "--apps", Apps, "--urls", "web.whatsapp.com" });
            expected.AddRange(new[] { "--until", End });

            foreach (var names in new[] { set.Select(t => t.Name), set.Select(t => t.Name).Reverse() })
            {
                var p = MonkMode.ArmDoor.PlanRequestLine($"v1 {string.Join(' ', names)} {End}", Now, Uk);
                Assert.True(p.Ok, p.Reason);
                Assert.Equal(expected, MonkMode.ArmDoor.BlockArgsFor(p));
                seen++;
            }
        }
        Assert.Equal(254, seen);
    }

    // ---- the limits, at their edges ----

    private const string SevenNames = "snapchat tiktok instagram reddit x youtube whatsapp";
    private const string EightSites = "b1.example b2.example b3.example b4.example b5.example b6.example b7.example b8.example";

    [Fact]
    public void SixteenWordsArm_SeventeenAreRefused()
    {
        Armed($"{SevenNames} {EightSites}");
        Refused($"v1 {SevenNames} {EightSites} b9.example {End}", "more than 16 words");
    }

    [Fact]
    public void EightAddressesArm_TheNinthIsRefused_AndAnAliasIsNotOne()
    {
        Armed(EightSites);
        Armed($"{EightSites} youtube.com twitter.com");
        Refused($"v1 {EightSites} b9.example {End}", "more than 8 addresses");
        Refused($"v1 {EightSites} youtube.com/shorts {End}", "more than 8 addresses");
    }

    [Fact]
    public void AHundredCharactersArm_AHundredAndOneAreRefused()
    {
        var part = "quora.com/" + new string('a', 90);
        string Site(int second) => new string('a', 63) + "." + new string('b', second) + ".example";
        var site = Site(28);
        Assert.Equal(100, part.Length);
        Assert.Equal(100, site.Length);

        Assert.Equal(part, Flag(Armed(part), "--urls"));
        Assert.Equal(site, List(Armed(site), "--sites")[0]);
        Refused($"v1 {part}a {End}", "an address longer than 100 characters");
        Refused($"v1 {Site(29)} {End}", "an address longer than 100 characters");
    }

    [Fact]
    public void ARequestOf1024Bytes_IsRead_OneOf1025_IsDeletedUnread()
    {
        string Line(int bytes) => "v1 " + new string('a', bytes - 4);

        Refused(Line(1024), "the last word is not an end YYYY-MM-DDTHH:MM");
        var (result, log) = Answer(Line(1025));
        Assert.Null(result);
        Assert.Contains("over 1024 bytes", log);
        Assert.Empty(_arms);
    }

    [Fact]
    public void TheLongestRequestTheLimitsAllow_FitsTheFile_AndBlocksOwnGates()
    {
        var parts = string.Join(' ', Enumerable.Range(1, 8).Select(i => $"b{i}.example/" + new string('a', 89)));
        Assert.All(parts.Split(' '), p => Assert.Equal(100, p.Length));

        var args = Armed($"{SevenNames} {parts}");

        string packed = "", err = "";
        Assert.True(MonkMode.Blocker.TryBuildUrlPatterns(Flag(args, "--urls"), ref packed, ref err), err);
        Assert.Equal(9, packed.Split('|').Length);
    }
}
