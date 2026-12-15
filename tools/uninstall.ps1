# Copyright (C) 2026 Samrath Singh
#
# This file is part of MonkMode, a fork of Cold Turkey.
# Source: https://github.com/samrathsingh302/monkmode
#
# This program is free software: you can redistribute it and/or modify
# it under the terms of the GNU General Public License as published by
# the Free Software Foundation, either version 3 of the License, or
# (at your option) any later version.
#
# This program is distributed in the hope that it will be useful,
# but WITHOUT ANY WARRANTY; without even the implied warranty of
# MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
# GNU General Public License for more details.
#
# You should have received a copy of the GNU General Public License
# along with this program.  If not, see <https://www.gnu.org/licenses/>.

# MonkMode file uninstaller (slice H2). The sibling of tools\install.ps1: it removes
# the four executables from C:\Program Files\MonkMode\, the machine PATH entry, and the
# current user's notifier autorun. It is deliberately WEAKER than the R1 exits, NOT an
# alternative to them.
#
# THE ONE RULE: this uninstaller is NOT an escape hatch. If a block is enforcing it
# REFUSES and routes you to the intended exits (wait for the timer /
# the partner code) - see docs\USER-GUIDE.md section 6. It NEVER calls
# the partner code), NEVER stops or deletes a RUNNING service, and NEVER
# edits the hosts file. To remove MonkMode DURING an active block, use the documented
# LEDGER 319 (30/08/2026): the escape hatch 'monkmode unblock --force' is GONE, so
# this uninstaller's refusal is now the only gate there is - there is nothing to
# route a still-blocked user to except the timer or the code. Let the block end FIRST, then
# run this uninstaller on the resulting idle machine.
#
# DETECTION IS FAIL-CLOSED. The script proceeds ONLY when it can positively establish
# that nothing is enforcing. Any ambiguity refuses with diagnosis pointers. It reads
# three independent signals, grounded in docs\RUNBOOK.md section 2:
#   1. Service state (Get-Service MONKMODE). RUNNING = a block is active, a schedule
#      window is open, or the service heartbeat is alive => REFUSE. STOPPED-but-present
#      is the genuinely-expired idle leftover (RUNBOOK 2.1: at a real expiry the service
#      strips hosts and stops itself but its registration stays installed) => removable.
#      Absent => nothing is enforced by the service.
#   2. Hosts marker block '#### MonkMode Entries ####' (RUNBOOK 2.3). Present => sites are
#      being sinkholed (or a stuck/orphaned block outlived a dead service) => REFUSE. At a
#      genuine expiry this marker is already gone, so the idle leftover passes this signal.
#   3. Schedule spec in monkmode_settings.ini ([Schedule] Spec, stored plaintext -
#      MonkMode\Blocker.vb:740). A configured recurring schedule normally keeps the service
#      RUNNING (Blocker.vb:77), so signal 1 usually catches it; this is the belt-and-braces
#      for a lingering spec whose service is down. REFUSE by default so a scheduled re-arm
#      is never silently orphaned; pass -IgnoreSchedule to remove anyway (the recurring
#      schedule is then abandoned - clear it first with 'monkmode schedule --clear').
#
# WHAT IT REMOVES when clear to proceed (idle machine):
#   - The MONKMODE service registration IF it is present and STOPPED ('sc delete' on a
#     stopped service only - the idle-leftover case, RUNBOOK 3.1). A running service is
#     never touched (signal 1 would have refused).
#   - The arm door (15/12/2026): the MonkMode-ArmDoor scheduled task, then the door\ folder
#     (inbox, outbox, log) - all but door.lock, which stays held until monkmode.exe is gone
#     (step 7a). Removed link-safe: a junction or link inside it is deleted as the link,
#     never followed.
#   - The install dir (C:\Program Files\MonkMode by default, or -InstallDir).
#   - The MonkMode entry on the MACHINE PATH (idempotent, same normaliser as install.ps1).
#   - The CURRENT user's notifier autorun (HKCU Run value 'MonkMode_notify',
#     MonkMode\Blocker.vb:84). PER-USER LIMITATION: this only clears the account that runs
#     the uninstaller; if the block was armed under a different Windows account, that
#     account keeps its own stale Run value (the same B9 per-user boundary the notifier has).
#
# DATA, KEPT BY DEFAULT (honest no-data-loss default). By default your account data
# SURVIVES so a reinstall keeps it - mirroring what the service's own genuine-expiry teardown leaves
# behind (docs\RUNBOOK.md 3.3): monkmode_setup.ini (partner + defaults), monkmode_stats
# (block history), and monkmode_settings.ini(.bak) (stale enforcement config, overwritten
# by the next block). These are preserved in the install dir and the dir is kept. Pass
# -PurgeData to delete them too and remove the dir entirely - a truly clean slate.
#
# F6 (14/08/2026) - THE SNAPSHOTS ARE DATA TOO, and used to be deleted here as
# "transient". monkmode_doh.snapshot is not MonkMode's own state: it is a record of
# YOUR browser DNS-over-HTTPS policy from before MonkMode ever touched it. MonkMode
# forces that policy off while a block runs, and this file is the ONLY thing that can
# put your real setting back (RemoveDohPolicy deliberately does NOTHING without it,
# rather than delete a value it cannot prove it created). Delete it and the user is
# left with DoH force-disabled in every browser by machine policy, permanently, with
# no record of what it was - which is exactly the state the 13/08 estate bug-hunt
# found on this machine. An uninstall must never be the step that makes that
# unrecoverable. monkmode_hosts.block is kept alongside it for consistency with the
# config that is also preserved (the service reconciles it back to config truth on
# every tick, so a stale entry cannot outlive one tick of the next block).
#
# SELF-PROTECTION. Refuses to delete a dir that looks like a source/working tree rather
# than an installed copy: refuses if -InstallDir contains a .git folder or MonkMode.sln,
# or if it resolves inside this repo (so pointing it at the repo or its dist\ is refused).
#
# Usage (from an ELEVATED PowerShell prompt):
#   powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1
#   powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1 -PurgeData
#   powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1 -InstallDir "D:\Apps\MonkMode"
#   powershell -ExecutionPolicy Bypass -File tools\uninstall.ps1 -IgnoreSchedule

param(
    # The install dir to remove. Defaults to the same Program Files folder install.ps1 uses.
    [string]$InstallDir = 'C:\Program Files\MonkMode',

    # Also delete the account/history data (monkmode_setup.ini, monkmode_stats,
    # monkmode_settings.ini[.bak]) AND the snapshots (monkmode_doh.snapshot,
    # monkmode_hosts.block), then remove the dir entirely. Default = keep data.
    # Note that purging monkmode_doh.snapshot discards the record of your
    # pre-MonkMode browser DNS-over-HTTPS policy - see the header.
    [switch]$PurgeData,

    # Proceed even when a recurring schedule spec lingers in the config (it will be
    # orphaned). Without this, a lingering schedule spec refuses. Never overrides an
    # ACTIVE block or an open window - those are gated by the service-state signal.
    [switch]$IgnoreSchedule
)

$ErrorActionPreference = 'Stop'

$serviceName = 'MONKMODE'
$hostsPath   = Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'
$hostsMarker = '#### MonkMode Entries ####'
$runValue    = 'MonkMode_notify'
$runKey      = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Run'

# The account/history data files (all in the install dir, next to the exes - RUNBOOK 2.7).
# Kept by default; removed only with -PurgeData. Same set tools\build-dist.ps1 preserves
# across a rebuild and tools\install.ps1 refuses to copy out of a payload (F72) - the three
# lists are the one answer to "what in this folder is not a build artefact", so keep them
# together.
$dataFiles = @(
    'monkmode_settings.ini',
    'monkmode_settings.ini.bak',
    'monkmode_setup.ini',
    'monkmode_stats',
    'monkmode_doh.snapshot',    # F6: the USER's pre-MonkMode browser DoH policy - see the header
    'monkmode_hosts.block'      # F6: the hosts self-heal source, kept with the config it mirrors
)

# ============================================================================
# Pure helpers (no machine state) - unit-testable in isolation. Kept above the
# live logic so the imperative body reads top-to-bottom.
# ============================================================================

# Remove the install dir from a PATH string, idempotently. Case- and
# trailing-backslash-insensitive, same normalisation as install.ps1. Returns the new
# PATH string (never mutates the machine). Pure function of its inputs.
function Remove-PathEntry {
    param([string]$PathValue, [string]$Target)
    if ($null -eq $PathValue) { $PathValue = '' }
    $normalise = {
        param($x)
        if ($null -eq $x) { return '' }
        return $x.Trim().TrimEnd('\').ToLowerInvariant()
    }
    $targetNorm = & $normalise $Target
    $kept = @()
    foreach ($entry in ($PathValue -split ';')) {
        if ($entry.Trim() -eq '') { continue }          # drop empties (also collapses ';;')
        if ((& $normalise $entry) -eq $targetNorm) { continue }  # drop the install dir
        $kept += $entry
    }
    return ($kept -join ';')
}

# Is the target dir actually an entry on this PATH string? Same normalisation as
# Remove-PathEntry. Pure. Used to gate the machine-PATH write so we never rewrite PATH
# (which would collapse unrelated empty entries) when MonkMode was never on it.
function Test-PathHasEntry {
    param([string]$PathValue, [string]$Target)
    if ($null -eq $PathValue) { return $false }
    $normalise = {
        param($x)
        if ($null -eq $x) { return '' }
        return $x.Trim().TrimEnd('\').ToLowerInvariant()
    }
    $targetNorm = & $normalise $Target
    foreach ($entry in ($PathValue -split ';')) {
        if ($entry.Trim() -eq '') { continue }
        if ((& $normalise $entry) -eq $targetNorm) { return $true }
    }
    return $false
}

# Does the hosts text carry the MonkMode marker block? (RUNBOOK 2.3.) Pure.
function Test-HostsMarker {
    param([string]$HostsText)
    if ($null -eq $HostsText) { return $false }
    return $HostsText.Contains($hostsMarker)
}

# Does the config text carry a non-empty [Schedule] Spec? (Blocker.vb:740 - stored
# plaintext.) A conservative textual read: we cannot check the MAC from PowerShell, so a
# lingering spec is treated as "schedule configured" and refuses (fail-closed - a tampered
# config that froze fail-closed keeps the service RUNNING and is caught by signal 1
# regardless). Pure function of the ini text.
function Test-ScheduleArmed {
    param([string]$IniText)
    if ([string]::IsNullOrEmpty($IniText)) { return $false }
    $inSchedule = $false
    foreach ($raw in ($IniText -split "`n")) {
        $line = $raw.Trim()
        if ($line -eq '') { continue }
        if ($line -like '`[*`]') {                       # a section header
            $inSchedule = ($line -ieq '[Schedule]')
            continue
        }
        if ($inSchedule -and ($line -imatch '^Spec\s*=\s*(.+)$')) {
            if ($matches[1].Trim() -ne '') { return $true }
        }
    }
    return $false
}

# The fail-closed decision. Given the three signals, return a decision object with a
# boolean .Proceed and a .Reason string. Pure: no side effects, no live queries.
#   $serviceRunning - MONKMODE service exists AND is Running.
#   $hostsMarker    - the marker block is present in hosts.
#   $scheduleArmed  - a non-empty [Schedule] Spec is present in the config.
#   $ignoreSchedule - the -IgnoreSchedule switch was passed.
function Get-UninstallDecision {
    param(
        [bool]$ServiceRunning,
        [bool]$HostsMarker,
        [bool]$ScheduleArmed,
        [bool]$IgnoreSchedule
    )
    if ($ServiceRunning) {
        return [pscustomobject]@{ Proceed = $false; Reason =
            "The $serviceName service is RUNNING - a block is active, a schedule window is open, or the service heartbeat is alive. This uninstaller is NOT an escape hatch and will not stop it. End the block first: wait for its end time, or use its partner code ('monkmode unblock --code <CODE>' - see docs\USER-GUIDE.md section 6). Ledger 319 removed 'monkmode unblock --force', so those two are the only ways out. Then re-run this uninstaller." }
    }
    if ($HostsMarker) {
        return [pscustomobject]@{ Proceed = $false; Reason =
            "The hosts marker '$hostsMarker' is still present but the service is not running - an orphaned or stuck block (docs\RUNBOOK.md 2.3 / 3.2). Refusing rather than editing hosts. Ledger 319 removed 'monkmode unblock --force', so there is no clean teardown to run: start the service so it can reach the block's expiry, or use the block's partner code. Then re-run this uninstaller." }
    }
    if ($ScheduleArmed -and -not $IgnoreSchedule) {
        return [pscustomobject]@{ Proceed = $false; Reason =
            "A recurring schedule is still configured ([Schedule] Spec in monkmode_settings.ini). Removing MonkMode now would orphan it. Clear it first with 'monkmode schedule --clear', or re-run with -IgnoreSchedule to remove anyway (the schedule is then abandoned)." }
    }
    return [pscustomobject]@{ Proceed = $true; Reason = 'No block is enforcing (service not running, no hosts marker, no live schedule).' }
}

# ============================================================================
# The arm door, held quiet (15/12/2026). The SAME helpers are in tools\install.ps1 -
# keep the two copies in step by hand, like $dataFiles.
#
# The MonkMode-ArmDoor task can ARM A BLOCK at any minute. A safety check that runs while a
# door run is in flight can pass, and the run then arms a block before the destructive steps.
# So, before the first safety check: disable the task (no new run starts), then wait out a
# run in flight - NEVER stop it: a run killed mid-arm leaves a half-armed block - by taking
# door\door.lock exclusively. Every door run holds that lock for its whole run, so holding
# it proves no run is in flight, and none can arm while it is held. The lock is held
# through the destructive steps. A refusal or failure on the way out re-enables the task
# (try/finally), so a refusal never leaves the door silently off.
# ============================================================================

$doorTask = 'MonkMode-ArmDoor'

# A new door.lock, created with its own protected ACL in ONE step (SYSTEM and Administrators
# full, nothing else) - never a moment with door\'s inherited Users read. Returned open,
# unshared.
function New-DoorLockFile {
    param([string]$LockPath)
    $sec = New-Object Security.AccessControl.FileSecurity
    $sec.SetAccessRuleProtection($true, $false)
    $sec.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
        (New-Object Security.Principal.SecurityIdentifier([Security.Principal.WellKnownSidType]::LocalSystemSid, $null)),
        'FullControl', 'Allow')))
    $sec.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule(
        (New-Object Security.Principal.SecurityIdentifier([Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null)),
        'FullControl', 'Allow')))
    return [IO.FileStream]::new($LockPath, [IO.FileMode]::CreateNew,
        [Security.AccessControl.FileSystemRights]'Read, Write', [IO.FileShare]::None, 4096,
        [IO.FileOptions]::None, $sec)
}

# door\door.lock taken exclusively, or $null when there is no door to hold: no door\ folder
# (no door has ever run there), or a door\ that is a link (monkmode door does nothing in one).
# Throws when the lock is not a plain file.
function Open-DoorLock {
    param([string]$DoorDir)
    if (-not (Test-Path -LiteralPath $DoorDir)) { return $null }
    if ((Get-Item -LiteralPath $DoorDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { return $null }
    $lockPath = Join-Path $DoorDir 'door.lock'
    if (-not (Test-Path -LiteralPath $lockPath)) { return (New-DoorLockFile $lockPath) }
    $lockItem = Get-Item -LiteralPath $lockPath -Force
    if (($lockItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $lockItem.PSIsContainer) {
        throw "'$lockPath' is not a plain file, so the arm door cannot be proved idle. Changing nothing."
    }
    return [IO.FileStream]::new($lockPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
}

# Disable the task, then wait (bounded) until it is not Running and the lock is ours. A run in
# flight is waited out, never stopped. $Quiet carries what to undo: .Disabled (this script
# disabled the task - set BEFORE the call, so a throw inside it still re-enables) and .Lock.
function Enter-DoorQuiet {
    param($Quiet, [string]$DoorDir, [int]$TimeoutSeconds = 60)
    $task = Get-ScheduledTask -TaskName $doorTask -ErrorAction SilentlyContinue
    if (($null -ne $task) -and ($task.State -ne 'Disabled')) {
        $Quiet.Disabled = $true
        Disable-ScheduledTask -TaskName $doorTask | Out-Null
    }
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ($true) {
        $now = Get-ScheduledTask -TaskName $doorTask -ErrorAction SilentlyContinue
        if (($null -eq $now) -or ($now.State -ne 'Running')) {
            try {
                $Quiet.Lock = Open-DoorLock $DoorDir
                return
            } catch {
                # Only "a door run still holds it" (sharing/lock violation) is waited out.
                $e = $_.Exception
                while (($null -ne $e.InnerException) -and -not ($e -is [IO.IOException])) { $e = $e.InnerException }
                $code = $e.HResult -band 0xFFFF
                if (-not (($e -is [IO.IOException]) -and (($code -eq 32) -or ($code -eq 33)))) { throw }
            }
        }
        if ((Get-Date) -ge $deadline) { break }
        Start-Sleep -Milliseconds 500
    }
    throw ("The arm door ($doorTask) did not go idle within $TimeoutSeconds s - a door run may be arming a block right now. " +
           "Refusing, and changing nothing; wait a minute and re-run.")
}

# Release the lock and re-enable the task this script disabled (if it still exists). Never
# throws, so the error that brought us here is the one reported.
function Exit-DoorQuiet {
    param($Quiet)
    if ($null -ne $Quiet.Lock) {
        try { $Quiet.Lock.Dispose() } catch { }
        $Quiet.Lock = $null
    }
    if ($Quiet.Disabled) {
        $Quiet.Disabled = $false
        try {
            if (Get-ScheduledTask -TaskName $doorTask -ErrorAction SilentlyContinue) {
                Enable-ScheduledTask -TaskName $doorTask | Out-Null
            }
        } catch {
            Write-Host "WARNING: could not re-enable the $doorTask task ($_). Re-enable it by hand: Enable-ScheduledTask -TaskName $doorTask" -ForegroundColor Yellow
        }
    }
}

# ============================================================================
# Live logic
# ============================================================================

# ---- 1. Elevation self-check (mirrors install.ps1) ---------------------------
$principal = New-Object Security.Principal.WindowsPrincipal(
    [Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltinRole]::Administrator)) {
    throw "uninstall.ps1 must be run from an ELEVATED (Administrator) prompt: it deletes the service (if idle), removes '$InstallDir', and edits the machine PATH."
}

# ---- 2. Self-protection: never delete a source / working tree ----------------
$repoRoot = Split-Path $PSScriptRoot -Parent
$resolvedInstall = $null
if (Test-Path $InstallDir) {
    $resolvedInstall = (Resolve-Path $InstallDir).Path
    $resolvedRepo = (Resolve-Path $repoRoot).Path
    $ri = $resolvedInstall.TrimEnd('\').ToLowerInvariant()
    $rr = $resolvedRepo.TrimEnd('\').ToLowerInvariant()
    # Equal-or-child, with a separator boundary so 'C:\repos\monk-mode-other' does NOT
    # match repo 'C:\repos\monk-mode'.
    if (($ri -eq $rr) -or $ri.StartsWith($rr + '\')) {
        throw "Refusing to uninstall from '$resolvedInstall': it is inside this repo ($resolvedRepo). This uninstaller targets an INSTALLED copy (Program Files), not a source or dist\ working tree."
    }
    if ((Test-Path (Join-Path $resolvedInstall '.git')) -or (Test-Path (Join-Path $resolvedInstall 'MonkMode.sln'))) {
        throw "Refusing to uninstall from '$resolvedInstall': it looks like a source/working tree (contains .git or MonkMode.sln), not an installed copy."
    }
}

# ---- 2a. Hold the arm door quiet before the first safety check ----------------
# See "The arm door, held quiet" above. Everything from here to the end of the script runs
# inside this try, so its finally re-enables the task on any refusal or failure. The steps
# inside are deliberately NOT re-indented, so they read exactly as they did before.
$doorQuiet = [pscustomobject]@{ Disabled = $false; Lock = $null }
try {
Enter-DoorQuiet $doorQuiet (Join-Path $InstallDir 'door')

# ---- 3. Read the three fail-closed signals (all read-only) -------------------
$svc = Get-Service -Name $serviceName -ErrorAction SilentlyContinue
$serviceRunning = ($svc -ne $null) -and ($svc.Status -eq 'Running')

$hostsText = ''
# Fail-closed: read the hosts file WITHOUT swallowing errors. A present-but-unreadable
# hosts is exactly the ambiguity we must refuse on, so a read failure throws (via
# $ErrorActionPreference='Stop') rather than silently reading as "no marker".
if (Test-Path $hostsPath) { $hostsText = Get-Content -Path $hostsPath -Raw }
$hostsMarkerPresent = Test-HostsMarker $hostsText

$iniPath = Join-Path $InstallDir 'monkmode_settings.ini'
$iniText = ''
if (Test-Path $iniPath) { $iniText = Get-Content -Path $iniPath -Raw }
$scheduleArmed = Test-ScheduleArmed $iniText

Write-Host "MonkMode uninstaller - state read (read-only):"
Write-Host "  Service:  $(if ($null -eq $svc) { 'absent' } else { $svc.Status })"
Write-Host "  Hosts:    $(if ($hostsMarkerPresent) { 'MonkMode marker PRESENT' } else { 'no MonkMode marker' })"
Write-Host "  Schedule: $(if ($scheduleArmed) { 'spec present in config' } else { 'none' })"
Write-Host ""

# ---- 4. Fail-closed decision -------------------------------------------------
$decision = Get-UninstallDecision -ServiceRunning $serviceRunning -HostsMarker $hostsMarkerPresent `
                                  -ScheduleArmed $scheduleArmed -IgnoreSchedule:$IgnoreSchedule.IsPresent
if (-not $decision.Proceed) {
    throw "REFUSING to uninstall. $($decision.Reason)"
}
Write-Host "$($decision.Reason) Proceeding." -ForegroundColor Green
Write-Host ""

# ---- 4a. Remove the arm door: the MonkMode-ArmDoor task, then door\'s contents -
# 15/12/2026 (verified batch "arm door + block page", fix A). Only past the fail-closed gate
# above, like every other removal here. The task goes first, so the scheduler starts no new
# run. door\ is then emptied (pending requests included) EXCEPT door.lock, which step 2a
# still holds: it stays held through steps 5-7 and is released only in step 7a, once
# monkmode.exe itself is gone.
#
# door\ is removed by Remove-DoorTree, NOT Remove-Item -Recurse: Windows PowerShell 5.1's
# recursive delete can walk into a junction and delete what it points at. Here a reparse
# point is deleted as the link itself and never entered. -Keep names one top-level entry to
# leave in place, and then the folder itself stays too.
function Remove-DoorTree {
    param([string]$Dir, [string]$Keep = '')
    foreach ($child in (Get-ChildItem -LiteralPath $Dir -Force)) {
        if (($Keep -ne '') -and ($child.Name -eq $Keep)) { continue }
        if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            if ($child.PSIsContainer) { [IO.Directory]::Delete($child.FullName, $false) }
            else { [IO.File]::Delete($child.FullName) }
        } elseif ($child.PSIsContainer) {
            Remove-DoorTree $child.FullName
        } else {
            Remove-Item -LiteralPath $child.FullName -Force
        }
    }
    if ($Keep -eq '') { [IO.Directory]::Delete($Dir, $false) }
}

# Step 7a. monkmode.exe goes FIRST, while the lock is still held: a door run the scheduler
# launched just before the task was unregistered cannot arm while the lock is held (a door run
# never waits for it - it finds it taken and exits), and once the exe is gone no later run can
# start at all. Deleting the exe fails while any process runs it, so that is retried, bounded;
# a timeout refuses with the lock still held (the finally releases it, and with the task gone
# and the exe in place nothing has armed). Only then is the lock released and door\ removed.
function Complete-DoorRemoval {
    param($Quiet, [string]$InstallRoot, [int]$TimeoutSeconds = 30)
    $exe = Join-Path $InstallRoot 'monkmode.exe'
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while (Test-Path -LiteralPath $exe) {
        try {
            Remove-Item -LiteralPath $exe -Force
        } catch {
            if ((Get-Date) -ge $deadline) {
                throw "'$exe' is still in use after $TimeoutSeconds s, so the arm door cannot be closed for good. Stopping here; re-run once nothing is running monkmode."
            }
            Start-Sleep -Milliseconds 500
        }
    }
    if ($null -ne $Quiet.Lock) {
        $Quiet.Lock.Dispose()
        $Quiet.Lock = $null
    }
    $doorDir = Join-Path $InstallRoot 'door'
    if (Test-Path -LiteralPath $doorDir) {
        if ((Get-Item -LiteralPath $doorDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            [IO.Directory]::Delete($doorDir, $false)
        } else {
            Remove-DoorTree $doorDir
        }
        Write-Host "Removed monkmode.exe, then the arm door folder '$doorDir'."
    }
}

if (Get-ScheduledTask -TaskName $doorTask -ErrorAction SilentlyContinue) {
    Unregister-ScheduledTask -TaskName $doorTask -Confirm:$false
    Write-Host "Removed the $doorTask scheduled task."
} else {
    Write-Host "No $doorTask scheduled task to remove."
}
if ($null -ne $resolvedInstall) {
    $doorDir = Join-Path $resolvedInstall 'door'
    if ((Test-Path -LiteralPath $doorDir) -and
        -not ((Get-Item -LiteralPath $doorDir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-DoorTree $doorDir -Keep 'door.lock'
        Write-Host "Emptied the arm door folder '$doorDir' (door.lock stays held until step 7a)."
    }
}
Write-Host ""

# ---- 5. Delete the service registration IF present and STOPPED ----------------
# 'sc delete' on a STOPPED service only - the idle-leftover case (RUNBOOK 3.1). We never
# reach here with a Running service (step 4 would have refused). If the service is absent
# there is nothing to delete (a files-only install that never armed).
if ($null -ne $svc) {
    if ($svc.Status -eq 'Stopped') {
        Write-Host "Deleting the idle $serviceName service registration ..."
        & sc.exe delete $serviceName | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw "'sc delete $serviceName' failed (exit $LASTEXITCODE). The service may hold a deny-DELETE ACE (an active block - B6); if so it is not idle. See docs\RUNBOOK.md section 3."
        }
        Write-Host "Service registration removed."
    } else {
        # Belt-and-braces: any non-Stopped, non-Running state (StartPending, etc.) is ambiguous.
        throw "The $serviceName service is in state '$($svc.Status)', not Stopped - refusing to delete it. Re-check with 'monkmode status' / 'sc query $serviceName'."
    }
} else {
    Write-Host "No $serviceName service registration to remove."
}
Write-Host ""

# ---- 6. Remove the notifier autorun for the CURRENT user (HKCU Run) -----------
# Per-user only: clears the account running this uninstaller. A block armed under a
# different Windows account keeps its own stale Run value (the B9 per-user boundary).
$rk = Get-Item -Path ("HKCU:\" + $runKey) -ErrorAction SilentlyContinue
if ($rk -and ($null -ne $rk.GetValue($runValue, $null))) {
    Remove-ItemProperty -Path ("HKCU:\" + $runKey) -Name $runValue -Force
    Write-Host "Removed the notifier autorun (HKCU Run '$runValue') for the current user."
    Write-Host "  NOTE: if MonkMode was armed under a DIFFERENT Windows account, that account keeps its own '$runValue' entry - remove it while logged in as that user."
} else {
    Write-Host "No notifier autorun ('$runValue') under the current user's HKCU Run key."
}
Write-Host ""

# ---- 7. Remove the MonkMode entry from the MACHINE PATH -----------------------
$machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
if ($null -eq $machinePath) { $machinePath = '' }
if (Test-PathHasEntry $machinePath $InstallDir) {
    $newPath = Remove-PathEntry $machinePath $InstallDir
    [Environment]::SetEnvironmentVariable('Path', $newPath, 'Machine')
    Write-Host "Removed $InstallDir from the machine PATH."
    Write-Host "  NOTE: open a NEW prompt for the updated PATH to take effect."
} else {
    Write-Host "$InstallDir was not on the machine PATH - leaving PATH unchanged."
}
Write-Host ""

# ---- 7a. monkmode.exe, then the door lock and door\ (see Complete-DoorRemoval, 4a) ----
# The last point the lock can be held: step 8 removes the install dir, which the held lock
# inside door\ would stop.
if ($null -ne $resolvedInstall) {
    Complete-DoorRemoval $doorQuiet $resolvedInstall
    Write-Host ""
}

# ---- 8. Remove the install dir (keeping data unless -PurgeData) ---------------
if ($null -eq $resolvedInstall) {
    Write-Host "Install dir '$InstallDir' does not exist - nothing to remove there."
} elseif ($PurgeData) {
    # -PurgeData: delete everything, data files included, and remove the dir entirely.
    Remove-Item -Path $resolvedInstall -Recurse -Force
    Write-Host "Removed the install dir and ALL data ('$resolvedInstall') - clean slate (-PurgeData)."
} else {
    # Default: remove the payload (binaries + runtime + one-shot partner-code triggers) but
    # PRESERVE the account/history data files. Delete everything in the dir EXCEPT the
    # known data files; if any data remain, keep the dir and say where the data is.
    # F6: the DoH/hosts snapshots are in $dataFiles now - they used to fall into the
    # "transient" bucket here and be deleted, which destroyed the only record able to
    # restore the user's real browser DNS policy.
    $preserved = @()
    Get-ChildItem -Path $resolvedInstall -Force | ForEach-Object {
        if ($_.PSIsContainer) {
            Remove-Item -Path $_.FullName -Recurse -Force
        } elseif ($dataFiles -contains $_.Name) {
            $preserved += $_.Name
        } else {
            Remove-Item -Path $_.FullName -Force
        }
    }
    if ($preserved.Count -gt 0) {
        Write-Host "Removed the MonkMode binaries from '$resolvedInstall'."
        Write-Host "  KEPT your data ($($preserved -join ', ')) so a reinstall keeps your setup and history."
        Write-Host "  Re-run with -PurgeData to delete these too and remove the folder."
    } else {
        Remove-Item -Path $resolvedInstall -Recurse -Force
        Write-Host "Removed the install dir '$resolvedInstall' (no data files were present to keep)."
    }
}

# ---- Done --------------------------------------------------------------------
Write-Host ""
Write-Host "MonkMode uninstalled." -ForegroundColor Green
Write-Host "Verify: 'sc query $serviceName' should report the service does not exist, and the hosts file should have no '$hostsMarker' marker."

} finally {
    # Closes the try opened at step 2a: release the door lock, and re-enable the task if this
    # run disabled it and it still exists (a refusal or a failure part-way).
    Exit-DoorQuiet $doorQuiet
}
