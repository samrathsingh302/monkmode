# tools\deploy-laptop.Tests.ps1 - Pester 5 suite for deploy-laptop.ps1 (25/12/2026). Values, temp files
# and temp git repos only: the script is dot-sourced for its functions, so nothing here reads or touches
# the real hosts file, registry, services, scheduled tasks or install, and no permission box is raised.
#   cd <repo>   (not -CI: it leaves testResults.xml in the repo, and a dirty repo refuses an install)
#   powershell -NoProfile -ExecutionPolicy Bypass -Command "Import-Module Pester -MinimumVersion 5.0; Invoke-Pester -Path ./tools/deploy-laptop.Tests.ps1 -EnableExit"

BeforeAll {
    . (Join-Path $PSScriptRoot 'deploy-laptop.ps1')
    $script:Tmp = Join-Path ([IO.Path]::GetTempPath()) ('deploy laptop ' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $script:Tmp | Out-Null

    # Idle fields after PersistZeroSlotConfigAt / NeutraliseV9Residual and MarkDoneAt
    # (Service1.vb). Leave out machine-specific encrypted fields and the MAC.
    $script:IdleIni = @(
        '[Process]', 'List=null'
        '[User]', 'CustomSites=null', 'Done=yes'
        '[Time]', 'CoolOffUntil='
        '[Slots]', 'SlotCount=0', 'NextSlotId=4'
        '[Guard]', 'HoldUntil=', 'ArmedCount=0'
        '[Schedule]', 'Spec=', 'ActiveUntil=', ''
    ) -join "`r`n"
    $script:WindowIni = $script:IdleIni.Replace('ActiveUntil=', 'ActiveUntil=YWJjZGVmZ2hpamtsbW5vcA==')
    # The four lines piece A's ArmDoor.vb arms WhatsApp with, as they stand there (ce68f67).
    $script:DoorVb = @(
        "    ' a comment"
        '    Private Const WhatsAppName As String = "whatsapp"'
        '    Private ReadOnly SiteNames As String() = {"snapchat", "tiktok", "instagram", "reddit", "x", "youtube", WhatsAppName}'
        '    Private Const WhatsAppApps As String = "WhatsApp.exe,WhatsApp.Root.exe"'
        '    Private Const WhatsAppUrls As String = "web.whatsapp.com"'
    ) -join "`n"

    function New-File([string]$Text, [string]$State = 'Text') { [pscustomobject]@{ State = $State; Text = $Text; Error = '' } }
    function New-Config([string]$Text, [string]$State = 'Text', [bool]$ServiceHome = $true, [bool]$HasBackup = $false, [bool]$InstallHome = $true) {
        [pscustomobject]@{ Path = 'C:\x\monkmode_settings.ini'; State = $State; Text = $Text; Error = ''; ServiceHome = $ServiceHome; HasBackup = $HasBackup; InstallHome = $InstallHome }
    }
    # The reasons for an idle laptop with some values swapped. Hosts/Configs/Running may be $null on purpose.
    function Get-Live([hashtable]$Over = @{}) {
        $v = @{ ServiceStatus = 'Stopped'; HostsFile = (New-File "127.0.0.1 localhost`r`n"); Configs = @(New-Config $script:IdleIni); Running = @(); InstallFolder = 'There' }
        foreach ($k in $Over.Keys) { $v[$k] = $Over[$k] }
        , @(Get-LiveBlockReasons @v)
    }
    function New-Readings([hashtable]$Over = @{}) {
        $v = @{ ServiceStatus = 'Stopped'; HostsFile = (New-File 'x'); Configs = @(New-Config $script:IdleIni); Running = @(); InstallFolder = 'There'
                Head = 'aaaa'; HeadLine = 'aaaa x'; PieceA = 'yes'; DoorSource = $script:DoorVb; Status = @(); HasSdk = $true }
        foreach ($k in $Over.Keys) { $v[$k] = $Over[$k] }
        [pscustomobject]$v
    }
}

AfterAll { Remove-Item -LiteralPath $script:Tmp -Recurse -Force -ErrorAction SilentlyContinue }

Describe 'the live-block decision' {
    It 'passes an idle laptop' { (Get-Live).Count | Should -Be 0 }
    It 'passes an interrupted install: the service is gone, its config reads clean' {
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @(New-Config $script:IdleIni 'Text' $false) }).Count | Should -Be 0
    }
    It 'passes no service and no config only where there is no install folder at all' {
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @(New-Config $null 'Absent' $false); InstallFolder = 'Absent' }).Count | Should -Be 0
    }
    It 'refuses no service and no config when the install folder reads <_>' -ForEach @('There', 'Unreadable', 'absent', '') {
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @(New-Config $null 'Absent' $false); InstallFolder = $_ }) -join ';' | Should -Match 'install folder'
    }
    It 'refuses folder state <_> even with a readable idle config in the stopped service home' -ForEach @('Unreadable', 'unknown', '') {
        (Get-Live @{ InstallFolder = $_ }) -join ';' | Should -Match 'install folder .*could not be read'
    }
    It 'refuses an unreadable install folder even during an interrupted install' {
        (Get-Live @{ InstallFolder = 'Unreadable'; ServiceStatus = 'Absent'; Configs = @(New-Config $script:IdleIni 'Text' $false) }) -join ';' | Should -Match 'install folder'
    }
    It 'does not let a clean config elsewhere stand in for the install folder''s missing one' {
        $dist = New-Config $script:IdleIni 'Text' $false $false $false
        (Get-Live @{ ServiceStatus = 'Absent'; Configs = @((New-Config $null 'Absent' $false), $dist) }) -join ';' | Should -Match 'install folder'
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
    It 'refuses a counted <Name> slot even with no global schedule' -ForEach @(
        @{ Name = 'running'; Fields = 'Until=YWJjZA==' }
        @{ Name = 'pending'; Fields = "StartAt=YWJjZA==`r`nUntil=" }
        @{ Name = 'scheduled'; Fields = 'ScheduleSpec=v2;12345:0900-1700;sites=x.com;apps=' }) {
        $ini = $script:IdleIni.Replace('SlotCount=0', 'SlotCount=1') + "[Slot1]`r`nId=3`r`n$Fields`r`n"
        (Get-Live @{ Configs = @(New-Config $ini) }) -join ';' | Should -Match "SlotCount '1'"
    }
    It 'refuses a config whose SlotCount is missing, twice, commented out or in another section' -ForEach @(
        @{ From = "SlotCount=0`r`n"; To = '' }
        @{ From = "SlotCount=0`r`n"; To = "SlotCount=0`r`nSlotCount=2`r`n" }
        @{ From = 'SlotCount=0'; To = ';SlotCount=0' }
        @{ From = 'SlotCount=0'; To = '#SlotCount=0' }
        @{ From = '[Slots]'; To = '[Other]' }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace($From, $To)) }) -join ';' | Should -Match 'SlotCount lines, not one'
    }
    # The service's reader (IniFile.vb) ends a line at CRLF, LF or a CR alone, and its last value wins.
    It 'sees an armed config behind a lone CR: <Name>' -ForEach @(
        @{ Name = 'SlotCount'; From = "NextSlotId=4"; To = "NextSlotId=4`rSlotCount=1"; Why = '2 SlotCount lines' }
        @{ Name = 'SlotCount in a second [Slots]'; From = "NextSlotId=4"; To = "NextSlotId=4`r[Slots]`rSlotCount=1"; Why = '2 SlotCount lines' }
        @{ Name = 'Spec'; From = "ActiveUntil="; To = "ActiveUntil=`rSpec=mon 09:00-17:00"; Why = '2 schedule Spec lines' }
        @{ Name = 'Spec in a second [Schedule]'; From = "NextSlotId=4"; To = "NextSlotId=4`r[ schedule ]`rspec =x"; Why = '2 schedule Spec lines' }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace($From, $To)) }) -join ';' | Should -Match $Why
    }
    It 'reads an idle config the same with every line ending the service takes' -ForEach @(@{ End = "`n" }, @{ End = "`r" }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace("`r`n", $End)) }).Count | Should -Be 0
    }
    It 'keeps a value as it stands, as the service does: a Spec of one space is not empty' {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace('Spec=', 'Spec= ')) }) -join ';' | Should -Match 'schedule Spec set'
    }
    It 'refuses a character the two readers could treat differently: <Name>' -ForEach @(
        @{ Name = 'a soft hyphen before a section'; From = 'NextSlotId=4'; To = "$([char]0xAD)[Other]`r`nSlotCount=1" }
        @{ Name = 'a zero-width space after the 0'; From = 'SlotCount=0'; To = "SlotCount=0$([char]0x200B)" }
        @{ Name = 'a zero-width space as the Spec'; From = 'Spec='; To = "Spec=$([char]0x200B)" }
        @{ Name = 'a Kelvin sign, which is a k when case is ignored'; From = 'NextSlotId=4'; To = "NextSlotId=4$([char]0x212A)" }
        @{ Name = 'a vertical tab'; From = 'NextSlotId=4'; To = "NextSlotId=4$([char]0x0B)SlotCount=1" }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace($From, $To)) }) -join ';' | Should -Match 'may read differently'
    }
    It 'finds the hosts marker whatever ends its line' -ForEach @("127.0.0.1 a`r#### MonkMode Entries ####`rb", "#### MonkMode Entries ####", "a`n#### MonkMode Entries ####`n") {
        (Get-Live @{ HostsFile = (New-File $_) }) -join ';' | Should -Match 'holds the MonkMode marker'
    }
    It 'refuses a schedule that is set, missing or there twice' -ForEach @(
        @{ To = "Spec=v2;12345:0900-1700;sites=x.com;apps=`r`n"; Why = 'schedule Spec set' }
        @{ To = ''; Why = 'Spec lines, not one' }
        @{ To = "Spec=`r`nSpec=x`r`n"; Why = 'Spec lines, not one' }) {
        (Get-Live @{ Configs = @(New-Config $script:IdleIni.Replace("Spec=`r`n", $To)) }) -join ';' | Should -Match $Why
    }
    It 'allows an omitted ActiveUntil before any window has opened, with zero slots and an empty Spec' {
        $ini = $script:IdleIni.Replace("ActiveUntil=`r`n", '')
        (Get-Live @{ Configs = @(New-Config $ini) }).Count | Should -Be 0
    }
    It 'refuses a window after schedule clear with zero slots and no running service' {
        $why = (Get-Live @{ Configs = @(New-Config $script:WindowIni) }) -join ';'
        $why | Should -Match 'ActiveUntil is set.*Wait for the service to clear it\. Never edit the file'
    }
    It 'refuses an open window with an unreadable HighWater' {
        $ini = $script:WindowIni.Replace('[Time]', "[Time]`r`nHighWater=garbled")
        (Get-Live @{ Configs = @(New-Config $ini) }) -join ';' | Should -Match 'ActiveUntil is set'
    }
    It 'refuses a recurring schedule between windows, including before the first window' {
        $ini = $script:IdleIni.Replace('Spec=', 'Spec=v2;12345:0900-1700;sites=x.com;apps=')
        foreach ($text in $ini, $ini.Replace("ActiveUntil=`r`n", '')) {
            (Get-Live @{ Configs = @(New-Config $text) }) -join ';' | Should -Match 'schedule Spec set'
        }
    }
    It 'refuses <Name> without trying to decide expiry itself' -ForEach @(
        @{ Name = 'garbled deadline'; Value = 'not a date or ciphertext' }
        @{ Name = 'apparently expired deadline'; Value = '1970-01-01 00:00:00' }
        @{ Name = 'one space'; Value = ' ' }
        @{ Name = 'one tab'; Value = "`t" }
        @{ Name = 'padded key and opaque value'; Value = 'x==' }) {
        $ini = $script:IdleIni.Replace('ActiveUntil=', " activeuntil =$Value")
        (Get-Live @{ Configs = @(New-Config $ini) }) -join ';' | Should -Match 'ActiveUntil is set'
    }
    It 'refuses repeated ActiveUntil even if the last line is empty' -ForEach @(
        @{ Lines = "ActiveUntil=`r`nActiveUntil=" }
        @{ Lines = "ActiveUntil=x`r[ schedule ]`rACTIVEUNTIL=" }
        @{ Lines = "ActiveUntil=`nActiveUntil=x" }) {
        $ini = $script:IdleIni.Replace('ActiveUntil=', $Lines)
        (Get-Live @{ Configs = @(New-Config $ini) }) -join ';' | Should -Match 'ActiveUntil is repeated'
    }
    It 'refuses a window in the second config even when the first is idle' {
        $dist = New-Config $script:WindowIni 'Text' $false $false $false
        (Get-Live @{ Configs = @((New-Config $script:IdleIni), $dist) }) -join ';' | Should -Match 'ActiveUntil is set'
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
    It 'requires the reviewed Piece A commit' {
        $pieceACommit | Should -BeExactly 'ce68f6780c4e853f6eeb825b20415b9315c3e832'
        @(Get-SourceReasons 'aaaa' $script:DoorVb @() 'yes').Count | Should -Be 0
    }
    It 'refuses declarations and the old cap when ancestry is <State>' -ForEach @(
        @{ State = 'no'; Why = 'does not contain Piece A' }
        @{ State = 'unreadable'; Why = 'could not verify' }
        @{ State = $null; Why = 'could not verify' }) {
        $partial = $script:DoorVb + "`n    Private Const MaxWords As Integer = 7"
        Test-SourceDoor $partial | Should -BeTrue
        @(Get-Refusals (New-Readings @{ DoorSource = $partial; PieceA = $State })) -join ';' | Should -Match $Why
    }
    It 'refuses a door with <Name>' -ForEach @(
        @{ Name = 'no whatsapp name'; From = 'As String = "whatsapp"'; To = 'As String = "whatsapp.exe"' }
        @{ Name = 'the name left out of its table'; From = ', WhatsAppName}'; To = '}' }
        @{ Name = 'the name in the table only in a comment'; From = ', WhatsAppName}'; To = "} ' , WhatsAppName}" }
        @{ Name = 'the name in the table only as text'; From = ', WhatsAppName}'; To = ', "WhatsAppName"}' }
        @{ Name = 'no fixed app names'; From = 'Private Const WhatsAppApps'; To = "' Private Const WhatsAppApps" }
        @{ Name = 'one app name of the two'; From = 'WhatsApp.exe,WhatsApp.Root.exe'; To = 'WhatsApp.exe' }
        @{ Name = 'no fixed web page'; From = 'Private Const WhatsAppUrls'; To = "' Private Const WhatsAppUrls" }
        @{ Name = 'another web page'; From = '"web.whatsapp.com"'; To = '"whatsapp.com"' }) {
        $door = $script:DoorVb.Replace($From, $To)
        $door | Should -Not -BeExactly $script:DoorVb
        @(Get-SourceReasons 'aaaa' $door @() 'yes') -join ';' | Should -Match 'lacks the expected WhatsApp declarations'
    }
    It 'refuses an empty door file' { @(Get-SourceReasons 'aaaa' '' @() 'yes') -join ';' | Should -Match 'lacks the expected WhatsApp declarations' }
    It 'refuses the old door with a line that only refuses whatsapp' {
        $old = (Get-GitLines (Split-Path $PSScriptRoot -Parent) @('show', '4740f50:MonkMode/ArmDoor.vb')) -join "`n"
        $check = '            If Array.IndexOf(SiteNames, w) < 0 Then'
        $old.Contains($check) | Should -BeTrue
        $door = $old.Replace($check, '            If w = "whatsapp" Then Return Refuse("an unknown site name")' + "`n" + $check)
        @(Get-SourceReasons 'aaaa' $door @() 'yes') -join ';' | Should -Match 'lacks the expected WhatsApp declarations'
    }
    It 'refuses the door of today''s base in this repo (4740f50)' {
        $old = Get-GitLines (Split-Path $PSScriptRoot -Parent) @('show', '4740f50:MonkMode/ArmDoor.vb')
        $old.Count | Should -BeGreaterThan 100
        @(Get-SourceReasons 'aaaa' ($old -join "`n") @() 'yes') -join ';' | Should -Match 'lacks the expected WhatsApp declarations'
    }
    It 'refuses a dirty repo, and anything git could not say' {
        @(Get-SourceReasons 'aaaa' $script:DoorVb @(' M MonkMode/ArmDoor.vb') 'yes') -join ';' | Should -Match 'uncommitted changes.*ArmDoor'
        @(Get-SourceReasons 'aaaa' $script:DoorVb $null 'yes') -join ';' | Should -Match 'whether the repo is clean'
        @(Get-SourceReasons 'aaaa' $null @() 'yes') -join ';' | Should -Match 'could not be read at HEAD'
        @(Get-SourceReasons $null $null $null $null) -join ';' | Should -Match "repo's HEAD"
    }
    It 'wants a .NET 10 or later SDK: <Name>' -ForEach @(
        @{ Name = 'one line of 8.0'; Lines = '8.0.410 [C:\dotnet\sdk]'; Want = $false }
        @{ Name = 'one line of 10.0'; Lines = '10.0.400 [C:\dotnet\sdk]'; Want = $true }
        @{ Name = '8.0 then 10.0'; Lines = @('8.0.422 [C:\d\sdk]', '10.0.400 [C:\d\sdk]'); Want = $true }
        @{ Name = '8.0 and 9.0'; Lines = @('8.0.422 [C:\d\sdk]', '9.0.100 [C:\10.0\sdk]'); Want = $false }
        @{ Name = 'one line of 11.0'; Lines = '11.0.100-preview.1 [C:\d\sdk]'; Want = $true }
        @{ Name = 'a path with spaces'; Lines = '10.0.400 [C:\Program Files\dotnet\sdk]'; Want = $true }
        @{ Name = 'bad version'; Lines = '10.bad'; Want = $false }
        @{ Name = 'missing patch'; Lines = '10.0 [C:\d\sdk]'; Want = $false }
        @{ Name = 'missing directory'; Lines = '10.0.400'; Want = $false }
        @{ Name = 'empty directory'; Lines = '10.0.400 []'; Want = $false }
        @{ Name = 'trailing noise'; Lines = '10.0.400 [C:\d\sdk] bad'; Want = $false }
        @{ Name = 'overflow'; Lines = '999999999999.0.400 [C:\d\sdk]'; Want = $false }
        @{ Name = 'patch overflow'; Lines = '10.0.999999999999 [C:\d\sdk]'; Want = $false }
        @{ Name = 'unexpected first line'; Lines = @('warning', '10.0.400 [C:\d\sdk]'); Want = $false }
        @{ Name = 'unexpected last line'; Lines = @('10.0.400 [C:\d\sdk]', '10.bad'); Want = $false }
        @{ Name = 'blank last line'; Lines = @('10.0.400 [C:\d\sdk]', ''); Want = $false }
        @{ Name = 'no lines'; Lines = @(); Want = $false }
        @{ Name = 'nothing at all'; Lines = $null; Want = $false }) {
        Test-SdkLines $Lines 0 | Should -BeExactly $Want
    }
    It 'refuses a compatible listing without a successful exit' {
        Test-SdkLines '10.0.400 [C:\dotnet\sdk]' 1 | Should -BeFalse
        Test-SdkLines '10.0.400 [C:\dotnet\sdk]' $null | Should -BeFalse
    }
    It 'only tries the next dotnet after a successful empty listing: <Name>' -ForEach @(
        @{ Name = 'runtime only'; Line = ''; Code = 0; Want = $true }
        @{ Name = 'incompatible SDK'; Line = '8.0.410 [C:\d\sdk]'; Code = 0; Want = $false }
        @{ Name = 'failed after valid output'; Line = '10.0.400 [C:\d\sdk]'; Code = 1; Want = $false }
        @{ Name = 'failed without output'; Line = ''; Code = 1; Want = $false }
        @{ Name = 'unknown output'; Line = 'unrecognised'; Code = 0; Want = $false }) {
        $first = Join-Path $script:Tmp 'first.cmd'
        $second = Join-Path $script:Tmp 'second.cmd'
        $output = if ($Line) { "@echo $Line" } else { '' }
        [IO.File]::WriteAllText($first, "$output`r`n@exit /b $Code`r`n")
        [IO.File]::WriteAllText($second, "@echo 10.0.400 [C:\d\sdk]`r`n@exit /b 0`r`n")
        Test-BuildSdk @($first, $second) | Should -BeExactly $Want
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
    It 'refuses a folder read that fails even when the config was readable' {
        # A NUL makes GetAttributes fail without needing to change the temporary folder ACL.
        $folder = Get-FolderState "$script:Tmp`0"
        $folder | Should -BeExactly 'Unreadable'
        (Get-Live @{ InstallFolder = $folder }) -join ';' | Should -Match 'install folder .*could not be read'
    }
    It 'tells an install folder that is not there from one it may not look at' {
        $top = Join-Path $script:Tmp 'shut'; $in = Join-Path $top 'MonkMode'
        New-Item -ItemType Directory -Path $in | Out-Null
        Get-FolderState $in | Should -BeExactly 'There'
        Get-FolderState (Join-Path $top 'none') | Should -BeExactly 'Absent'
        Get-FolderState (Join-Path $top 'none\MonkMode') | Should -BeExactly 'Absent'
        # Deny this user both ways Windows has of answering: the folder itself, and its parent's list.
        $me = [Security.Principal.WindowsIdentity]::GetCurrent().User
        foreach ($d in $in, $top) {
            $acl = New-Object Security.AccessControl.DirectorySecurity
            $acl.SetAccessRuleProtection($true, $false)
            $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($me, 'ReadAndExecute', 'Deny')))
            [IO.Directory]::SetAccessControl($d, $acl)
        }
        try { $state = Get-FolderState $in }
        finally {
            foreach ($d in $top, $in) {
                $acl = New-Object Security.AccessControl.DirectorySecurity
                $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule($me, 'FullControl', 'Allow')))
                [IO.Directory]::SetAccessControl($d, $acl)
            }
        }
        $state | Should -BeExactly 'Unreadable'
    }
    It 'reads each folder once, marks the service''s own and sees a backup' {
        $a = Join-Path $script:Tmp 'a'; $b = Join-Path $script:Tmp 'b'
        New-Item -ItemType Directory -Path $a, $b | Out-Null
        [IO.File]::WriteAllText((Join-Path $a 'monkmode_settings.ini'), $script:IdleIni)
        [IO.File]::WriteAllText((Join-Path $b 'monkmode_settings.ini.bak'), 'x')
        $installDir = $b
        $c = @(Read-Configs @($a, $b) ($a.ToUpperInvariant() + '\'))
        $c.Count | Should -Be 2
        ($c | Where-Object { $_.State -eq 'Text' }).ServiceHome | Should -BeTrue
        ($c | Where-Object { $_.State -eq 'Absent' }).HasBackup | Should -BeTrue
        ($c | Where-Object { $_.InstallHome }).State | Should -Be 'Absent'
        @(Get-LiveBlockReasons 'Stopped' (New-File 'x') $c @() 'There') -join ';' | Should -Match 'its backup is there'
    }
    It 'finds the service folder: <Image>' -ForEach @(
        @{ Image = '"C:\Program Files\MonkMode\MonkMode_srv.exe"'; Folder = 'C:\Program Files\MonkMode' }
        @{ Image = 'D:\mm\MonkMode_srv.exe -x'; Folder = 'D:\mm' }
        @{ Image = 'MonkMode_srv.exe'; Folder = $null }
        @{ Image = ''; Folder = $null }) {
        Get-ImageFolder $Image | Should -Be $Folder
    }
    Context 'a built door' {
        BeforeAll {
            function New-Dll([string[]]$Literals) {
                $f = Join-Path $script:Tmp ([guid]::NewGuid().ToString('N') + '.dll')
                $b = @(7, 7, 7)
                foreach ($w in $Literals) { $b += @($w.Length * 2 + 1) + [Text.Encoding]::Unicode.GetBytes($w) + 0 }
                [IO.File]::WriteAllBytes($f, [byte[]]$b)
                $f
            }
        }
        It 'knows whatsapp when it holds the name and both fixed values' {
            Test-DllDoor (New-Dll 'web.whatsapp.com', 'WhatsApp.exe,WhatsApp.Root.exe', 'whatsapp') | Should -BeTrue
        }
        It 'does not when it holds only <_>' -ForEach @(
            , @('whatsapp')
            , @('whatsapp', 'web.whatsapp.com')
            , @('whatsapp', 'WhatsApp.exe,WhatsApp.Root.exe')
            , @('WhatsApp', 'web.whatsapp.com', 'WhatsApp.exe,WhatsApp.Root.exe')
            , @('whatsapp', 'web.whatsapp.com', 'WhatsApp.exe')) {
            Test-DllDoor (New-Dll $_) | Should -BeFalse
        }
        It 'is shown as yes, no, missing or unreadable' {
            Get-DllDoorAnswer (New-Dll 'web.whatsapp.com', 'WhatsApp.exe,WhatsApp.Root.exe', 'whatsapp') 'x' | Should -BeExactly 'yes'
            Get-DllDoorAnswer (New-Dll 'whatsapp') 'x' | Should -BeExactly 'no'
            Get-DllDoorAnswer (Join-Path $script:Tmp 'none\monkmode.dll') 'not built yet' | Should -BeExactly 'not built yet'
            Get-DllDoorAnswer $script:Tmp 'x' | Should -Match 'could not be read'
        }
        It '-Check prints it, and it never refuses' {
            $distDir = Join-Path $script:Tmp 'nodist'; $installDir = Join-Path $script:Tmp 'noinstall'
            $shown = Show-Readings (New-Readings) 6>&1 | Out-String
            $shown | Should -Match 'Built door \(dist\) WhatsApp literals:\s+not built yet'
            $shown | Should -Match 'HEAD contains WhatsApp Piece A:\s+yes'
            $shown | Should -Match 'schedule Spec empty, schedule ActiveUntil empty'
            @(Get-Refusals (New-Readings)).Count | Should -Be 0
        }
    }
    It 'reads HEAD and a clean or dirty tree from git, and $null for an unreadable repo' {
        $repo = Join-Path $script:Tmp 'repo'; $missing = Join-Path $script:Tmp 'missing-repo'
        New-Item -ItemType Directory -Path $repo | Out-Null
        $ErrorActionPreference = 'Continue'
        & git init -q $repo
        $LASTEXITCODE | Should -Be 0
        Test-Path -LiteralPath (Join-Path $repo '.git') | Should -BeTrue
        & git -C $repo -c user.name=t -c user.email=t@t -c commit.gpgsign=false -c core.hooksPath=none commit -q --allow-empty -m x
        $head = (Get-GitLines $repo @('rev-parse', 'HEAD'))[0]
        $head | Should -Match '^[0-9a-f]{40}$'
        # The isolated repo lacks Piece A. Its own HEAD, used as the target, is an ancestor of itself.
        Get-PieceAState $repo $head | Should -BeExactly 'unreadable'
        $pieceACommit = $head
        Get-PieceAState $repo $head | Should -BeExactly 'yes'
        $clean = Get-GitLines $repo @('status', '--porcelain')
        $null -eq $clean | Should -BeFalse
        $clean.Count | Should -Be 0
        [IO.File]::WriteAllText((Join-Path $repo 'new.vb'), 'x')
        (Get-GitLines $repo @('status', '--porcelain')).Count | Should -Be 1
        $null -eq (Get-GitLines $missing @('rev-parse', 'HEAD')) | Should -BeTrue
    }
    It 'asks git about Piece A and the resolved HEAD, mapping exit <Code> to <State>' -ForEach @(
        @{ Code = 0; State = 'yes' }
        @{ Code = 1; State = 'no' }
        @{ Code = 128; State = 'unreadable' }
        @{ Code = -1; State = 'unreadable' }) {
        function git {
            $script:GitArgs = $args
            Set-Variable -Scope 1 -Name LASTEXITCODE -Value $Code
        }
        Get-PieceAState $script:Tmp 'abc123' | Should -BeExactly $State
        $script:GitArgs -join ' ' | Should -BeExactly "--no-optional-locks -C $script:Tmp merge-base --is-ancestor $pieceACommit abc123"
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
    It 'refuses a window surviving schedule clear before building or on the second read' {
        $window = New-Readings @{ Configs = @(New-Config $script:WindowIni) }
        Invoke-Fake @($window) | Should -Be 2
        $script:Did -join ' ' | Should -Be 'Read'
        Invoke-Fake @((New-Readings), $window) | Should -Be 2
        $script:Did -join ' ' | Should -Be 'Read Build HoldDoor Read ReleaseDoor'
    }
    It 'stops before the first change when a block goes live, or HEAD moves, during the build' -ForEach @(
        @{ Over = @{ ServiceStatus = 'Running' } }, @{ Over = @{ Running = @('monkmode') } }, @{ Over = @{ Head = 'bbbb' } }
        @{ Over = @{ PieceA = 'unreadable' } }) {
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
    It 'says the install had finished when only the read-back fails' {
        { Invoke-Fake @((New-Readings), (New-Readings)) 'ReadBack' } | Should -Throw '*install itself had finished*boom*'
        $script:Did[-1] | Should -Be 'ReadBack'
    }
    It 'fails the read-back when icacls fails (a real icacls, on temp paths)' {
        { Show-Permissions $script:Tmp | Out-Null } | Should -Not -Throw
        { Show-Permissions (Join-Path $script:Tmp 'nothing here') | Out-Null } | Should -Throw '*permissions of*'
    }
    It 'reads a version from the file, and never starts the program' {
        Get-VersionLine (Join-Path $env:SystemRoot 'System32\cmd.exe') | Should -Match 'cmd\.exe.*\d+\.\d+'
        { Get-VersionLine (Join-Path $script:Tmp 'none.exe') } | Should -Throw
        $deploySteps.ReadBack.ToString() | Should -Not -Match '&[^\r\n]*monkmode\.exe'
    }
    It 'holds the one door task install.ps1 registers, though another folder has a disabled one of that name' {
        $t = { param($Path, $State) [pscustomobject]@{ TaskName = 'MonkMode-ArmDoor'; TaskPath = $Path; State = $State } }
        @(Get-DoorTaskToHold @((& $t '\' 'Ready'), (& $t '\old\' 'Disabled'))).Count | Should -Be 1
        @(Get-DoorTaskToHold @(& $t '\' 'Running')).Count | Should -Be 1
        @(Get-DoorTaskToHold @(& $t '\' 'Disabled')).Count | Should -Be 0
        @(Get-DoorTaskToHold $null).Count | Should -Be 0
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
    It 'fails when Windows gives no exit code (exit $null would be a 0)' {
        $gone = [pscustomobject]@{ ExitCode = $null }
        $gone | Add-Member ScriptMethod WaitForExit { }
        { Invoke-ElevatedCopy 'x.ps1' { $gone } } | Should -Throw '*exit code*'
    }
    It 'returns the copy''s own exit code (a real child, not elevated, no window)' {
        $child = Join-Path $script:Tmp 'child copy.ps1'
        [IO.File]::WriteAllText($child, 'param([switch]$ElevatedRun) if ($ElevatedRun) { exit 7 } exit 8')
        Invoke-ElevatedCopy $child { param($i) $i.Verb = ''; $i.UseShellExecute = $false; $i.CreateNoWindow = $true; [Diagnostics.Process]::Start($i) } | Should -Be 7
    }
}
