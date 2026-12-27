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

// MonkMode.Tests - the `whatsapp` name in the arm door (25/12/2026).
//
// It is the seventh name and the only one that is no site: it adds two constant flags and no
// domain, because a WhatsApp host in --sites cuts the WhatsApp bridge off (row 1940). Same
// harness as ArmDoorTests: a GUID temp folder, an injected clock and an ARM ACTION that only
// records its arguments, so nothing is ever armed.

using System.Text;

namespace MonkMode.Tests;

public class ArmDoorWhatsAppTests : IDisposable
{
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    private static readonly DateTime Now = new(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
    private const string End = "2026-12-25T21:00";
    private const string Id = "0123456789abcdef";
    private const string Apps = "WhatsApp.exe,WhatsApp.Root.exe";
    private const string Urls = "web.whatsapp.com";

    // The six-name table as it stood before `whatsapp` (4740f50), frozen HERE and never read
    // from the product: it is what "the old requests arm exactly the same block" is held to.
    private static readonly (string Name, string Domains)[] OldTable =
    {
        ("snapchat", "snapchat.com,snap.com"),
        ("tiktok", "tiktok.com,vm.tiktok.com"),
        ("instagram", "instagram.com"),
        ("reddit", "reddit.com,old.reddit.com,new.reddit.com,sh.reddit.com,np.reddit.com,redd.it,i.redd.it"),
        ("x", "x.com,twitter.com"),
        ("youtube", "youtube.com,youtu.be"),
    };

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mm-armdoor-wa-" + Guid.NewGuid().ToString("N"));
    private readonly List<string[]> _arms = new();

    public ArmDoorWhatsAppTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        Directory.CreateDirectory(Path.Combine(_root, "outbox"));
        File.WriteAllBytes(Path.Combine(_root, "door.lock"), Array.Empty<byte>());
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Drop one request, run the door once, return the result line.</summary>
    private string Answer(string line)
    {
        File.WriteAllBytes(Path.Combine(_root, "inbox", Id + ".req"), Encoding.ASCII.GetBytes(line + "\n"));
        Assert.Equal(0, MonkMode.ArmDoor.Run(new[] { "door" }, _root, () => Now, Uk, a => { _arms.Add(a); return 0; }));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "inbox")));
        return File.ReadAllText(Path.Combine(_root, "outbox", Id + ".txt"));
    }

    private static string[] ArgsFor(IEnumerable<string> names)
    {
        var p = MonkMode.ArmDoor.PlanRequestLine($"v1 {string.Join(' ', names)} {End}", Now, Uk);
        Assert.True(p.Ok, p.Reason);
        return MonkMode.ArmDoor.BlockArgsFor(p);
    }

    /// <summary>Every non-empty set of the six old names, as indexes into OldTable.</summary>
    private static IEnumerable<(string Name, string Domains)[]> OldSets() =>
        Enumerable.Range(1, 63).Select(bits => OldTable.Where((_, i) => (bits & (1 << i)) != 0).ToArray());

    // ---- the three shapes of line ----

    [Fact]
    public void WhatsAppAlone_ArmsTheAppAndThePage_WithNoSitesFlag()
    {
        Assert.Equal($"armed {End}\n", Answer($"v1 whatsapp {End}"));

        Assert.Equal(new[] { "block", "--apps", Apps, "--urls", Urls, "--until", End }, Assert.Single(_arms));
    }

    [Theory]
    [InlineData("instagram whatsapp")]
    [InlineData("whatsapp instagram")]   // table order, whatever the request's order
    public void WhatsAppWithASite_IsOneArm_WithOneEnd(string names)
    {
        Assert.Equal($"armed {End}\n", Answer($"v1 {names} {End}"));

        Assert.Equal(new[] { "block", "--sites", "instagram.com", "--apps", Apps, "--urls", Urls, "--until", End }, Assert.Single(_arms));
    }

    [Fact]
    public void AllSevenNames_EightWords_PlanAndArm()
    {
        Assert.Equal($"armed {End}\n", Answer($"v1 whatsapp youtube x reddit instagram tiktok snapchat {End}"));

        Assert.Equal(new[] { "block", "--sites", string.Join(",", OldTable.Select(t => t.Domains)),
            "--apps", Apps, "--urls", Urls, "--until", End }, Assert.Single(_arms));
    }

    // ---- every set of names ----

    [Fact]
    public void All63SetsOfTheOldNames_ArmExactlyTheLineTheyArmedBefore()
    {
        int seen = 0;
        foreach (var set in OldSets())
        {
            Assert.Equal(new[] { "block", "--sites", string.Join(",", set.Select(t => t.Domains)), "--until", End },
                ArgsFor(set.Select(t => t.Name)));
            seen++;
        }
        Assert.Equal(63, seen);
    }

    [Fact]
    public void All127Sets_NeverPutAWhatsAppHostInSites_NorAnEmptySites()
    {
        var sets = OldSets().Select(s => s.Select(t => t.Name).ToArray())
            .SelectMany(s => new[] { s, s.Append("whatsapp").ToArray() })
            .Append(new[] { "whatsapp" }).ToArray();
        Assert.Equal(127, sets.Select(s => string.Join(' ', s)).Distinct().Count());

        foreach (var names in sets)
        {
            var args = ArgsFor(names);
            bool whatsApp = names.Contains("whatsapp");
            bool sites = names.Length > (whatsApp ? 1 : 0);

            Assert.Equal(sites ? 1 : 0, args.Count(a => a == "--sites"));
            Assert.Equal(whatsApp ? 1 : 0, args.Count(a => a == "--apps"));
            Assert.Equal(whatsApp ? 1 : 0, args.Count(a => a == "--urls"));
            Assert.Equal(new[] { "--until", End }, args[^2..]);
            if (!sites) continue;

            var domains = args[2].Split(',');
            // As typed, and as `block` expands them into hosts lines (www./m./web./mobile.).
            var hosts = MonkMode.Blocker.BuildHostsEntries(domains)
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')[1]).ToArray();
            Assert.True(hosts.Length >= domains.Length);
            Assert.DoesNotContain(domains.Concat(hosts), h => h.Contains("whatsapp", StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---- hostile requests ----

    [Theory]
    [InlineData("whatsapp whatsapp " + End, "a repeated site name")]
    [InlineData("whatsapp instagram whatsapp " + End, "a repeated site name")]
    [InlineData("whatsapp --apps " + End, "an unknown site name")]
    [InlineData("whatsapp --urls " + End, "an unknown site name")]
    [InlineData("whatsapp --sites " + End, "an unknown site name")]
    [InlineData("whatsapp c:x " + End, "an unknown site name")]
    [InlineData("whatsapp C:\\x " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("whatsapp web.whatsapp.com " + End, "a WhatsApp address, use the name whatsapp")]
    [InlineData("whatsapp whatsapp.net " + End, "a WhatsApp address, use the name whatsapp")]
    [InlineData("whatsapp,chrome " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("whatsapp.exe " + End, "a WhatsApp address, use the name whatsapp")]
    [InlineData("WhatsApp " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("whatsapp-web " + End, "an unknown site name")]
    [InlineData("whatsapp-bridge " + End, "an unknown site name")]
    [InlineData("snapchat tiktok instagram reddit x youtube whatsapp whatsapp " + End, "a repeated site name")]
    [InlineData("snapchat tiktok instagram reddit x youtube youtube " + End, "a repeated site name")]
    [InlineData("whatsapp", "the last word is not an end YYYY-MM-DDTHH:MM")]
    [InlineData(End + " whatsapp", "the last word is not an end YYYY-MM-DDTHH:MM")]
    [InlineData("whatsapp " + End + " " + End, "a second end")]
    [InlineData("whatsapp 2026-12-25T12:01", "the end is less than 2 minutes from now")]
    [InlineData("whatsapp 2027-01-01T12:01", "the end is more than 7 days from now")]
    public void HostileWhatsAppRequest_IsRefused_ArmsNothing_NeverQuoted(string words, string reason)
    {
        Assert.Equal($"refused {reason}\n", Answer("v1 " + words));

        Assert.Empty(_arms);
        // The whole log is the id and the fixed reason, which may itself say "use the name whatsapp".
        Assert.Equal($"2026-12-25T12:00:00Z {Id} refused {reason}\r\n", File.ReadAllText(Path.Combine(_root, "door.log")));
    }

    // ---- what `block` and the enforcers make of the two constants ----

    [Fact]
    public void BlocksOwnGates_TakeTheWhatsAppOnlyLine_AsItIs()
    {
        var args = ArgsFor(new[] { "whatsapp" });
        var urls = args[Array.IndexOf(args, "--urls") + 1];

        Assert.Empty(MonkMode.Program.UnknownOptions(args, MonkMode.Program.BlockOptionNames()));
        string packed = "", err = "";
        Assert.True(MonkMode.Blocker.TryBuildUrlPatterns(urls, ref packed, ref err), err);
        Assert.Equal(Urls, packed);
        Assert.Equal("", MonkMode.Blocker.UrlGlobWarningLine(urls));
        Assert.False(MonkMode.Blocker.HasNothingToBlock(0, 2, true));
    }

    [Theory]
    [InlineData("WhatsApp", true)]
    [InlineData("WhatsApp.Root", true)]
    [InlineData("whatsapp-bridge", false)]
    [InlineData("chrome", false)]
    public void TheKillList_ClosesBothDesktopBuilds_NeverTheBridge(string processName, bool expected)
    {
        var args = ArgsFor(new[] { "whatsapp" });
        // As `block` stores it (Blocker.PackApps): the comma list, ";" between and after.
        var killList = string.Join(";", args[Array.IndexOf(args, "--apps") + 1].Split(',')) + ";";

        Assert.Equal("WhatsApp.exe;WhatsApp.Root.exe;", killList);
        Assert.Equal(expected, monkmode.Service1.ProcessNameInKillList(killList, processName));
        Assert.Equal(expected, mm_notify.Form1.ProcessNameInKillList(killList, processName));
    }
}
