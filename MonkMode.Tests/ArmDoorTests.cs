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

// MonkMode.Tests - the arm door (15/12/2026, verified batch "arm door + block page", fix A).
//
// `monkmode door` reads requests from door\inbox and arms each valid one as exactly
// `block --sites <domains> --until <end>` (typed addresses are in ArmDoorTypedTests).
// Every test drives ArmDoor.Run against a GUID temp
// folder with the clock, the time zone and the ARM ACTION injected: the arm here only records
// the arguments it was handed, so nothing is ever armed, and no test touches hosts, the
// registry, the SCM or Program Files. Junctions are made with `mklink /J`, which needs no
// elevation; a file symlink is tried and, where the account may not create one, the same
// case is proved through the attribute seam (ClassifyEntry).

using System.Diagnostics;
using System.Text;

namespace MonkMode.Tests;

public class ArmDoorTests : IDisposable
{
    private static readonly TimeZoneInfo Uk = TimeZoneInfo.FindSystemTimeZoneById("GMT Standard Time");
    // 15/12/2026 12:00 UTC = 12:00 in London (GMT, no DST in December).
    private static readonly DateTime Now = new(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
    private const string End = "2026-12-15T21:00";
    private const string Id = "0123456789abcdef";

    private readonly string _base = Path.Combine(Path.GetTempPath(), "mm-armdoor-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _outside;
    private readonly List<string> _links = new();
    private readonly List<string[]> _arms = new();
    private Func<string[], int> _arm = _ => 0;

    public ArmDoorTests()
    {
        _root = Path.Combine(_base, "door");
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(Inbox);
        Directory.CreateDirectory(Outbox);
        Directory.CreateDirectory(_outside);
        // As install.ps1 leaves it. A lock the door creates itself is SYSTEM + Administrators
        // only, which this unelevated test account could not reopen on a second run.
        File.WriteAllBytes(LockPath, Array.Empty<byte>());
    }

    public void Dispose()
    {
        foreach (var l in _links)
        {
            try { if (Directory.Exists(l)) Directory.Delete(l, false); else File.Delete(l); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(_base, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Inbox => Path.Combine(_root, "inbox");
    private string Outbox => Path.Combine(_root, "outbox");
    private string LogPath => Path.Combine(_root, "door.log");
    private string LockPath => Path.Combine(_root, "door.lock");

    private int Door(DateTime? now = null, string[]? args = null, TimeZoneInfo? tz = null) =>
        MonkMode.ArmDoor.Run(args ?? new[] { "door" }, _root, () => now ?? Now, tz ?? Uk, a => { _arms.Add(a); return _arm(a); });

    private string Req(string id, string content, DateTime? written = null)
    {
        var path = Path.Combine(Inbox, id + ".req");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes(content));
        File.SetLastWriteTimeUtc(path, written ?? Now.AddMinutes(-1));
        return path;
    }

    private string? Result(string id)
    {
        var p = Path.Combine(Outbox, id + ".txt");
        return File.Exists(p) ? File.ReadAllText(p) : null;
    }

    private string LogText() => File.Exists(LogPath) ? File.ReadAllText(LogPath) : "";

    private static string[] Snapshot(string dir) =>
        Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal).ToArray();

    private bool MakeJunction(string link, string target)
    {
        var psi = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        _links.Add(link);
        return p.ExitCode == 0 && Directory.Exists(link);
    }

    // ---- the frozen table: monk-arm.js SITES, names, domains and order ----

    [Fact]
    public void Table_IsMonkArmJsTable_NamesDomainsAndOrder()
    {
        var expected = new (string Name, string[] Domains)[]
        {
            ("snapchat", new[] { "snapchat.com", "snap.com" }),
            ("tiktok", new[] { "tiktok.com", "vm.tiktok.com" }),
            ("instagram", new[] { "instagram.com" }),
            ("reddit", new[] { "reddit.com", "old.reddit.com", "new.reddit.com", "sh.reddit.com", "np.reddit.com", "redd.it", "i.redd.it" }),
            ("x", new[] { "x.com", "twitter.com" }),
            ("youtube", new[] { "youtube.com", "youtu.be" }),
            ("whatsapp", Array.Empty<string>()),
        };
        Assert.Equal(expected.Select(e => e.Name).ToArray(), MonkMode.ArmDoor.TableNames());
        foreach (var e in expected) Assert.Equal(e.Domains, MonkMode.ArmDoor.TableDomains(e.Name));
        Assert.Null(MonkMode.ArmDoor.TableDomains("whatsapp-web"));
    }

    // ---- the one line a request can reach ----

    [Fact]
    public void ValidRequest_ArmsExactlyTheFixedLine_InTableOrder()
    {
        var path = Req(Id, $"v1 youtube instagram reddit {End}\n");

        Assert.Equal(0, Door());

        var args = Assert.Single(_arms);
        Assert.Equal(new[] { "block", "--sites",
            "instagram.com,reddit.com,old.reddit.com,new.reddit.com,sh.reddit.com,np.reddit.com,redd.it,i.redd.it,youtube.com,youtu.be",
            "--until", End }, args);
        Assert.Equal($"armed {End}\n", Result(Id));
        Assert.False(File.Exists(path));
        Assert.Contains($"{Id} armed {End}", LogText());
    }

    [Fact]
    public void CrLfLineEnd_IsAccepted_AndAllSixNamesFit()
    {
        Req(Id, $"v1 x youtube snapchat reddit tiktok instagram {End}\r\n");

        Door();

        var args = Assert.Single(_arms);
        Assert.Equal("snapchat.com,snap.com,tiktok.com,vm.tiktok.com,instagram.com,reddit.com,old.reddit.com,new.reddit.com,sh.reddit.com,np.reddit.com,redd.it,i.redd.it,x.com,twitter.com,youtube.com,youtu.be", args[2]);
        Assert.Equal($"armed {End}\n", Result(Id));
    }

    [Theory]
    [InlineData("v1 --file " + End, "an unknown site name")]
    [InlineData("v1 instagram --apps " + End, "an unknown site name")]
    [InlineData("v1 instagram --for " + End, "an unknown site name")]
    [InlineData("v1 instagram --sites " + End, "an unknown site name")]
    [InlineData("v1 instagram C:\\Windows\\System32\\drivers\\etc\\hosts " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram ../../x " + End, "not a web address")]
    [InlineData("v1 \"instagram\" " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram;calc " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram " + End + " 2026-12-15T22:00", "a second end")]
    [InlineData("v1 whatsapp-web " + End, "an unknown site name")]
    [InlineData("v1 instagram instagram " + End, "a repeated site name")]
    [InlineData("v1 Instagram " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 INSTAGRAM " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram 2026-12-15T11:00", "the end is less than 2 minutes from now")]
    [InlineData("v1 instagram 2026-12-15T12:01", "the end is less than 2 minutes from now")]
    [InlineData("v1 instagram 2026-12-22T12:01", "the end is more than 7 days from now")]
    [InlineData("v1 instagram 2027-02-29T10:00", "the end is no real date and time")]
    [InlineData("v1 instagram 2026-12-15T25:00", "the end is no real date and time")]
    [InlineData("v1 instagram 2026-12-15 21:00", "the last word is not an end YYYY-MM-DDTHH:MM")]
    [InlineData("v2 instagram " + End, "not a v1 request")]
    [InlineData("instagram " + End, "not a v1 request")]
    [InlineData("v1  instagram " + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram\t" + End, "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1 instagram " + End + " ", "a word holds a character outside a-z 0-9 : T . / _ @ -")]
    [InlineData("v1", "no word was given")]
    [InlineData("v1 " + End, "no site name")]
    [InlineData("v1 snapchat tiktok instagram reddit x youtube whatsapp whatsapp " + End, "a repeated site name")]
    [InlineData("v1 x x x x x x x x x x x x x x x x " + End, "more than 16 words")]
    [InlineData("v1 instagram " + End + "\rv1 x " + End, "not one line")]
    public void HostileRequest_IsRefused_ArmsNothing(string line, string reason)
    {
        var path = Req(Id, line + "\n");

        Assert.Equal(0, Door());

        Assert.Empty(_arms);
        Assert.Equal($"refused {reason}\n", Result(Id));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TwoLines_AreRefused_NotArmedTwice()
    {
        Req(Id, $"v1 instagram {End}\nv1 x {End}\n");

        Door();

        Assert.Empty(_arms);
        Assert.Equal("refused not one line\n", Result(Id));
    }

    [Theory]
    [InlineData("2026-12-15T12:02")]   // exactly 2 minutes ahead
    [InlineData("2026-12-22T12:00")]   // exactly 7 days ahead
    public void EndOnTheBoundary_IsArmed(string end)
    {
        Req(Id, $"v1 instagram {end}\n");

        Door();

        Assert.Single(_arms);
        Assert.Equal($"armed {end}\n", Result(Id));
    }

    [Fact]
    public void ClockChangeGapTime_IsRefused_ButTheHourAfterArms()
    {
        // UK clocks go 01:00 -> 02:00 on 28/03/2027: 01:30 never happens there.
        var now = new DateTime(2027, 3, 27, 12, 0, 0, DateTimeKind.Utc);
        Req(Id, "v1 instagram 2027-03-28T01:30\n");
        Req("fedcba9876543210", "v1 instagram 2027-03-28T02:30\n");

        Door(now);

        Assert.Equal("refused the end is no real date and time\n", Result(Id));
        Assert.Equal("armed 2027-03-28T02:30\n", Result("fedcba9876543210"));
        Assert.Single(_arms);
    }

    // ---- the files the door will not read ----

    [Fact]
    public void NonAscii_IsDeleted_NoResult_NoArm()
    {
        var path = Path.Combine(Inbox, Id + ".req");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes($"v1 instagr\u00e4m {End}\n"));

        Door();

        Assert.False(File.Exists(path));
        Assert.Null(Result(Id));
        Assert.Empty(_arms);
        Assert.Contains("not ASCII", LogText());
    }

    [Fact]
    public void TenMegabytes_IsDeleted_NoResult_NoArm()
    {
        var path = Path.Combine(Inbox, Id + ".req");
        using (var fs = new FileStream(path, FileMode.CreateNew)) fs.SetLength(10L * 1024 * 1024);

        Door();

        Assert.False(File.Exists(path));
        Assert.Null(Result(Id));
        Assert.Empty(_arms);
        Assert.Contains("over 1024 bytes", LogText());
    }

    [Fact]
    public void ContentOver1024Bytes_IsOversize()
    {
        var line = "";
        Assert.Equal(MonkMode.ArmDoor.ContentKind.Oversize, MonkMode.ArmDoor.ClassifyContent(new byte[1025], ref line));
    }

    [Fact]
    public void EmptyFile_IsLeftWhileFresh_DeletedOnceOlderThanTenMinutes()
    {
        var path = Req(Id, "", Now.AddMinutes(-1));
        Door();
        Assert.True(File.Exists(path));
        Assert.Null(Result(Id));

        File.SetLastWriteTimeUtc(path, Now.AddMinutes(-11));
        Door();
        Assert.False(File.Exists(path));
        Assert.Null(Result(Id));
        Assert.Empty(_arms);
    }

    [Fact]
    public void UnterminatedRequest_IsLeftForTheNextRun_NotArmed()
    {
        var path = Req(Id, $"v1 instagram {End}", Now.AddMinutes(-1));

        Door();

        Assert.True(File.Exists(path));
        Assert.Empty(_arms);
        Assert.Null(Result(Id));
    }

    [Fact]
    public void UnterminatedRequest_WithAPlantedFutureTime_IsDeleted()
    {
        var path = Req(Id, $"v1 instagram {End}", Now.AddDays(1));

        Door();

        Assert.False(File.Exists(path));
        Assert.Empty(_arms);
    }

    [Theory]
    [InlineData("x.req")]
    [InlineData("0123456789abcdef.req")]
    public void EmptyDirectoryInTheInbox_IsDeleted_NoArm(string name)
    {
        var dir = Path.Combine(Inbox, name);
        Directory.CreateDirectory(dir);

        Door();

        Assert.False(Directory.Exists(dir));
        Assert.Empty(_arms);
        Assert.Contains("not a plain file", LogText());
    }

    [Fact]
    public void NonEmptyDirectoryInTheInbox_IsNeverRecursed()
    {
        var dir = Path.Combine(Inbox, Id + ".req");
        Directory.CreateDirectory(dir);
        var inner = Path.Combine(dir, "keep.txt");
        File.WriteAllText(inner, "keep");

        Door();

        Assert.True(File.Exists(inner));
        Assert.Empty(_arms);
    }

    [Fact]
    public void JunctionInTheInbox_IsRemovedAsTheLink_TargetUntouched()
    {
        var target = Path.Combine(_outside, "target");
        Directory.CreateDirectory(target);
        var keep = Path.Combine(target, "keep.txt");
        File.WriteAllText(keep, "keep");
        var request = Path.Combine(target, Id + ".req");
        File.WriteAllText(request, $"v1 instagram {End}\n");
        var link = Path.Combine(Inbox, Id + ".req");
        Assert.True(MakeJunction(link, target));

        Door();

        Assert.False(Directory.Exists(link));
        Assert.True(File.Exists(keep));
        Assert.True(File.Exists(request));
        Assert.Empty(_arms);
        Assert.Null(Result(Id));
    }

    [Fact]
    public void InboxThatIsItselfAJunction_IsNotUsed_NothingOutsideTouched()
    {
        Directory.Delete(Inbox);
        File.WriteAllText(Path.Combine(_outside, "notes.txt"), "keep");
        File.WriteAllText(Path.Combine(_outside, Id + ".req"), $"v1 instagram {End}\n");
        var before = Snapshot(_outside);
        Assert.True(MakeJunction(Inbox, _outside));

        Door();

        Assert.Equal(before, Snapshot(_outside));
        Assert.Empty(_arms);
        Assert.Contains("inbox is a link", LogText());
    }

    [Fact]
    public void FileSymlinkInTheInbox_IsRemovedAsTheLink_TargetUntouched()
    {
        var target = Path.Combine(_outside, "secret.txt");
        File.WriteAllText(target, $"v1 instagram {End}\n");
        var link = Path.Combine(Inbox, Id + ".req");
        try
        {
            File.CreateSymbolicLink(link, target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // This account may not create symbolic links (no SeCreateSymbolicLinkPrivilege, no
            // Developer Mode). The case is then proved on the attribute seam alone, below.
            Assert.Equal(MonkMode.ArmDoor.EntryKind.NotPlain,
                MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.ReparsePoint | FileAttributes.Archive, 30));
            return;
        }
        _links.Add(link);

        Door();

        Assert.False(File.Exists(link));
        Assert.Equal($"v1 instagram {End}\n", File.ReadAllText(target));
        Assert.Empty(_arms);
        Assert.Null(Result(Id));
    }

    [Fact]
    public void ClassifyEntry_ReparsePointsAndDirectoriesAreNeverPlain()
    {
        Assert.Equal(MonkMode.ArmDoor.EntryKind.NotPlain, MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.ReparsePoint, 10));
        Assert.Equal(MonkMode.ArmDoor.EntryKind.NotPlain, MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.Directory, 0));
        Assert.Equal(MonkMode.ArmDoor.EntryKind.NotPlain, MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.Directory | FileAttributes.ReparsePoint, 0));
        Assert.Equal(MonkMode.ArmDoor.EntryKind.Oversize, MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.Archive, 1025));
        Assert.Equal(MonkMode.ArmDoor.EntryKind.Request, MonkMode.ArmDoor.ClassifyEntry(Id + ".req", FileAttributes.Archive, 1024));
    }

    [Theory]
    [InlineData("0123456789ABCDEF.req")]
    [InlineData("0123456789abcde.req")]
    [InlineData("0123456789abcdef0.req")]
    [InlineData("0123456789abcdef.txt")]
    [InlineData("0123456789abcdef.req.txt")]
    [InlineData("0123456789abcdeg.req")]
    [InlineData("notes")]
    public void WrongName_IsDeleted_NotRead_NoArm(string name)
    {
        var path = Path.Combine(Inbox, name);
        File.WriteAllText(path, $"v1 instagram {End}\n");
        var before = Snapshot(_outside);

        Door();

        Assert.False(File.Exists(path));
        Assert.Empty(_arms);
        Assert.Empty(Directory.GetFiles(Outbox));
        Assert.Equal(before, Snapshot(_outside));
        Assert.Contains("wrong name", LogText());
    }

    // ---- ids, volume, and what the arm answers ----

    [Fact]
    public void IdAlreadyInTheOutbox_IsRefused_NotArmed()
    {
        File.WriteAllText(Path.Combine(Outbox, Id + ".txt"), "armed 2026-12-14T20:00\n");
        var path = Req(Id, $"v1 instagram {End}\n");

        Door();

        Assert.Empty(_arms);
        Assert.False(File.Exists(path));
        Assert.Equal("refused id already used\n", Result(Id));
    }

    [Fact]
    public void HundredRequests_AtMostFourPerRun_OldestFirst()
    {
        for (int i = 0; i < 100; i++)
        {
            var p = Req(i.ToString("x16"), $"v1 instagram {End}\n");
            // Names ascend while ages ascend too, so the oldest four are the LAST four names.
            File.SetCreationTimeUtc(p, Now.AddMinutes(-i));
        }

        Door();

        Assert.Equal(4, _arms.Count);
        for (int i = 96; i < 100; i++) Assert.Equal($"armed {End}\n", Result(i.ToString("x16")));
        Assert.Equal(96, Directory.GetFiles(Inbox).Length);
        Assert.Equal(4, Directory.GetFiles(Outbox).Length);
    }

    [Theory]
    [InlineData(3)]   // Blocker.ExitCapReached: all 8 slots in use; also DoBlock's schedule-armed refusal
    [InlineData(2)]   // Blocker.ExitArmFailed: a frozen config, or the service was writing
    [InlineData(4)]   // setup has not run
    public void ArmThatDoesNotArm_IsFailedWithItsExitCode(int code)
    {
        Assert.Equal(3, MonkMode.Blocker.ExitCapReached);
        _arm = _ => code;
        Req(Id, $"v1 instagram {End}\n");

        Door();

        Assert.Single(_arms);
        Assert.Equal($"failed {code}\n", Result(Id));
    }

    [Fact]
    public void ArmThatThrows_IsFailed_AndTheNextRequestStillRuns()
    {
        int calls = 0;
        _arm = _ => ++calls == 1 ? throw new InvalidOperationException("boom") : 0;
        File.SetCreationTimeUtc(Req(Id, $"v1 instagram {End}\n"), Now.AddMinutes(-5));
        File.SetCreationTimeUtc(Req("fedcba9876543210", $"v1 x {End}\n"), Now.AddMinutes(-4));

        Assert.Equal(0, Door());

        Assert.Equal("failed 2\n", Result(Id));
        Assert.Equal($"armed {End}\n", Result("fedcba9876543210"));
        Assert.DoesNotContain("boom", LogText());
    }

    [Fact]
    public void ArmOutput_TheUnlockCodeIncluded_ReachesNoLogResultFileOrConsole()
    {
        const string secret = "UNLOCK-7Q3X-9KD2";
        _arm = _ =>
        {
            Console.WriteLine("Emergency unlock code for block 1:");
            Console.WriteLine("    " + secret);
            Console.Error.WriteLine("Warning: " + secret);
            return 0;
        };
        Req(Id, $"v1 instagram {End}\n");
        var oldOut = Console.Out;
        var oldErr = Console.Error;
        var outCap = new StringWriter();
        var errCap = new StringWriter();
        Console.SetOut(outCap);
        Console.SetError(errCap);
        var givenOut = Console.Out;
        var givenErr = Console.Error;
        try
        {
            Door();
            // The console the door was given is handed back afterwards.
            Assert.Same(givenOut, Console.Out);
            Assert.Same(givenErr, Console.Error);
        }
        finally { Console.SetOut(oldOut); Console.SetError(oldErr); }

        Assert.Equal($"armed {End}\n", Result(Id));
        Assert.DoesNotContain(secret, outCap.ToString());
        Assert.DoesNotContain(secret, errCap.ToString());
        foreach (var f in Directory.GetFiles(_base, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(secret, File.ReadAllText(f));
    }

    // ---- the verb's own edges ----

    [Theory]
    [InlineData("x")]
    [InlineData("--sites")]
    [InlineData("")]
    public void DoorWithAnyArgument_ProcessesNothing(string extra)
    {
        var path = Req(Id, $"v1 instagram {End}\n");

        Assert.Equal(MonkMode.ArmDoor.ExitUsage, Door(args: new[] { "door", extra }));

        Assert.True(File.Exists(path));
        Assert.Empty(_arms);
        Assert.Empty(Directory.GetFiles(Outbox));
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public void ProgramMain_DoorWithAnArgument_IsUsageExit1()
    {
        Assert.Equal(1, MonkMode.Program.Main(new[] { "door", "--until" }));
    }

    [Fact]
    public void NoInbox_DoesNothing_Exit0()
    {
        Directory.Delete(Inbox);
        Directory.Delete(Outbox);
        File.Delete(LockPath);

        Assert.Equal(0, Door());

        Assert.Empty(Directory.GetFileSystemEntries(_root));
        Assert.Empty(_arms);
    }

    [Fact]
    public void AnotherDoorHoldingTheLock_MeansThisOneDoesNothing()
    {
        var path = Req(Id, $"v1 instagram {End}\n");
        using (new FileStream(LockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(0, Door());
        }

        Assert.True(File.Exists(path));
        Assert.Empty(_arms);
        // Another run holding the lock is the normal case, not worth a log line.
        Assert.DoesNotContain("door lock could not be taken", LogText());
    }

    [Fact]
    public void LockThatCannotBeTaken_ForAnotherReason_IsLogged_NothingDone()
    {
        File.Delete(LockPath);
        Directory.CreateDirectory(LockPath);
        var path = Req(Id, $"v1 instagram {End}\n");

        Assert.Equal(0, Door());

        Assert.True(File.Exists(path));
        Assert.Empty(_arms);
        Assert.Contains("door lock could not be taken", LogText());
    }

    [Fact]
    public void MissingLock_IsCreatedAdminOnly_NeverWithTheFoldersUsersRead()
    {
        File.Delete(LockPath);
        Req(Id, $"v1 instagram {End}\n");

        Door();

        Assert.Equal($"armed {End}\n", Result(Id));
        var acl = new FileInfo(LockPath).GetAccessControl();
        Assert.True(acl.AreAccessRulesProtected);
        var sids = acl.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier))
            .Cast<System.Security.AccessControl.FileSystemAccessRule>()
            .Select(r => r.IdentityReference.Value)
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "S-1-5-18", "S-1-5-32-544" }, sids);
    }

    [Fact]
    public void OutboxResultsOlderThanADay_AreDeleted_FreshOnesKept()
    {
        var old = Path.Combine(Outbox, "aaaaaaaaaaaaaaaa.txt");
        var fresh = Path.Combine(Outbox, "bbbbbbbbbbbbbbbb.txt");
        File.WriteAllText(old, "armed 2026-12-13T20:00\n");
        File.WriteAllText(fresh, "armed 2026-12-15T20:00\n");
        File.SetLastWriteTimeUtc(old, Now.AddDays(-2));
        File.SetLastWriteTimeUtc(fresh, Now.AddHours(-1));

        Door();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Log_IsSizeCapped()
    {
        File.WriteAllText(LogPath, new string('x', 300 * 1024));
        Req(Id, $"v1 instagram {End}\n");

        Door();

        Assert.True(new FileInfo(LogPath).Length < MonkMode.ArmDoor.LogCapBytes);
        Assert.Contains($"{Id} armed {End}", LogText());
    }

    // ---- the session-0 seam for Blocker.RegisterAndLaunchNotifier ----

    [Fact]
    public void Session0_LaunchesNoNotifier_EveryOtherSessionAsBefore()
    {
        Assert.False(MonkMode.ArmDoor.NotifierMayLaunchFromSession(0));
        Assert.True(MonkMode.ArmDoor.NotifierMayLaunchFromSession(1));
        Assert.True(MonkMode.ArmDoor.NotifierMayLaunchFromSession(2));
        // An unreadable session id keeps the launch exactly as it was.
        Assert.True(MonkMode.ArmDoor.NotifierMayLaunchFromSession(-1));
    }
}
