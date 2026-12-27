# Real tray, synthetic Manager workload. Start each distribution from a clean root.
# Never copy identity, logs, sessions, endpoints, cached data or the previous client.
[CmdletBinding()]
param([ValidateRange(5,86400)][int]$SampleSeconds=300,
      [ValidateSet('Qt','WinForms')][string]$IdleOnly)
$ErrorActionPreference='Stop'
if (!$IsWindows -or [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Use an ordinary Windows desktop'}
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Panel.Install.ps1')
$run=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$report=Join-Path $run 'Report.txt'
$samples=Join-Path $run 'Idle.csv'
function Write-Check([string]$Text) {
    Add-Content -LiteralPath $report -Value $Text
    Write-Host $Text
}
function Assert-Panel([bool]$Ok,[string]$Reason) {if (!$Ok) {throw $Reason}}
function Measure-Idle([Diagnostics.Process]$Panel,[Diagnostics.Process]$Manager,[int]$Seconds) {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $first=@{}
    $last=@{}
    do {
        # Only observe this test root. Polling the Manager here would create audit traffic.
        $bytes = 0L
        foreach ($file in (Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -Recurse -File)) {
            $bytes += $file.Length
        }
        foreach ($p in $Panel,$Manager) {
            $p.Refresh()
            Assert-Panel (!$p.HasExited) 'Unexpected exit during idle measurement'
            $point=[pscustomobject]@{edition=$edition;role=$p.ProcessName;elapsedMs=$clock.ElapsedMilliseconds
                logBytes=$bytes;cpuMs=[long]$p.TotalProcessorTime.TotalMilliseconds;handles=$p.HandleCount;threads=$p.Threads.Count
                privateMiB=[math]::Round($p.PrivateMemorySize64/1MB,2);workingMiB=[math]::Round($p.WorkingSet64/1MB,2)}
            if (!$first[$p.Id]) {$first[$p.Id]=$point}
            $last[$p.Id]=$point
            $point | Export-Csv -LiteralPath $samples -Append
        }
        $left=$Seconds*1000-$clock.ElapsedMilliseconds
        if ($left -gt 0) { Start-Sleep -Milliseconds ([math]::Min(10000L,$left)) }
    } while ($left -gt 0)
    foreach ($p in $Panel,$Manager) {
        $a=$first[$p.Id]; $b=$last[$p.Id]
        Write-Check "IDLE $edition $($p.ProcessName) $($b.elapsedMs)ms cpu=$($b.cpuMs-$a.cpuMs)ms privateMiB=$($a.privateMiB)->$($b.privateMiB) handles=$($a.handles)->$($b.handles)"
    }
}
$prior=$null
$identities=@()
$instances=@()
$key='desktop.cacheMiB'
$expected=64
Write-Check "Report=$report sampleSeconds=$SampleSeconds"
$editions=if ($IdleOnly) { $IdleOnly } else { 'WinForms','Qt','Rollback' }
foreach ($edition in $editions) {
    $test=Join-Path $run $edition
    foreach ($dir in 'Config','Scripts') {[void][IO.Directory]::CreateDirectory((Join-Path $test $dir))}
    $stage=Join-Path $test 'Results/bin/CuaMux.Panel/release'
    if ($edition -eq 'Qt') {
        Copy-PanelHostFiles -Root $root -Test $test
        Copy-PanelEdition -Root $root -Destination $stage
    } else {Copy-WinFormsTestInstallation -Root $root -Test $test}
    $local=Join-Path $test 'Config/Manager.local.json'
    $groupFile=Join-Path $test 'Config/PermissionGroups.local.json'
    if (!$prior) {
        $config=@{gui=@{startup='off';language='en';theme='dark'};idleSeconds=[Math]::Max(900,$SampleSeconds+120)
            sounds=@{enabled=$false};approvalNotification=@{windows=$false;sound=$false}
            desktop=@{cacheMiB=$expected};emergencyStop=@{enabled=$false}}
        $groups=@{schema=1;revision=7;initialProfile='lab';disabled=@('Resume')
            groups=@(@{id='limited';name='读回测试';members=@('Runtime',"read.$key","save.$key")})
            profiles=@(@{id='lab';name='3E';members=@('limited')})}
        $groupText=ConvertTo-Json -InputObject $groups -Depth 10
        [IO.File]::WriteAllText($local,($config|ConvertTo-Json -Depth 10))
        [IO.File]::WriteAllText($groupFile,$groupText)
    } else {
        foreach ($file in 'Manager.local.json','PermissionGroups.local.json') {
            Copy-Item -LiteralPath (Join-Path $prior "Config/$file") -Destination (Join-Path $test 'Config')
        }
    }
    $module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
    $cu=$module.ExportedFunctions['cu']
    try {
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $opened=& $cu start -Gui tray -Owner lab -Name '3E test'
        do {
            Start-Sleep -Milliseconds 150
            $s=& $cu status -Owner lab
            if ($s.gui.exhausted) {throw "Panel exhausted: $($s.gui.error)"}
        } until ($s.gui.tray -or $watch.Elapsed.TotalSeconds -gt 20)
        Assert-Panel ($s.online -and $s.simulated -and $s.gui.tray -and !$s.gui.visible -and $s.gui.language -eq 'en' -and
            $s.gui.theme -eq 'dark' -and !$s.sessions -and !$s.queued -and !$s.active -and !$s.brokerOnline -and
            !$s.emergencyStop.hookReady -and $s.auditHealthy -and $s.id -and $s.id -notin $identities -and
            $s.instance -and $s.instance -notin $instances -and $s.instance -eq $opened.instance) 'Stale instance, missing tray or incorrect preferences'
        $identities+=$s.id
        $instances+=$s.instance
        $p=Get-Process -Id $s.gui.pid
        $m=$p.Parent
        Assert-Panel ($p.Path -eq (Join-Path $stage 'CuaMux.Panel.exe') -and
            $m.Path -eq (Join-Path $test 'Results/bin/CuaMux.Client/release/CuaMux.Client.exe')) 'Wrong image or parent'
        $null=$p.Handle; $null=$m.Handle
        $qt=@($p.Modules|Where-Object ModuleName -in 'Qt6Core.dll','Qt6Gui.dll','Qt6Widgets.dll','qwindows.dll')
        if ($edition -eq 'Qt') {
            Assert-Panel ($qt.Count -eq 4 -and !($qt|Where-Object {!$_.FileName.StartsWith($stage+'\',[StringComparison]::OrdinalIgnoreCase)}) -and
                !(Test-Path -LiteralPath (Join-Path $stage 'CuaMux.Panel.dll'))) 'Mixed Qt installation'
        } else {
            Assert-Panel (!$qt.Count -and (Test-Path -LiteralPath (Join-Path $stage 'CuaMux.Panel.dll')) -and
                ($p.Modules.ModuleName -contains 'coreclr.dll')) 'Unexpected WinForms runtime'
        }
        $read=& $cu settings read -Owner lab -Setting $key
        Assert-Panel ($read.fields[0].current -eq "$expected" -and $read.fields[0].saved -eq "$expected" -and
            $s.access -eq 'Runtime' -and $read.permitted -contains "save.$key" -and $read.permitted -notcontains "apply.$key") 'Wrong stored value or effective group'
        Write-Check "PASS $edition pid=$($p.Id) manager=$($m.Id) private tray, fresh identity, en/dark, limited scope, read=$expected"
        if ($IdleOnly) {
            Start-Sleep -Seconds 3
            Measure-Idle $p $m $SampleSeconds
        } elseif ($edition -ne 'Rollback') {
            $next=$expected+8
            $null=& $cu settings save -Owner lab -Version $read.version -Changes @{$key=$next}
            $read=& $cu settings read -Owner lab -Setting $key
            Assert-Panel ($read.fields[0].current -eq "$expected" -and $read.fields[0].saved -eq "$next") 'Live value changed during save'
            $expected=$next
            Start-Sleep -Seconds 3
            Measure-Idle $p $m $SampleSeconds
        }
        $after=& $cu status -Owner lab
        Assert-Panel ($after.gui.pid -eq $p.Id -and $after.gui.tray -and !$after.gui.visible -and $after.instance -eq $s.instance -and
            $after.auditHealthy -and !$after.gui.restarts) 'Unexpected activity or restart'
    } catch {
        Write-Check "FAIL $edition $($_.Exception.Message) $($_.ScriptStackTrace)"
        throw
    } finally {
        try {
            if ((& $cu status -Owner lab).online) { $null=& $cu stop -Owner lab -Now }
        } finally {Remove-Module -ModuleInfo $module}
    }
    Assert-Panel ($p.WaitForExit(8000) -and $m.WaitForExit(8000)) 'Previous pair not retired'
    $left=@(Get-Process -Name 'CuaMux.*' -ErrorAction SilentlyContinue|Where-Object {$_.Path -and $_.Path.StartsWith($test+'\')})
    Assert-Panel (!$left.Count -and [IO.File]::ReadAllText($groupFile) -ceq $groupText -and
        ([IO.File]::ReadAllText($local)|ConvertFrom-Json).desktop.cacheMiB -eq $expected) 'Unexpected process or file change'
    $prior=$test
    Write-Check "PASS $edition retired before next launch, unchanged groups and saved cache=$expected"
}
if ($IdleOnly) {
    Write-Check "PASS isolated $IdleOnly tray observation without configuration changes"
} else {
    Write-Check 'PASS WinForms -> Qt -> WinForms, isolated distributions, only two local JSON files carried forward'
}
