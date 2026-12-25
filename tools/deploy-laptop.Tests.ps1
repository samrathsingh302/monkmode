# tools\deploy-laptop.Tests.ps1 - Pester 5 suite for deploy-laptop.ps1 (25/12/2026). Values, temp files
# and temp git repos only: the script is dot-sourced for its functions, so nothing here reads or touches
# the real hosts file, registry, services, scheduled tasks or install, and no permission box is raised.
#   cd <repo>   (not -CI: it leaves testResults.xml in the repo, and a dirty repo refuses an install)
#   powershell -NoProfile -ExecutionPolicy Bypass -Command "Import-Module Pester -MinimumVersion 5.0; Invoke-Pester -Path ./tools/deploy-laptop.Tests.ps1 -EnableExit"

BeforeAll {
    . (Join-Path $PSScriptRoot 'deploy-laptop.ps1')
    $script:Tmp = Join-Path ([IO.Path]::GetTempPath()) ('deploy laptop ' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $script:Tmp | Out-Null

    $script:IdleIni = "[Time]`r`nUntil=abc`r`n[Schedule]`r`nSpec=`r`nActiveUntil=x`r`n[Slots]`r`nSlotCount=0`r`nNextSlotId=4`r`n"
    $script:DoorVb = 'Private ReadOnly SiteNames As String() = {"youtube", "whatsapp"}' + "`n" +
                     '    Private Const A As String = "WhatsApp.exe" ''the app' + "`n" + '    Private Const U As String = "web.whatsapp.com"'

    function New-File([string]$Text, [string]$State = 'Text') { [pscustomobject]@{ State = $State; Text = $Text; Error = '' } }
    function New-Config([string]$Text, [string]$State = 'Text', [bool]$ServiceHome = $true, [bool]$HasBackup = $false) {
        [pscustomobject]@{ Path = 'C:\x\monkmode_settings.ini'; State = $State; Text = $Text; Error = ''; ServiceHome = $ServiceHome; HasBackup = $HasBackup }
    }
    # The reasons for an idle laptop with some values swapped. Hosts/Configs/Running may be $null on purpose.
    function Get-Live([hashtable]$Over = @{}) {
        $v = @{ ServiceStatus = 'Stopped'; HostsFile = (New-File "127.0.0.1 localhost`r`n"); Configs = @(New-Config $script:IdleIni); Running = @() }
        foreach ($k in $Over.Keys) { $v[$k] = $Over[$k] }
        , @(Get-LiveBlockReasons @v)
    }
    function New-Readings([hashtable]$Over = @{}) {
        $v = @{ ServiceStatus = 'Stopped'; HostsFile = (New-File 'x'); Configs = @(New-Config $script:IdleIni); Running = @()
                Head = 'aaaa'; HeadLine = 'aaaa x'; DoorSource = $script:DoorVb; Status = @(); HasSdk = $true }
        foreach ($k in $Over.Keys) { $v[$k] = $Over[$k] }
        [pscustomobject]$v
    }
}

AfterAll { Remove-Item -LiteralPath $script:Tmp -Recurse -Force -ErrorAction SilentlyContinue }

Describe 'the live-block decision' {
    It 'passes an idle laptop' { (Get-Live).Count | Should -Be 0 }
    It 'passes a laptop that never armed a block (no service, no config)' {
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @(New-Config $null 'Absent' $false) }).Count | Should -Be 0
    }
    It 'refuses service status <_>' -ForEach @('Running', 'StartPending', 'StopPending', 'Paused', 'Unreadable', 'stopped', '') {
        (Get-Live @{ ServiceStatus = $_ }) -join ';' | Should -Match 'not Stopped'
    }
    It 'refuses the hosts marker, in any case and inside a line' -ForEach @("a`r`n#### MonkMode Entries ####`r`nb", 'x #### monkmode entries #### y') {
        (Get-Live @{ HostsFile = (New-File $_) }) -join ';' | Should -Match 'holds the MonkMode marker'
    }
    It 'refuses a hosts file that is <State>' -ForEach @(@{ State = 'Absent' }, @{ State = 'Unreadable' }, @{ State = 'odd' }) {
        (Get-Live @{ HostsFile = (New-File $null $State) }) -join ';' | Should -Match 'hosts file could not be read'
    }
    It 'refuses hosts text with NULs (UTF-16 with no mark), and no hosts record at all' {
        $wide = -join ('#### MonkMode Entries ####'.ToCharArray() | ForEach-Object { "$_`0" })
        (Get-Live @{ HostsFile = (New-File $wide) }) -join ';' | Should -Match 'hosts file could not be read'
        (Get-Live @{ HostsFile = $null }) -join ';' | Should -Match 'hosts file could not be read'
    }
    It 'refuses SlotCount <Value>' -ForEach @(@{ Value = '1' }, @{ Value = '-1' }, @{ Value = '' }, @{ Value = 'abc' }, @{ Value = '00' }, @{ Value = '0x' }) {
        (Get-Live @{ Configs = @(New-Config ($script:IdleIni -replace 'SlotCount=0', "SlotCount=$Value")) }) -join ';' | Should -Match 'not 0'
    }
    It 'refuses a config whose SlotCount is missing, twice, commented out or in another section' -ForEach @(
        @{ From = "SlotCount=0`r`n"; To = '' }
        @{ From = "SlotCount=0`r`n"; To = "SlotCount=0`r`nSlotCount=2`r`n" }
        @{ From = 'SlotCount=0'; To = ';SlotCount=0' }
        @{ From = '[Slots]'; To = '[Other]' }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace($From, $To)) }) -join ';' | Should -Match 'SlotCount lines, not one'
    }
    It 'refuses a schedule that is set, missing or there twice' -ForEach @(
        @{ To = "Spec=mon 09:00-17:00`r`n"; Why = 'schedule Spec set' }
        @{ To = ''; Why = 'Spec lines, not one' }
        @{ To = "Spec=`r`nSpec=x`r`n"; Why = 'Spec lines, not one' }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace("Spec=`r`n", $To)) }) -join ';' | Should -Match $Why
    }
    It 'refuses a config that is unreadable, empty or holds NULs' {
        (Get-Live @{ Configs = @(New-Config $null 'Unreadable') }) -join ';' | Should -Match 'could not be read'
        (Get-Live @{ Configs = @(New-Config '') }) -join ';' | Should -Match 'SlotCount lines, not one'
        (Get-Live @{ Configs = @(New-Config "$($script:IdleIni)`0") }) -join ';' | Should -Match 'could not be read'
    }
    It 'refuses a missing config where the service lives, or where its backup is' {
        (Get-Live @{ Configs = @(New-Config $null 'Absent' $true) }) -join ';' | Should -Match 'service runs from that folder'
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @(New-Config $null 'Absent' $false $true) }) -join ';' | Should -Match 'its backup is there'
    }
    It 'refuses when the registered service has no known folder, and when no config was looked at' {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni 'Text' $false) }) -join ';' | Should -Match 'its folder could not be read'
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = $null }) -join ';' | Should -Match 'no config location'
    }
    It 'refuses when the SECOND config is armed' {
        (Get-Live @{ Configs = @((New-Config $script:IdleIni), (New-Config ($script:IdleIni -replace 'SlotCount=0', 'SlotCount=1') 'Text' $false)) }).Count | Should -Be 1
    }
    It 'refuses a running MonkMode program, and a program list that could not be read' {
        (Get-Live @{ Running = @('mm_guard') }) -join ';' | Should -Match 'MonkMode is running \(mm_guard\)'
        (Get-Live @{ Running = $null }) -join ';' | Should -Match 'could not be listed'
    }
    It 'refuses when every value is missing' { @(Get-LiveBlockReasons $null $null $null $null).Count | Should -BeGreaterThan 3 }
}

Describe 'the source decision' {
    It 'passes a clean repo whose door knows whatsapp' { @(Get-SourceReasons 'aaaa' $script:DoorVb @()).Count | Should -Be 0 }
    It 'refuses a door that names whatsapp only in a comment, or only as whatsapp.exe' -ForEach @(
        '    '' "whatsapp" "WhatsApp.exe" "web.whatsapp.com"'
        'x = "a" '' "whatsapp"'
        '{"whatsapp.exe", "WhatsApp"}') {
        @(Get-SourceReasons 'aaaa' $_ @()) -join ';' | Should -Match 'does not know whatsapp'
    }
    It 'refuses a door that lacks one of the fixed values' {
        @(Get-SourceReasons 'aaaa' ($script:DoorVb -replace 'web\.whatsapp\.com', 'whatsapp.com') @()) -join ';' | Should -Match 'lacks web\.whatsapp\.com'
    }
    It 'refuses the door of today''s base in this repo (4740f50)' {
        $old = Get-GitLines (Split-Path $PSScriptRoot -Parent) @('show', '4740f50:MonkMode/ArmDoor.vb')
        $old.Count | Should -BeGreaterThan 100
        @(Get-SourceReasons 'aaaa' ($old -join "`n") @()) -join ';' | Should -Match 'does not know whatsapp'
    }
    It 'refuses a dirty repo, and anything git could not say' {
        @(Get-SourceReasons 'aaaa' $script:DoorVb @(' M MonkMode/ArmDoor.vb')) -join ';' | Should -Match 'uncommitted changes.*ArmDoor'
        @(Get-SourceReasons 'aaaa' $script:DoorVb $null) -join ';' | Should -Match 'whether the repo is clean'
        @(Get-SourceReasons 'aaaa' $null @()) -join ';' | Should -Match 'could not be read at HEAD'
        @(Get-SourceReasons $null $null $null) -join ';' | Should -Match "repo's HEAD"
    }
    It 'refuses with no SDK to build with' {
        @(Get-Refusals (New-Readings)).Count | Should -Be 0
        @(Get-Refusals (New-Readings @{ HasSdk = $false })) -join ';' | Should -Match 'SDK'
    }
}

Describe 'readings from files' {
    It 'tells text, absent and unreadable apart' {
        $f = Join-Path $script:Tmp 'a.txt'
        [IO.File]::WriteAllText($f, 'hello')
        (Read-TextFile $f).Text | Should -Be 'hello'
        (Read-TextFile (Join-Path $script:Tmp 'none.txt')).State | Should -Be 'Absent'
        (Read-TextFile (Join-Path $script:Tmp 'nodir\none.txt')).State | Should -Be 'Absent'
        $held = [IO.File]::Open($f, 'Open', 'ReadWrite', 'None')
        try { $r = Read-TextFile $f } finally { $held.Dispose() }
        $r.State | Should -Be 'Unreadable'
        $r.Error | Should -Not -BeNullOrEmpty
    }
    It 'says an administrator is needed when access is denied (a folder in the file''s place)' {
        $r = Read-TextFile $script:Tmp
        $r.State | Should -Be 'Unreadable'
        $r.Error | Should -Match 'needs an administrator'
    }
    It 'reads each folder once, marks the service''s own and sees a backup' {
        $a = Join-Path $script:Tmp 'a'; $b = Join-Path $script:Tmp 'b'
        New-Item -ItemType Directory -Path $a, $b | Out-Null
        [IO.File]::WriteAllText((Join-Path $a 'monkmode_settings.ini'), $script:IdleIni)
        [IO.File]::WriteAllText((Join-Path $b 'monkmode_settings.ini.bak'), 'x')
        $c = @(Read-Configs @($a, $b) ($a.ToUpperInvariant() + '\'))
        $c.Count | Should -Be 2
        ($c | Where-Object { $_.State -eq 'Text' }).ServiceHome | Should -BeTrue
        ($c | Where-Object { $_.State -eq 'Absent' }).HasBackup | Should -BeTrue
        @(Get-LiveBlockReasons 'Stopped' (New-File 'x') $c @()) -join ';' | Should -Match 'its backup is there'
    }
    It 'finds the service folder: <Image>' -ForEach @(
        @{ Image = '"C:\Program Files\MonkMode\MonkMode_srv.exe"'; Folder = 'C:\Program Files\MonkMode' }
        @{ Image = 'D:\mm\MonkMode_srv.exe -x'; Folder = 'D:\mm' }
        @{ Image = 'MonkMode_srv.exe'; Folder = $null }
        @{ Image = ''; Folder = $null }) {
        Get-ImageFolder $Image | Should -Be $Folder
    }
    It 'finds the door words in a dll only as whole literals' {
        $lit = { param($w) [byte[]](@($w.Length * 2 + 1) + [Text.Encoding]::Unicode.GetBytes($w) + 0) }
        $good = Join-Path $script:Tmp 'good.dll'; $bad = Join-Path $script:Tmp 'bad.dll'
        [IO.File]::WriteAllBytes($good, [byte[]](@(7, 7, 7) + (& $lit 'whatsapp') + (& $lit 'WhatsApp.exe') + (& $lit 'web.whatsapp.com')))
        [IO.File]::WriteAllBytes($bad, [byte[]](@(7) + (& $lit 'whatsapp.exe') + (& $lit 'WhatsApp.exe') + (& $lit 'web.whatsapp.com')))
        Test-DllDoorWords $good | Should -BeTrue
        Test-DllDoorWords $bad | Should -BeFalse
    }
    It 'reads HEAD and a clean or dirty tree from git, and $null outside a repo' {
        $repo = Join-Path $script:Tmp 'repo'; $plain = Join-Path $script:Tmp 'plain'
        New-Item -ItemType Directory -Path $repo, $plain | Out-Null
        $ErrorActionPreference = 'Continue'
        & git init -q $repo
        & git -C $repo -c user.name=t -c user.email=t@t -c commit.gpgsign=false -c core.hooksPath=none commit -q --allow-empty -m x
        (Get-GitLines $repo @('rev-parse', 'HEAD'))[0] | Should -Match '^[0-9a-f]{40}$'
        $clean = Get-GitLines $repo @('status', '--porcelain')
        $null -eq $clean | Should -BeFalse
        $clean.Count | Should -Be 0
        [IO.File]::WriteAllText((Join-Path $repo 'new.vb'), 'x')
        (Get-GitLines $repo @('status', '--porcelain')).Count | Should -Be 1
        $null -eq (Get-GitLines $plain @('rev-parse', 'HEAD')) | Should -BeTrue
    }
    It 'keeps its log out of git' {
        & git -C (Split-Path $PSScriptRoot -Parent) check-ignore -q tools/obj/deploy-laptop.log
        $LASTEXITCODE | Should -Be 0
    }
}

Describe 'the order of an install' {
    BeforeAll {
        # Fake steps that record their names. $Reads: what each Read gives, in turn. $Fail: a step that throws.
        function Invoke-Fake([object[]]$Reads, [string]$Fail = '') {
            $script:Did = New-Object Collections.ArrayList
            $script:Reads = $Reads; $script:ReadNo = 0; $script:Fail = $Fail
            $steps = @{ Read = { [void]$script:Did.Add('Read'); $script:Reads[$script:ReadNo]; $script:ReadNo++ } }
            foreach ($n in 'Build', 'HoldDoor', 'RemoveService', 'Install', 'ReleaseDoor', 'ReadBack') {
                $steps[$n] = [scriptblock]::Create("[void]`$script:Did.Add('$n'); 'noise'; if (`$script:Fail -eq '$n') { throw 'boom' }")
            }
            Invoke-Deploy $steps
        }
    }
    It 'reads, builds, holds the door, reads again, then changes things' {
        Invoke-Fake @((New-Readings), (New-Readings)) | Should -Be 0
        $script:Did -join ' ' | Should -Be 'Read Build HoldDoor Read RemoveService Install ReleaseDoor ReadBack'
    }
    It 'does not remove a service that is not there' {
        $r = New-Readings @{ ServiceStatus = 'Absent' }
        Invoke-Fake @($r, $r) | Should -Be 0
        $script:Did -join ' ' | Should -Not -Match 'RemoveService'
    }
    It 'does nothing at all when the first readings refuse' {
        Invoke-Fake @((New-Readings @{ ServiceStatus = 'Running' })) | Should -Be 2
        $script:Did -join ' ' | Should -Be 'Read'
    }
    It 'stops before the first change when a block goes live, or HEAD moves, during the build' -ForEach @(
        @{ Over = @{ ServiceStatus = 'Running' } }, @{ Over = @{ Running = @('monkmode') } }, @{ Over = @{ Head = 'bbbb' } }) {
        Invoke-Fake @((New-Readings), (New-Readings $Over)) | Should -Be 2
        $script:Did -join ' ' | Should -Be 'Read Build HoldDoor Read ReleaseDoor'
    }
    It 'changes nothing when the build fails' {
        { Invoke-Fake @((New-Readings), (New-Readings)) 'Build' } | Should -Throw 'boom'
        $script:Did -join ' ' | Should -Be 'Read Build'
    }
    It 'puts the door back when <_> fails' -ForEach @('HoldDoor', 'RemoveService', 'Install') {
        { Invoke-Fake @((New-Readings), (New-Readings)) $_ } | Should -Throw 'boom'
        $script:Did[-1] | Should -Be 'ReleaseDoor'
    }
    It 'is not a success when the installed files are not the build''s' {
        $a = Join-Path $script:Tmp 'built'; $b = Join-Path $script:Tmp 'inst'
        New-Item -ItemType Directory -Path $a, $b | Out-Null
        foreach ($n in $productExes) { foreach ($d in $a, $b) { [IO.File]::WriteAllText((Join-Path $d "$n.dll"), $n) } }
        { Assert-SameBuild $a $b } | Should -Not -Throw
        [IO.File]::WriteAllText((Join-Path $b 'monkmode.dll'), 'old')
        { Assert-SameBuild $a $b } | Should -Throw '*monkmode.dll is not the one just built*'
        Remove-Item -LiteralPath (Join-Path $b 'monkmode.dll')
        { Assert-SameBuild $a $b } | Should -Throw
        Remove-Item -LiteralPath (Join-Path $a 'monkmode.dll')     # neither there: not "equal"
        { Assert-SameBuild $a $b } | Should -Throw
    }
}

Describe 'the permission box' {
    It 'asks once, for this script, as administrator' {
        $script:Asked = @()
        Invoke-ElevatedCopy 'C:\a b\deploy.ps1' { param($i) $script:Asked += $i; throw (New-Object ComponentModel.Win32Exception 1223) } | Should -Be 3
        $script:Asked.Count | Should -Be 1
        $script:Asked[0].Verb | Should -Be 'runas'
        $script:Asked[0].Arguments | Should -Match ([regex]::Escape('-File "C:\a b\deploy.ps1" -ElevatedRun'))
    }
    It 'fails, not declines, on any other error' {
        { Invoke-ElevatedCopy 'x.ps1' { throw (New-Object ComponentModel.Win32Exception 5) } } | Should -Throw
    }
    It 'returns the copy''s own exit code (a real child, not elevated, no window)' {
        $child = Join-Path $script:Tmp 'child copy.ps1'
        [IO.File]::WriteAllText($child, 'param([switch]$ElevatedRun) if ($ElevatedRun) { exit 7 } exit 8')
        Invoke-ElevatedCopy $child { param($i) $i.Verb = ''; $i.UseShellExecute = $false; $i.CreateNoWindow = $true; [Diagnostics.Process]::Start($i) } | Should -Be 7
    }
}
