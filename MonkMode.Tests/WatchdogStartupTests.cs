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

using Guard = mm_guard.Program;
using Service = monkmode.Service1;

namespace MonkMode.Tests;

// No Service1 instance (its constructor starts the timer), processes or real sleeps.
public class WatchdogStartupTests
{
    private const string Mark = "2026-12-26 12:00:00";
    private const string Past = "2026-12-26 11:00:00";
    private const string Future = "2026-12-26 13:00:00";

    private static Guard.BlockState Live() => new() { UntilText = Future, HighWater = Mark, MacValid = true };
    private static Guard.BlockState Expired() => new() { UntilText = Past, HighWater = Mark, MacValid = true };

    private static void Active(ref bool ended) =>
        ended = Service.BlockEndedAtStart(false, () => Future, "", "", Mark, true, false);

    [Fact]
    public void DoorArm_QueuesOnceAfterProtection_LaunchesBothBeforeFirstTick()
    {
        var calls = new List<string>();
        var peer = new Service.GuardianLauncher(
            ms => calls.Add($"arm cleanup {ms}"),
            () => { calls.Add("count"); return 0; },
            exe => { calls.Add("exists " + Path.GetFileName(exe)); return true; },
            exe =>
            {
                calls.Add("spawn " + Path.GetFileName(exe));
                calls.AddRange(Run([Live, Expired]));
            });
        var work = new List<Action>();
        Service.RunStartSteps(
            (ref bool ended) =>
            {
                calls.Add("read");
                Active(ref ended);
            },
            () => calls.Add("protect"),
            job => { calls.Add("queue"); work.Add(job); }, peer);

        Assert.Equal(new[] { "read", "protect", "queue" }, calls);
        calls.Clear();
        Assert.Single(work)();
        Assert.Equal(new[] {
            "arm cleanup 2000", "count", "exists mm_guard.exe", "spawn mm_guard.exe",
            "read", "count", "exists mm_notify.exe", "launch mm_notify.exe", "sleep 10000", "read"
        }, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ValidExpiry_NoStartupWork_EvenIfTeardownReturnsOrThrows(bool throws)
    {
        var work = new List<Action>();
        var peer = new Service.GuardianLauncher(_ => { }, () => 0, _ => true, _ => { });
        Service.RunStartSteps(
            (ref bool ended) =>
            {
                ended = Service.BlockEndedAtStart(false, () => Past, "", "", Mark, true, false);
                if (throws) throw new IOException();
            }, () => { }, work.Add, peer);
        Assert.Empty(work);
    }

    [Fact]
    public void Guardian_ValidExpiry_ExitsOnlyAfterSleepAndReread()
    {
        Assert.Equal(new[] { "read", "sleep 10000", "read" }, Run([Expired, Expired]));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(0, false)]
    public void RunningOrMissing_NeitherPeerLaunches(int running, bool exists)
    {
        int spawns = 0;
        var peer = new Service.GuardianLauncher(_ => { }, () => running, _ => exists, _ => spawns++);
        Service.RunStartSteps(Active, () => { }, work => work(), peer);
        peer.OnTick(true);
        Assert.Equal(0, spawns);
        Assert.Equal(new[] { "read", "count", "exists mm_notify.exe", "sleep 10000", "read" },
                     Run([Live, Expired], running, exists));
    }

    [Fact]
    public void LateStartupWork_CannotOverrideAnExpiredTick()
    {
        int spawns = 0;
        var peer = new Service.GuardianLauncher(_ => { }, () => 0, _ => true, _ => spawns++);
        var work = new List<Action>();
        Service.RunStartSteps(Active, () => { }, work.Add, peer);
        peer.OnTick(false);
        Assert.Single(work)();
        Assert.Equal(0, spawns);
        peer.OnTick(true);
        Assert.Equal(1, spawns);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public void TickDuringStartupProbes_HasTheLastWord(bool held, int expected)
    {
        int spawns = 0;
        bool first = true;
        Service.GuardianLauncher peer = null!;
        peer = new Service.GuardianLauncher(_ => { }, () => 0, _ =>
        {
            if (first)
            {
                first = false;
                peer.OnTick(held);
            }
            return true;
        }, _ => spawns++);

        Service.RunStartSteps(Active, () => { }, work => work(), peer);
        Assert.Equal(expected, spawns);
    }

    [Fact]
    public void TickDuringSpawn_DoesNotLaunchASecondGuardian()
    {
        int spawns = 0;
        int running = 0;
        Service.GuardianLauncher peer = null!;
        peer = new Service.GuardianLauncher(_ => { }, () => running, _ => true, _ =>
        {
            if (++spawns == 1) peer.OnTick(true);
            running = 1;
        });
        Service.RunStartSteps(Active, () => { }, work => work(), peer);
        peer.OnTick(true);
        Assert.Equal(1, spawns);
        running = 0;
        peer.OnTick(true);
        Assert.Equal(2, spawns);
    }

    [Theory]
    [InlineData("queue")]
    [InlineData("count")]
    [InlineData("exists")]
    [InlineData("spawn")]
    public void StartupFailure_DoesNotEscapeOrPreventTickRetry(string failure)
    {
        var calls = new List<string>();
        void Step(string step)
        {
            calls.Add(step);
            if (step == failure) throw new IOException();
        }
        var peer = new Service.GuardianLauncher(
            _ => Step("arm"),
            () => { Step("count"); return 0; },
            _ => { Step("exists"); return true; },
            _ => Step("spawn"));
        var pending = new List<Action>();
        Service.RunStartSteps(Active, () => Step("protect"), work => { Step("queue"); pending.Add(work); }, peer);
        if (failure != "queue") Assert.Single(pending)();
        Assert.Equal("protect", calls.First());
        Assert.Equal(failure, calls.Last());

        calls.Clear();
        failure = "";
        peer.OnTick(true);
        Assert.Equal(new[] { "count", "exists", "spawn" }, calls);
    }

    [Fact]
    public void UnreadableStartupAndFailedArmProbe_StillProtectAndLaunch()
    {
        var calls = new List<string>();
        var peer = new Service.GuardianLauncher(
            _ => { calls.Add("arm"); throw new IOException(); },
            () => 0, _ => true, _ => calls.Add("spawn"));
        Service.RunStartSteps((ref bool ended) => throw new IOException(),
            () => calls.Add("protect"), work => work(), peer);
        Assert.Equal(new[] { "protect", "arm", "spawn" }, calls);
    }

    [Fact]
    public void LiveGuardian_LaunchesBeforeSleep_ServiceOnlyOnNormalTick()
    {
        Assert.Equal(new[] {
            "read", "count", "exists mm_notify.exe", "launch mm_notify.exe",
            "sleep 10000", "read", "service", "count", "exists mm_notify.exe",
            "sleep 10000", "read"
        }, Run([Live, Live, Expired]));
    }

    [Fact]
    public void InactiveEarlyRead_StillRunsNormalLoop()
    {
        Assert.Equal(new[] {
            "read", "sleep 10000", "read", "service", "count", "exists mm_notify.exe", "launch mm_notify.exe",
            "sleep 10000", "read"
        }, Run([Expired, Live, Expired]));
    }

    [Theory]
    [InlineData(Past, Mark, false)]
    [InlineData("", "", false)]
    [InlineData("unreadable", Mark, true)]
    [InlineData(Past, "unreadable", true)]
    public void InvalidMacOrUnreadableState_BothPeersKeepEnforcing(string until, string highWater, bool macValid)
    {
        int spawns = 0;
        var peer = new Service.GuardianLauncher(_ => { }, () => 0, _ => true, _ => spawns++);
        Service.RunStartSteps((ref bool ended) => ended = Service.BlockEndedAtStart(false, () => until, "", "", highWater, macValid, false),
            () => { }, work => work(), peer);
        Assert.Equal(1, spawns);
        Guard.BlockState Held() => new() { UntilText = until, HighWater = highWater, MacValid = macValid };
        Assert.Equal(new[] {
            "read", "count", "exists mm_notify.exe", "launch mm_notify.exe",
            "sleep 10000", "read", "service", "count", "exists mm_notify.exe",
            "sleep 10000", "read"
        }, Run([Held, Held, Expired]));
    }

    [Fact]
    public void SlotAlone_HoldsPastResidualExpiry()
    {
        var slot = new Service.SlotState { UntilText = Future };
        var held = Service.AnyBlockHeld([slot], new DateTime(2026, 12, 26, 12, 0, 0), 0, true, Mark);
        bool decrypted = false;
        int spawns = 0;
        var peer = new Service.GuardianLauncher(_ => { }, () => 0, _ => true, _ => spawns++);
        Service.RunStartSteps(
            (ref bool ended) => ended = Service.BlockEndedAtStart(held, () => { decrypted = true; return Past; },
                "", "", Mark, true, false), () => { }, work => work(), peer);
        Assert.False(decrypted);
        Assert.Equal(1, spawns);

        Guard.BlockState Slot() => Expired() with { RawFloorHeld = true };
        Assert.Equal(new[] { "read", "count", "exists mm_notify.exe", "launch mm_notify.exe", "sleep 10000", "read" },
                     Run([Slot, Expired]));
    }

    [Fact]
    public void StartupKeepsZeroGrace_GuardianKeepsFiveSeconds()
    {
        const string near = "2026-12-26 12:00:04";
        Assert.False(Service.BlockEndedAtStart(false, () => near, "", "", Mark, true, false));
        Guard.BlockState Near() => Live() with { UntilText = near };
        Assert.Equal(new[] { "read", "sleep 10000", "read" }, Run([Near, Near]));
    }

    [Fact]
    public void UnlockedResidual_StillHonoursAnOpenWindowAndGuardHolds()
    {
        var unlocked = Live() with { UnlockedAt = Past };
        Assert.True(Service.BlockEndedAtStart(false, () => Future, Past, "", Mark, true, false));
        Assert.False(Service.BlockEndedAtStart(false, () => Future, Past, Future, Mark, true, false));
        Assert.Equal(new[] { "read", "sleep 10000", "read" }, Run([() => unlocked, () => unlocked]));
        foreach (var held in new[] {
            unlocked with { ScheduleActiveUntil = Future },
            unlocked with { GuardHoldUntil = Future },
            unlocked with { GuardArmedCount = "1" }
        })
        {
            Assert.Equal(new[] { "read", "count", "exists mm_notify.exe", "launch mm_notify.exe", "sleep 10000", "read" },
                         Run([() => held, () => unlocked]));
        }
    }

    [Theory]
    [InlineData("count")]
    [InlineData("exists mm_notify.exe")]
    [InlineData("launch mm_notify.exe")]
    public void GuardianReadAndNotifierFailures_StillReachNormalTick(string failure)
    {
        string[] firstPass = ["read", "count", "exists mm_notify.exe", "launch mm_notify.exe"];
        var expected = firstPass.Take(Array.IndexOf(firstPass, failure) + 1).Concat(new[] {
            "sleep 10000", "read", "service", "count", "exists mm_notify.exe", "launch mm_notify.exe",
            "sleep 10000", "read"
        });
        Assert.Equal(expected, Run([() => throw new IOException(), Live, Expired], failOnce: failure));
    }

    private static List<string> Run(Func<Guard.BlockState>[] reads, int running = 0, bool exists = true,
                                    string? failOnce = null)
    {
        var calls = new List<string>();
        int index = 0;
        void Step(string name)
        {
            calls.Add(name);
            if (name != failOnce) return;
            failOnce = null;
            throw new IOException();
        }
        Guard.RunWatchdog(
            () => { calls.Add("read"); return reads[index++](); },
            ms => { Assert.True(index < reads.Length); calls.Add($"sleep {ms}"); },
            active => { Assert.True(active); calls.Add("service"); },
            () => { Step("count"); return running; },
            exe => { Step("exists " + Path.GetFileName(exe)); return exists; },
            exe => { Step("launch " + Path.GetFileName(exe)); running++; });
        return calls;
    }
}
