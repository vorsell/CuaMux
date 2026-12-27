# Run from ordinary Windows PowerShell 7 after Test-PanelQt.ps1. No installed Manager,
# Driver, global hook, real window input or automatic recovery confirmation is used.
[CmdletBinding()]
param([switch]$Preview,[switch]$ManualRecovery,[switch]$Runtime,[switch]$Notice,[switch]$WithdrawNotice,[ValidateSet('Settings','Groups','Permissions','Reading','Desktop','Access','Display')][string]$Editors)
if ($PSBoundParameters.Count -gt 1) { throw 'Run each test mode separately' }

$ErrorActionPreference='Stop'
if (!$IsWindows -or [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Use an ordinary Windows desktop' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
. (Join-Path $PSScriptRoot 'Panel.Install.ps1')
. (Join-Path $PSScriptRoot 'Panel.Qt.ps1')
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
$stage=Join-Path $test 'Results/bin/CuaMux.Panel/release'
$panel=Join-Path $stage 'CuaMux.Panel.exe'
$install=Join-Path $root 'Results/PanelQt/Install'
$report=Join-Path $test 'Report.txt'
foreach ($dir in 'Config','Scripts','Results/bin/CuaMux.Panel/release') {
    [void][IO.Directory]::CreateDirectory((Join-Path $test $dir))
}
function Write-Check([string]$Text) {
    Add-Content -LiteralPath $report -Value $Text
    Write-Host $Text
}
function Assert-Panel([bool]$Ok,[string]$Reason) { if (!$Ok) { throw $Reason } }
function Wait-Panel([scriptblock]$Ready,[int]$Seconds=16) {
    $limit=[datetime]::UtcNow.AddSeconds($Seconds)
    do {
        $state=& $cu status -Owner lab
        $g=$state.gui
        if (& $Ready $state) { return $state }
        if (!$state.online -or $g.exhausted) { throw "Unexpected shutdown or exhausted panel $($g.error)" }
        Start-Sleep -Milliseconds $(if ($Seconds -gt 30) {600} else {140})
    } while ([datetime]::UtcNow -lt $limit)
    throw "Timeout waiting for $Ready, visible=$($g.visible) tray=$($g.tray) mode=$($g.mode) error=$($g.error)"
}

Copy-PanelHostFiles -Root $root -Test $test
$settings=@{gui=@{startup='off';theme='light';language='zh'};idleSeconds=300
    sounds=@{enabled=$false};approvalNotification=@{windows=$false;sound=$false}
    emergencyStop=@{enabled=$false}}
if ($Preview) { $settings.idleSeconds=3600 }
if ($Editors -in 'Desktop','Access') { $settings.idleSeconds=1800 }
if ($Editors -eq 'Settings') { $settings.gui.language='en'; $settings.gui.theme='dark' }
if ($Editors -or $Notice -or $WithdrawNotice) { $settings.requests=@{management='dialog'} }
if ($Notice -or $WithdrawNotice) {
    $settings.approvalNotification=@{windows=$true;sound=$false;autoShow=$false;autoFocus=$false;repeatSeconds=0}
    $settings.requests.timeoutSeconds=180
}
if ($Runtime -or $Notice -or $WithdrawNotice) { . (Join-Path $PSScriptRoot 'Panel.QtRuntime.ps1') }
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 5))
Copy-Item -LiteralPath (Join-Path $install 'CuaMux.Panel.exe') -Destination $panel
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
$online=$false
try {
    Write-Check "Report=$report"
    $initial=& $cu start -Owner lab -Gui off -Name 'Panel test'
    $online=$true
    Assert-Panel ($initial.simulated -and !$initial.emergencyStop.hookReady) 'Expected a silent simulation without a hook'
    $null=& $cu gui show -Owner lab
    $missing=Wait-Panel {$args[0].gui.exhausted}
    Assert-Panel ($missing.gui.error -eq 'PANEL_MISSING' -and !$missing.gui.running -and $missing.online) 'Missing runtime not detected'
    $null=& $cu gui exit -Owner lab
    Write-Check 'PASS incomplete native installation refused before launch, Manager still online'
    Copy-QtTestInstallation -Manifest (Join-Path $root 'Results/PanelQt/Ninja/install_manifest.txt') -InstallRoot $install -Destination $stage -PanelOnly
    Test-QtParent $panel
    Write-Check 'PASS rejected direct launch from wrong parent with well-formed bootstrap'
    $null=& $cu acquire Editor -Owner lab -Context main -NoResume
    $null=& $cu acquire Notes -Owner second -Name '第二个对话' -Context notes -NoResume
    if ($Notice -or $WithdrawNotice) { Test-QtNotice; return }
    $null=& $cu gui show -Owner lab
    $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray -and $args[0].sessions -eq 2}
    $child=Get-QtPanel $ready.gui.pid
    $native=@($child.Modules | Where-Object ModuleName -in 'Qt6Core.dll','Qt6Widgets.dll','Qt6Gui.dll','qwindows.dll')
    Assert-Panel ($native.Count -eq 4 -and !($native | Where-Object {!$_.FileName.StartsWith($stage+'\',[StringComparison]::OrdinalIgnoreCase)})) 'Unexpected Qt runtime'
    $null=Find-QtControl $child.Id SessionList
    $names=@(Get-QtElements $child.Id | ForEach-Object {$_.Current.Name})
    Assert-Panel ($names -contains 'main' -and $names -contains 'notes') "Missing session rows $names"
    Write-Check "PASS native image, staged Qt runtime, tray and two simulated rows, PID=$($child.Id)"
    if ($Preview) {
        # Only the caller's requested, silent, synthetic installation remains open.
        Invoke-QtButton $child.Id Nav.runtime
        $shown=Wait-Panel {$args[0].gui.pid -eq $child.Id -and $args[0].gui.visible -and $args[0].gui.page -eq 'runtime'}
        Assert-Panel ($shown.simulated -and !$shown.brokerOnline -and !$shown.emergencyStop.hookReady) 'Expected a private preview'
        Write-Check "PREVIEW simulated=$($shown.simulated) pid=$($child.Id) page=$($shown.gui.page) sessions=$($shown.sessions)"
        $online=$false
        return
    }
    if ($Runtime) { Test-QtRuntime $child.Id; return }
    if ($Editors) {
        . (Join-Path $PSScriptRoot 'Panel.QtEditors.ps1')
        Test-QtEditors $child.Id
        return
    }
    # Select a cell by its context (never by row index), pause only that binding,
    # then observe the queue rather than trusting a button click or a receipt alone.
    $cell=Find-QtControl $child.Id SessionList 'main'
    $cell.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Invoke-QtButton $child.Id SessionPause
    $null=Find-QtControl $child.Id SessionResume
    $null=Find-QtControl $child.Id Feedback '后台已确认'
    $simple=@(@{action='wait';delayMs=20})
    $job=& $cu run -Owner lab -Context main -Steps $simple -Queue
    $other=& $cu run -Owner second -Context notes -Steps $simple
    $held=& $cu history -Owner lab -Context main -Id $job.taskId
    Assert-Panel ($held.state -eq 'queued' -and $held.submitted -eq 0 -and $other.steps.Count -eq 1) 'Wrong binding paused'
    Invoke-QtButton $child.Id SessionResume
    $null=Wait-Panel {(& $cu history -Owner lab -Context main -Id $job.taskId).state -eq 'finished'}
    $done=& $cu history -Owner lab -Context main -Id $job.taskId
    Assert-Panel ($done.lastCompleted -eq 0 -and $done.submitted -eq 1) 'Held work did not resume'
    Write-Check 'PASS targeted pause holds main only while notes runs, then resumes one held step'
    Invoke-QtButton $child.Id PauseAll
    $null=Wait-Panel {$args[0].paused}
    Invoke-QtButton $child.Id Hide
    $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.tray -and $args[0].gui.mode -eq 'tray'}
    $null=& $cu gui show -Owner lab
    $shown=Wait-Panel {$args[0].gui.visible}
    Assert-Panel ($shown.gui.pid -eq $child.Id -and $shown.paused) 'Hide lost panel or state'
    Write-Check 'PASS all-session pause and hide/show with the same process'
    Invoke-QtButton $child.Id Nav.runtime
    $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
    Invoke-QtButton $child.Id RestartPanel
    $next=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -ne $child.Id}
    $fresh=Get-QtPanel $next.gui.pid
    Assert-Panel ($child.HasExited -and $child.ExitTime -le $fresh.StartTime -and $next.paused -and $next.sessions -eq 2 -and $next.instance -eq $initial.instance) 'Generations overlapped or lost state'
    Write-Check "PASS restart, previous process exited before new PID=$($fresh.Id), state retained"
    Invoke-QtButton $fresh.Id Nav.runtime
    $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
    Invoke-QtButton $fresh.Id ExitPanel
    $null=Wait-Panel {!$args[0].gui.running -and $args[0].online}
    Assert-Panel ($fresh.WaitForExit(5000)) 'Panel failed to exit independently'
    $null=& $cu gui show -Owner lab
    $again=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
    $lost=Get-QtPanel $again.gui.pid
    Assert-Panel ($again.paused -and $again.instance -eq $initial.instance) 'Reopen lost state'
    Write-Check 'PASS exit panel only and reopen'
    # Drop only this staged Qt child to exercise supervision after a broken pipe.
    Stop-Process -InputObject $lost -ErrorAction Stop
    $resumed=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -ne $lost.Id}
    Assert-Panel ($resumed.gui.restarts -eq 1 -and $resumed.paused -and $resumed.instance -eq $initial.instance) 'Unsupervised disconnect'
    $current=Get-QtPanel $resumed.gui.pid
    Invoke-QtButton $current.Id PauseAll
    $null=Wait-Panel {!$args[0].paused}
    Write-Check 'PASS unexpected child exit, one supervised replacement, resume through new connection'
    # Restart and exit now live on Runtime. Observe the actual visible session grid
    # after a replacement, not every label on the page the Manager restored.
    Write-Check "OBS replacement page=$($resumed.gui.page)"
    Invoke-QtButton $current.Id Nav.sessions
    $null=Wait-Panel {$args[0].gui.page -eq 'sessions' -and $args[0].gui.pid -eq $current.Id}
    $sessionGrid=(Find-QtControl $current.Id SessionList).GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
    Assert-Panel ($sessionGrid.Current.RowCount -eq 2) 'Both bindings must be present before release'
    # Leave a wait in flight across multiple periodic state frames. The trailing
    # synthetic click must never be submitted, even when the session list changes.
    $work=& $cu run -Owner lab -Context main -Queue -TtlSeconds 30 -Steps @(@{action='wait';delayMs=18000},@{action='click'})
    $null=Wait-Panel {(& $cu history -Owner lab -Context main -Id $work.taskId).submitted -eq 1} 5
    $null=& $cu release -Owner second -Context notes
    $until=[datetime]::UtcNow.AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 180
        $onlyMain=$sessionGrid.Current.RowCount -eq 1 -and $sessionGrid.GetItem(0,1).Current.Name -ceq 'main'
    } until ($onlyMain -or [datetime]::UtcNow -gt $until)
    Assert-Panel $onlyMain 'Session grid did not update on removal'
    $null=& $cu acquire Notes -Owner second -Context notes -NoResume
    $null=Find-QtControl $current.Id SessionList 'notes'
    Assert-Panel ($sessionGrid.Current.RowCount -eq 2) 'Second session was not restored'
    Write-Check 'PASS reconnected session grid shows two, one, then two bindings during a running wait'
    $before=& $cu status -Owner lab
    Assert-Panel ($before.active -eq 1 -and !$before.stopped) 'Mock wait is not active'
    $watch=[Diagnostics.Stopwatch]::StartNew()
    Invoke-QtButton $current.Id Emergency
    $halt=Wait-Panel {$args[0].stopped -and $args[0].stop.stopConfirmed -and !$args[0].active}
    $watch.Stop()
    $receipt=& $cu history -Owner lab -Context main -Id $work.taskId
    Write-Check "OBSERVED stop after session changes in $($watch.ElapsedMilliseconds) ms including UIA and polling, code=$($receipt.code) submitted=$($receipt.submitted) dispatch=$($receipt.dispatch)"
    Assert-Panel ($halt.epoch -eq $before.epoch+1 -and $receipt.code -eq 'STOPPED' -and
        $receipt.submitted -eq 1 -and $receipt.dispatch -eq 'notSent') 'Stop missed the wait or allowed a trailing step'
    $null=Find-QtControl $current.Id Emergency '解除急停'
    Write-Check 'PASS running wait was interrupted and the trailing mock click was never submitted'
    Invoke-QtButton $current.Id Emergency
    Invoke-QtButton $current.Id CancelRecovery
    $null=Find-QtControl $current.Id Emergency '解除急停'
    $still=& $cu status -Owner lab
    Assert-Panel ($still.stopped -and $still.epoch -eq $halt.epoch) 'Cancellation released emergency stop'
    Write-Check 'PASS emergency stop and cancelled recovery preserve the stop epoch'
    if ($ManualRecovery) {
        Write-Check "READY panel=$($current.Id) use the recovery button and confirm manually"
        $running=Wait-Panel {!$args[0].stopped} 240
        Assert-Panel ($running.instance -eq $initial.instance -and $running.gui.pid -eq $current.Id -and $running.sessions -eq 2) 'Unexpected replacement during recovery'
        Write-Check 'PASS manual recovery acknowledged, same panel, Manager and sessions'
    }
} catch {
    Write-Check "FAIL $($_.Exception.Message) $($_.ScriptStackTrace)"
    throw
} finally {
    try {
        if ($online) {
            if ((& $cu status -Owner lab).online) { $null=& $cu stop -Owner lab -Now }
            $end=[datetime]::UtcNow.AddSeconds(15)
            do {
                Start-Sleep -Milliseconds 200
                $left=@(Get-Process -Name 'CuaMux.*' -ErrorAction SilentlyContinue | Where-Object {$_.Path -and $_.Path.StartsWith($test+'\')})
            } while ($left.Count -and [datetime]::UtcNow -lt $end)
            Assert-Panel (!$left.Count -and !(& $cu status -Owner lab).online) 'Test process still running'
            Write-Check 'PASS Manager shutdown disconnects the Qt panel and clears the test processes'
        }
    } finally { Remove-Module -ModuleInfo $module }
}
