# Run only against the private installation in Test-Panel.ps1. All real approvals,
# tray actions, desktop transitions and exit confirmations are performed by the user.
function Test-QtSystemPanel($State) {
    $native=Get-QtPanel $State.gui.pid
    $files=@($native.Modules | Where-Object ModuleName -in 'Qt6Core.dll','Qt6Widgets.dll','Qt6Gui.dll','qwindows.dll')
    Assert-Panel ($files.Count -eq 4 -and !($files | Where-Object {!$_.FileName.StartsWith($stage+'\',[StringComparison]::OrdinalIgnoreCase)}) -and
        !$State.simulated -and $State.auditHealthy -and !$State.stopped -and !$State.brokerOnline -and
        $State.emergencyStop.hookReady -and $State.emergencyStop.source -eq 'local') 'Expected private Qt installation with local hook'
    Write-Check "PASS real desktop panel=$($native.Id) local listener and staged plugins"
}

function Test-QtListenerReturn($Before) {
    Write-Check 'READY close Broker on Runtime page and confirm manually'
    $back=Wait-Panel {!$args[0].brokerOnline -and !$args[0].brokerClosing -and $args[0].emergencyStop.hookReady -and
        !$args[0].emergencyStop.switching -and $args[0].emergencyStop.source -eq 'local'} 300
    Assert-Panel ($back.instance -eq $Before.instance -and $back.gui.pid -eq $Before.gui.pid -and
        !$back.elevatedListenerReady -and !$back.elevatedExecutorReady -and !$back.stopped -and $back.auditHealthy) 'Incomplete listener return'
    Write-Check "PASS local listener restored, coverage=$($back.emergencyStop.coverage), no elevated executor"
    return $back
}

function Test-QtSessionLock($Before) {
    Write-Check 'READY lock with Win+L, wait ten seconds and unlock normally'
    $locked=Wait-Panel {$args[0].locked -and $args[0].emergencyStop.coverage -eq 'secureDesktop'} 300
    Write-Check "LOCKED epoch=$($locked.epoch) coverage=$($locked.emergencyStop.coverage)"
    $after=Wait-Panel {!$args[0].locked -and $args[0].emergencyStop.hookReady -and
        $args[0].emergencyStop.source -eq 'local' -and $args[0].emergencyStop.coverage -ne 'secureDesktop'} 360
    Assert-Panel ($locked.epoch -gt $Before.epoch -and $after.epoch -gt $locked.epoch -and
        $Before.instance -eq $locked.instance -and $after.instance -eq $Before.instance -and
        $after.gui.pid -eq $Before.gui.pid -and $after.gui.tray -and !$after.stopped -and
        !$after.active -and !$after.queued -and !$after.brokerOnline -and $after.auditHealthy) 'Unexpected unlock state'
    Write-Check "PASS same Manager and panel across secure desktop, epoch $($Before.epoch) -> $($locked.epoch) -> $($after.epoch)"
    return $after
}

function Test-QtUserExit($Before) {
    $native=Get-QtPanel $Before.gui.pid
    $hostProcess=$native.Parent
    Assert-Panel ($hostProcess.Path -eq (Join-Path $test 'Results/bin/CuaMux.Client/release/CuaMux.Client.exe')) 'Unexpected Manager'
    $null=$native.Handle
    $null=$hostProcess.Handle
    Write-Check 'READY close Manager with zero delay on Runtime page and confirm manually'
    Assert-Panel ($native.WaitForExit(300000) -and $hostProcess.WaitForExit(18000)) 'Manager and panel did not exit'
    Assert-Panel (!(& $cu status -Owner lab).online) 'Manager still online'
    $actions=@(Get-QtAudit)
    $expected=@('PanelRecover','PanelShutdown')
    if ($CheckBroker) { $expected+='PanelStartBroker','PanelStopBroker' }
    if ($CheckRestart) { $expected+='PanelRestartManager' }
    foreach ($name in $expected) {
        Assert-Panel (@($actions -eq $name).Count -eq 1) "Expected one $name, saw $actions"
    }
    Write-Check "PASS matching Manager exit and unique successful user actions: $expected"
}
