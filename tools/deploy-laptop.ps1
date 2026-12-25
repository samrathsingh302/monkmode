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

# Installs what this repo holds at HEAD on this laptop, behind ONE Windows permission box, and
# refuses, changing nothing, while any block is live (25/12/2026; from the one-off deploy-dk.ps1).
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\deploy-laptop.ps1 -Check
#     No admin, no change, no log. Prints the readings and exits 0 only if an install would go ahead.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\deploy-laptop.ps1
#     The same readings, then the permission box, then the install in the elevated copy.
#
# Exit codes: 0 done (or -Check: would go ahead); 1 failed; 2 refused; 3 permission box declined.
# Log of an elevated run: tools\obj\deploy-laptop.log (.gitignore covers obj\, so it never makes the
# repo dirty and blocks the next run; dist\ is no place for it, the build wipes that folder).
#
# It never stops a running service, never edits the hosts file and never ends a block. Every doubt
# refuses: a reading that is missing where it should exist, unreadable or not understood counts as live.
# The readings are taken again in the elevated copy, after the build, with the arm door held off,
# immediately before the first change (Invoke-Deploy).

param(
    [switch]$Check,

    # Set by this script on its own elevated copy, so a copy that is somehow not elevated refuses
    # instead of asking again. Not for use by hand.
    [switch]$ElevatedRun
)

$ErrorActionPreference = 'Stop'

$repo        = Split-Path $PSScriptRoot -Parent
$distDir     = Join-Path $repo 'dist'
$doorHeld    = $false
$serviceName = 'MONKMODE'
$doorTask    = 'MonkMode-ArmDoor'
$installDir  = 'C:\Program Files\MonkMode'      # install.ps1's own default
$configName  = 'monkmode_settings.ini'
$hostsMarker = '#### MonkMode Entries ####'
$productExes = @('monkmode', 'MonkMode_srv', 'mm_notify', 'mm_guard')

# The accepted Piece A commit is required. These literals are additional checks only:
# the request word and the two fixed values the door arms with
# (MonkMode/ArmDoor.vb: WhatsAppName, WhatsAppApps, WhatsAppUrls).
$pieceACommit = 'ce68f6780c4e853f6eeb825b20415b9315c3e832'
$doorWord = 'whatsapp'
$doorApps = 'WhatsApp.exe,WhatsApp.Root.exe'
$doorUrls = 'web.whatsapp.com'

# ============================================================================
# Pure decisions: values in, reasons out. An empty list is the only "go ahead".
# ============================================================================

# Every value of one key in one section of ini TEXT (a repeated section or key gives several, where
# the product keeps the last). Line for line the product's own reader, IniFile.vb Load: a line ends at
# CRLF, LF or a CR alone; ; and # start a comment; a value is everything after the first =, untrimmed.
# Characters are compared as numbers: PowerShell's -eq and StartsWith('[') skip invisible ones.
function Get-IniValues {
    param([string]$Text, [string]$Section, [string]$Key)
    $same = [StringComparison]::OrdinalIgnoreCase
    $inSection = $false
    foreach ($line in ($Text -split "`r`n|`n|`r")) {
        $trimmed = $line.Trim()
        if ($trimmed.Length -eq 0 -or $trimmed[0] -eq [char]';' -or $trimmed[0] -eq [char]'#') { continue }
        if ($trimmed[0] -eq [char]'[' -and $trimmed[$trimmed.Length - 1] -eq [char]']') {
            $inSection = [string]::Equals($trimmed.Substring(1, $trimmed.Length - 2).Trim(), $Section, $same)
            continue
        }
        $eq = $line.IndexOf([char]'=')
        if ($inSection -and $eq -gt 0 -and [string]::Equals($line.Substring(0, $eq).Trim(), $Key, $same)) {
            $line.Substring($eq + 1)
        }
    }
}

# THE live-block decision.
#   $ServiceStatus  'Absent', or the status Windows gives; only Absent and Stopped pass.
#   $HostsFile      a Read-TextFile record. A laptop always has a hosts file, so absent refuses.
#   $Configs        Read-Configs records. A config may be absent only where nothing says it should exist.
#   $Running        names of MonkMode processes running now; $null when that could not be read.
#   $InstallFolder  Get-FolderState of the install folder. Only 'Absent' excuses a config missing there.
function Get-LiveBlockReasons {
    param([string]$ServiceStatus, $HostsFile, $Configs, $Running, [string]$InstallFolder)

    if (@('Absent', 'Stopped') -cnotcontains $ServiceStatus) {
        "the $serviceName service reads '$ServiceStatus', not Stopped: a block may be live"
    }

    if ($null -eq $HostsFile -or $HostsFile.State -cne 'Text' -or $null -eq $HostsFile.Text -or $HostsFile.Text.Contains([string][char]0)) {
        "the hosts file could not be read$(if ($HostsFile.Error) { " ($($HostsFile.Error))" }): cannot tell whether a block is live"
    } elseif ($HostsFile.Text.IndexOf($hostsMarker, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
        "the hosts file holds the MonkMode marker: a block is live"
    }

    if (@($Configs | Where-Object { $_ }).Count -eq 0) { "no config location was looked at: cannot tell whether a block is live" }
    if ($ServiceStatus -cne 'Absent' -and @($Configs | Where-Object { $_.ServiceHome }).Count -eq 0) {
        "the $serviceName service is registered but its folder could not be read, so its config was not checked"
    }
    if (@('Absent', 'There') -cnotcontains $InstallFolder) {
        "the install folder $installDir could not be read: cannot tell whether a block is live"
    } elseif ($InstallFolder -ceq 'There' -and @($Configs | Where-Object { $_.InstallHome -and $_.State -cne 'Absent' }).Count -eq 0) {
        "the install folder $installDir is there but holds no config: cannot tell whether a block is live"
    }
    foreach ($c in @($Configs | Where-Object { $_ })) {
        if ($c.State -ceq 'Absent') {
            if ($c.ServiceHome) { "$($c.Path) is missing, though the registered service runs from that folder" }
            elseif ($c.HasBackup) { "$($c.Path) is missing, though its backup is there" }
            continue
        }
        if ($c.State -cne 'Text' -or $null -eq $c.Text -or $c.Text.Contains([string][char]0)) {
            "$($c.Path) could not be read$(if ($c.Error) { " ($($c.Error))" })"
            continue
        }
        # Windows PowerShell and the service's .NET do not trim every character alike. The service
        # writes only printable ASCII while no block is set, so anything else is not understood.
        if ($c.Text -cmatch '[^\t\r\n\x20-\x7E]') {
            "$($c.Path) holds a character the service may read differently: cannot tell whether a block is live"
            continue
        }
        $slots = @(Get-IniValues $c.Text 'Slots' 'SlotCount')
        if ($slots.Count -ne 1) { "$($c.Path) has $($slots.Count) SlotCount lines, not one: cannot tell whether a block is live" }
        elseif ($slots[0] -cne '0') { "$($c.Path) has SlotCount '$($slots[0])', not 0: a block may be live" }
        $specs = @(Get-IniValues $c.Text 'Schedule' 'Spec')
        if ($specs.Count -ne 1) { "$($c.Path) has $($specs.Count) schedule Spec lines, not one: cannot tell whether a schedule is set" }
        elseif ($specs[0] -cne '') { "$($c.Path) has a schedule Spec set" }
        # AnythingArmed also counts a window surviving schedule --clear. WriteScheduleConfig
        # omits ActiveUntil before the first window. Only the service decides when it expires.
        $deadlines = @(Get-IniValues $c.Text 'Schedule' 'ActiveUntil')
        if ($deadlines.Count -gt 1 -or ($deadlines.Count -eq 1 -and $deadlines[0].Length -gt 0)) {
            $why = if ($deadlines.Count -gt 1) { 'is repeated' } else { 'is set' }
            "$($c.Path) schedule ActiveUntil $why. A window may still be open. Wait for the service to clear it. Never edit the file."
        }
    }

    if ($null -eq $Running) { "the running programs could not be listed: cannot tell whether a block is live" }
    elseif (@($Running).Count -gt 0) { "MonkMode is running ($(@($Running) -join ', ')): a block may be live, and its files are in use" }
}

# Does ArmDoor.vb TEXT declare what arms WhatsApp: the name, that name in the table of site names, and
# the two fixed values? Each as a declaration of its own, so a comment or a stray "whatsapp" is not one.
function Test-SourceDoor {
    param([string]$Source)
    $start = '(?m)^[ \t]*(?:Private|Friend|Public) '
    $end = '[ \t\r]*(?:''.*)?$'
    foreach ($line in @(
        ('Const WhatsAppName As String = "' + [regex]::Escape($doorWord) + '"' + $end)
        ('ReadOnly SiteNames As String\(\) = \{(?:[^''}]*,)?\s*WhatsAppName\s*[,}]')
        ('Const WhatsAppApps As String = "' + [regex]::Escape($doorApps) + '"' + $end)
        ('Const WhatsAppUrls As String = "' + [regex]::Escape($doorUrls) + '"' + $end))) {
        if ($Source -cnotmatch ($start + $line)) { return $false }
    }
    return $true
}

# Validate the entire listing, even after finding a compatible SDK. Accept release and
# prerelease SDK versions followed by the bracketed Windows directory.
function Test-SdkLines {
    param([string[]]$Lines, $ExitCode)
    if ($ExitCode -isnot [int] -or $ExitCode -ne 0) { return $false }
    $number = '(?:0|[1-9][0-9]*)'
    $version = "($number\.$number\.$number)"
    $prerelease = '(?:-[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?'
    $folder = '\[(?:[A-Za-z]:\\|\\\\)[^\[\]\r\n]+\]'
    $compatible = $false
    foreach ($line in $Lines) {
        if ($line -cnotmatch "\A$version$prerelease $folder\z") { return $false }
        $parsed = $null
        if (-not [version]::TryParse($Matches[1], [ref]$parsed)) { return $false }
        if ($parsed.Major -ge 10) { $compatible = $true }
    }
    return $compatible
}

# The arm door's task, when it is there and has to be held off. Only the one install.ps1 registers, in
# the root folder: a second task of that name would make State a list, and one 'Disabled' in it a yes.
function Get-DoorTaskToHold {
    param($Tasks)
    $Tasks | Where-Object { $_.TaskName -eq $doorTask -and $_.TaskPath -eq '\' -and $_.State -ne 'Disabled' }
}

# Is what a build would take from this repo the committed door that knows whatsapp?
# The ancestry reading is independent of the declarations. Only a confirmed yes passes.
function Get-SourceReasons {
    param($Head, $DoorSource, $Status, [string]$PieceA)
    if (-not $Head) { "git could not read this repo's HEAD"; return }
    if ($PieceA -ceq 'no') { "HEAD does not contain Piece A ($pieceACommit). Merge and pull it first." }
    elseif ($PieceA -cne 'yes') { "git could not verify whether HEAD contains Piece A ($pieceACommit)" }
    if ($null -eq $DoorSource) { "MonkMode/ArmDoor.vb could not be read at HEAD" }
    elseif (-not (Test-SourceDoor $DoorSource)) { "MonkMode/ArmDoor.vb at HEAD lacks the expected WhatsApp declarations" }
    if ($null -eq $Status) { "git could not say whether the repo is clean" }
    elseif (@($Status).Count -gt 0) { "the repo has uncommitted changes, so a build would not be HEAD: $((@($Status) | ForEach-Object { $_.Trim() }) -join '; ')" }
}

# All the refusals for one set of readings (Get-Readings).
function Get-Refusals {
    param($Readings)
    Get-LiveBlockReasons $Readings.ServiceStatus $Readings.HostsFile $Readings.Configs $Readings.Running $Readings.InstallFolder
    Get-SourceReasons $Readings.Head $Readings.DoorSource $Readings.Status $Readings.PieceA
    if (-not $Readings.HasSdk) { "could not confirm a .NET 10 or later SDK from dotnet --list-sdks" }
}

# The folder of a service's ImagePath, or $null when it is not understood.
function Get-ImageFolder {
    param([string]$ImagePath)
    if ($ImagePath -match '^\s*"([^"]+)"' -or $ImagePath -match '^\s*(.+?\.exe)(\s|$)') {
        if ([IO.Path]::IsPathRooted($Matches[1])) { return [IO.Path]::GetDirectoryName($Matches[1]) }
    }
    return $null
}

# ============================================================================
# Readings: files, then the machine. None of them changes anything.
# ============================================================================

# State 'Text' | 'Absent' | 'Unreadable'. Absent only when Windows says there is no such file: a file
# this user may not see is Unreadable, never Absent (Test-Path would call it missing).
function Read-TextFile {
    param([string]$Path)
    $r = [pscustomobject]@{ State = 'Unreadable'; Text = $null; Error = '' }
    try {
        $r.Text = [IO.File]::ReadAllText($Path)
        $r.State = 'Text'
    } catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
        $r.State = 'Absent'
    } catch [UnauthorizedAccessException] {
        $r.Error = 'access denied: this reading needs an administrator, so run this from an elevated prompt'
    } catch {
        $r.Error = $_.Exception.GetBaseException().Message
    }
    return $r
}

# 'There' | 'Absent' | 'Unreadable', Absent only when Windows says so, like Read-TextFile. A link or a
# file in that place is There.
function Get-FolderState {
    param([string]$Path)
    try { [void][IO.File]::GetAttributes($Path); return 'There' }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return 'Absent' }
    catch { return 'Unreadable' }
}

function Read-Configs {
    param([string[]]$Folders, [string]$ServiceFolder)
    foreach ($f in @(@($Folders) + $ServiceFolder | Where-Object { $_ } | ForEach-Object { $_.TrimEnd('\') } | Sort-Object -Unique)) {
        $path = Join-Path $f $configName
        $file = Read-TextFile $path
        [pscustomobject]@{
            Path = $path; State = $file.State; Text = $file.Text; Error = $file.Error
            ServiceHome = ($f -ieq "$ServiceFolder".TrimEnd('\'))
            HasBackup = ((Read-TextFile "$path.bak").State -cne 'Absent')
            InstallHome = ($f -ieq $installDir)
        }
    }
}

# Does a built monkmode.dll hold the word and both fixed values? .NET keeps each string literal as its
# length, then UTF-16, then one flag byte, so the length byte makes this the whole literal:
# whatsapp.exe is not whatsapp.
function Test-DllDoor {
    param([string]$Path)
    $dll = [BitConverter]::ToString([IO.File]::ReadAllBytes($Path))
    foreach ($text in $doorWord, $doorApps, $doorUrls) {
        $literal = [byte[]](@($text.Length * 2 + 1) + [Text.Encoding]::Unicode.GetBytes($text) + 0)
        if (-not $dll.Contains([BitConverter]::ToString($literal))) { return $false }
    }
    return $true
}

# The same as words for Show-Readings. Never a refusal: an install rebuilds dist and replaces the copy.
function Get-DllDoorAnswer {
    param([string]$Path, [string]$IfMissing)
    try { if (Test-DllDoor $Path) { return 'yes' } else { return 'no' } }
    catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return $IfMissing }
    catch { return "could not be read ($($_.Exception.GetBaseException().Message))" }
}

# git's output lines, or $null when it failed. --no-optional-locks: status must not even refresh the index.
function Get-GitLines {
    param([string]$Repo, [string[]]$GitArgs)
    $ErrorActionPreference = 'Continue'     # 5.1 turns redirected native stderr into errors
    try { $out = @(& git --no-optional-locks -C $Repo @GitArgs 2>$null) } catch { return $null }
    if ($LASTEXITCODE -ne 0) { return $null }
    return , $out
}

# Pin the comparison and the source reading to the same resolved HEAD. Unlike other
# git commands here, merge-base distinguishes a negative answer from a read failure.
function Get-PieceAState {
    param([string]$Repo, [string]$Head)
    if (-not $Head) { return 'unreadable' }
    $ErrorActionPreference = 'Stop'
    try {
        & git --no-optional-locks -C $Repo merge-base --is-ancestor $pieceACommit $Head 2>$null | Out-Null
        if ($LASTEXITCODE -eq 0) { return 'yes' }
        if ($LASTEXITCODE -eq 1) { return 'no' }
    } catch { return 'unreadable' }
    return 'unreadable'
}

# As in build-dist.ps1, the first dotnet with SDKs wins. Only a successful empty
# listing permits trying the next candidate. Never hide a failure behind a fallback.
function Test-BuildSdk {
    param([string[]]$Candidates)
    foreach ($d in $Candidates) {
        if (-not $d -or -not (Test-Path -LiteralPath $d)) { continue }
        try {
            $sdks = @(& $d --list-sdks 2>&1)
            $code = $LASTEXITCODE
        } catch { return $false }
        if ($code -ne 0 -or $sdks.Count -gt 0) { return Test-SdkLines $sdks $code }
    }
    return $false
}

function Get-ServiceStatus {
    try { return [string](Get-Service -Name $serviceName -ErrorAction Stop).Status }
    catch {
        if ($_.FullyQualifiedErrorId -like 'NoServiceFoundForGivenName*') { return 'Absent' }
        return 'Unreadable'
    }
}

# The live-block readings come last, so they are the freshest when the decision is taken.
function Get-Readings {
    param([string]$Repo)
    $r = [ordered]@{ Head = $null; HeadLine = $null; DoorSource = $null; Status = $null; HasSdk = $false }
    $head = Get-GitLines $Repo @('rev-parse', 'HEAD')
    if ($head) { $r.Head = $head[0] }
    $r.PieceA = Get-PieceAState $Repo $r.Head
    if ($r.Head) {
        $r.HeadLine = (Get-GitLines $Repo @('log', '--oneline', '--decorate', '-1', $r.Head)) -join ' '
        $door = Get-GitLines $Repo @('show', "$($r.Head):MonkMode/ArmDoor.vb")
        if ($null -ne $door) { $r.DoorSource = $door -join "`n" }
    }
    $r.Status = Get-GitLines $Repo @('status', '--porcelain', '--untracked-files=all')
    $r.HasSdk = Test-BuildSdk @((Get-Command dotnet -ErrorAction SilentlyContinue).Source, (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'))

    try { $r.Running = @(Get-Process -ErrorAction Stop | Where-Object { $productExes -contains $_.Name } | ForEach-Object { $_.Name }) }
    catch { $r.Running = $null }
    $r.HostsFile = Read-TextFile (Join-Path $env:SystemRoot 'System32\drivers\etc\hosts')
    $serviceFolder = $null
    try { $serviceFolder = Get-ImageFolder (Get-ItemProperty -LiteralPath "HKLM:\SYSTEM\CurrentControlSet\Services\$serviceName" -ErrorAction Stop).ImagePath } catch { }
    # dist\ too: it is a runnable install, and build-dist.ps1 would refuse over a block armed there.
    $r.InstallFolder = Get-FolderState $installDir
    $r.Configs = @(Read-Configs @($installDir, (Join-Path $Repo 'dist')) $serviceFolder)
    $r.ServiceStatus = Get-ServiceStatus
    return [pscustomobject]$r
}

function Show-Readings {
    param($Readings)
    Write-Host "Repo HEAD:                         $($Readings.HeadLine)"
    Write-Host "HEAD contains WhatsApp Piece A:    $($Readings.PieceA)"
    Write-Host "WhatsApp declarations at HEAD:     $(if ($null -eq $Readings.DoorSource) { 'could not be read' } elseif (Test-SourceDoor $Readings.DoorSource) { 'yes' } else { 'no' })"
    Write-Host "Built door (dist) WhatsApp literals: $(Get-DllDoorAnswer (Join-Path $distDir 'monkmode.dll') 'not built yet')"
    Write-Host "Installed door WhatsApp literals:  $(Get-DllDoorAnswer (Join-Path $installDir 'monkmode.dll') 'no door is installed')"
    Write-Host "Install folder:                    $($Readings.InstallFolder)"
    Write-Host "Service $($serviceName):                  $($Readings.ServiceStatus)"
    Write-Host "Hosts file marker:                 $(if ($Readings.HostsFile.State -cne 'Text') { $Readings.HostsFile.State } elseif ($Readings.HostsFile.Text.IndexOf($hostsMarker, [StringComparison]::OrdinalIgnoreCase) -ge 0) { 'PRESENT' } else { 'not there' })"
    foreach ($c in $Readings.Configs) {
        $what = $c.State
        if ($c.State -ceq 'Text') {
            $what = "SlotCount=$(@(Get-IniValues $c.Text 'Slots' 'SlotCount') -join ' and ')"
            foreach ($key in 'Spec', 'ActiveUntil') {
                $values = @(Get-IniValues $c.Text 'Schedule' $key)
                $state = if (!$values.Count) { 'absent' } elseif ($values.Count -gt 1) { 'repeated' } elseif ($values[0].Length) { 'SET' } else { 'empty' }
                $what += ", schedule $key $state"
            }
        }
        Write-Host "Config $($c.Path): $what"
    }
    Write-Host "MonkMode programs running:         $(if ($null -eq $Readings.Running) { 'could not be read' } elseif (@($Readings.Running).Count) { $Readings.Running -join ', ' } else { 'none' })"
}

function Show-Refusals {
    param([string[]]$Reasons, [string]$Title)
    Write-Host ''
    Write-Host $Title -ForegroundColor Red
    foreach ($r in $Reasons) { Write-Host "  - $r" }
}

# ============================================================================
# The permission box, and the install behind it
# ============================================================================

# This script again, elevated, waited for. Returns its exit code, or 3 when the box is declined.
# $Start is the one call that raises the box; the tests replace it.
function Invoke-ElevatedCopy {
    param([string]$ScriptPath, [scriptblock]$Start = { param($i) [Diagnostics.Process]::Start($i) })
    $info = New-Object Diagnostics.ProcessStartInfo
    $info.FileName = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $info.Arguments = "-NoProfile -ExecutionPolicy Bypass -File ""$ScriptPath"" -ElevatedRun"
    $info.UseShellExecute = $true
    $info.Verb = 'runas'
    try { $p = & $Start $info }
    catch {
        $e = $_.Exception.GetBaseException()
        if ($e -is [ComponentModel.Win32Exception] -and $e.NativeErrorCode -eq 1223) {
            Write-Host 'The Windows permission box was declined. Nothing was changed.' -ForegroundColor Yellow
            return 3
        }
        throw
    }
    $p.WaitForExit()
    # PowerShell turns an exit code Windows will not give into $null, and `exit $null` is 0: a success.
    $code = $p.ExitCode
    if ($null -eq $code) { throw 'Windows gave no exit code for the elevated copy: read its log to see how it ended.' }
    return $code
}

# The order of an install. Each step is a scriptblock, so the tests can prove the order without a
# machine. Everything that can fail for an ordinary reason (the build) runs while nothing has changed;
# then the arm door is held off, so no request can arm a block in the gap, the readings are taken
# again, and only then does the first change happen.
function Invoke-Deploy {
    param([hashtable]$Steps)
    $before = & $Steps.Read
    $reasons = @(Get-Refusals $before)
    if ($reasons.Count -gt 0) { Show-Refusals $reasons 'REFUSED. Nothing was changed:'; return 2 }

    & $Steps.Build | Out-Host
    try {
        & $Steps.HoldDoor | Out-Host
        $now = & $Steps.Read
        $reasons = @(Get-Refusals $now)
        if ($now.Head -cne $before.Head) { $reasons += 'the repo moved to another commit during the build' }
        if ($reasons.Count -gt 0) { Show-Refusals $reasons 'REFUSED after the build. The installed copy was not touched:'; return 2 }
        if ($now.ServiceStatus -cne 'Absent') { & $Steps.RemoveService | Out-Host }
        & $Steps.Install | Out-Host
    } finally {
        & $Steps.ReleaseDoor | Out-Host
    }
    try { & $Steps.ReadBack | Out-Host }
    catch { throw "the install itself had finished; only reading it back afterwards failed: $($_.Exception.Message)" }
    return 0
}

# A path's permissions, printed. A native program's failure throws nothing by itself.
function Show-Permissions {
    param([string]$Path)
    & icacls.exe $Path
    if ($LASTEXITCODE -ne 0) { throw "icacls could not read the permissions of $Path (exit $LASTEXITCODE)." }
}

# A program's version from the file itself. The program is not started: monkmode.exe may restore its
# config on any start, `version` included.
function Get-VersionLine {
    param([string]$Path)
    $v = [Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
    return "$Path is version $($v.FileVersion) ($($v.ProductVersion))"
}

# The installed product files are the built ones, byte for byte. Throws on the first that is not.
function Assert-SameBuild {
    param([string]$Built, [string]$Installed)
    foreach ($exe in $productExes) {
        # -ErrorAction by hand here and on the task cmdlets below: they live in modules, which do not
        # inherit this script's preference, so two missing files would compare as equal.
        $a = (Get-FileHash -LiteralPath (Join-Path $Built "$exe.dll") -Algorithm SHA256 -ErrorAction Stop).Hash
        $b = (Get-FileHash -LiteralPath (Join-Path $Installed "$exe.dll") -Algorithm SHA256 -ErrorAction Stop).Hash
        if ($a -cne $b) { throw "the installed $exe.dll is not the one just built." }
        Write-Host "Installed $exe.dll is the build's: $a"
    }
}

# The real steps. They run in this script's own scope, so they see its functions and values.
$deploySteps = @{
    Read = { $r = Get-Readings $repo; Show-Readings $r; $r }
    Build = {
        & (Join-Path $repo 'tools\build-dist.ps1') -SelfContained
        if (-not (Test-DllDoor (Join-Path $distDir 'monkmode.dll'))) { throw 'the door just built lacks the expected WhatsApp literals.' }
    }
    # A run in flight is waited out, never stopped (install.ps1, "The arm door, held quiet"). A door
    # program still going after that shows up in the readings as MonkMode running, and refuses.
    HoldDoor = {
        if (@(Get-DoorTaskToHold (Get-ScheduledTask -ErrorAction Stop)).Count -eq 0) { return }
        $script:doorHeld = $true
        Disable-ScheduledTask -TaskName $doorTask -ErrorAction Stop | Out-Null
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-ScheduledTask -TaskName $doorTask -ErrorAction Stop).State -eq 'Running') {
            if ((Get-Date) -ge $deadline) { throw 'the arm door did not go idle within 60 s: it may be arming a block. Nothing was installed.' }
            Start-Sleep -Milliseconds 500
        }
    }
    # After a block ends the service is Stopped, not gone, and install.ps1 refuses over any registration.
    RemoveService = {
        & sc.exe delete $serviceName
        if ($LASTEXITCODE -ne 0) { throw "Windows would not remove the stopped $serviceName registration (exit $LASTEXITCODE)." }
        $deadline = (Get-Date).AddSeconds(30)
        while ((Get-ServiceStatus) -cne 'Absent') {
            if ((Get-Date) -ge $deadline) { throw "the stopped $serviceName registration did not go within 30 s." }
            Start-Sleep -Milliseconds 500
        }
    }
    Install = { & (Join-Path $repo 'tools\install.ps1') -PayloadDir $distDir }
    # install.ps1 re-registers the task enabled; on any other way out this puts it back.
    ReleaseDoor = { if ($script:doorHeld) { Enable-ScheduledTask -TaskName $doorTask -ErrorAction Stop | Out-Null } }
    ReadBack = {
        Assert-SameBuild $distDir $installDir
        $t = Get-ScheduledTask -TaskName $doorTask -ErrorAction Stop
        $t | Format-List TaskName, State
        $t.Principal | Format-List UserId, RunLevel, LogonType
        $t.Actions | Format-List Execute, Arguments
        foreach ($p in @('door', 'door\inbox', 'door\outbox', 'door\door.lock')) { Show-Permissions (Join-Path $installDir $p) }
        Get-VersionLine (Join-Path $installDir 'monkmode.exe')
    }
}

# Dot-sourced (the tests): the functions only.
if ($MyInvocation.InvocationName -eq '.') { return }

$isAdmin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole(
    [Security.Principal.WindowsBuiltinRole]::Administrator)

if ($Check -or -not $isAdmin) {
    $readings = Get-Readings $repo
    Show-Readings $readings
    $reasons = @(Get-Refusals $readings)
    if ($reasons.Count -gt 0) { Show-Refusals $reasons 'An install would be REFUSED. Nothing was changed. Blocked by:'; exit 2 }
    Write-Host 'No live block. An install would go ahead.' -ForegroundColor Green
    if ($Check) { exit 0 }
    if ($ElevatedRun) { Write-Host 'This copy did not get administrator rights. Nothing was changed.' -ForegroundColor Red; exit 2 }
    $code = Invoke-ElevatedCopy $PSCommandPath
    if ($code -ne 3) { Write-Host "The elevated install ended with exit $code. Its log: $(Join-Path $PSScriptRoot 'obj\deploy-laptop.log')" }
    exit $code
}

$logDir = Join-Path $PSScriptRoot 'obj'
New-Item -ItemType Directory -Path $logDir -Force | Out-Null
Start-Transcript -Path (Join-Path $logDir 'deploy-laptop.log') -Force | Out-Null
$code = 1
try {
    $code = Invoke-Deploy $deploySteps
    if ($code -eq 0) { Write-Host 'DEPLOY DONE' -ForegroundColor Green }
} catch {
    Write-Host "DEPLOY FAILED: $_" -ForegroundColor Red
} finally {
    Stop-Transcript | Out-Null
}
exit $code
