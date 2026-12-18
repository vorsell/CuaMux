#requires -Version 7.2
# Interactive desktop test. Never sends desktop input or approves a request.
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath "$PSScriptRoot/..").FullName
Import-Module "$root/scripts/cu.psm1" -Force
foreach($name in 'config','runtime','ipc','lease','management'){. "$root/scripts/$name.ps1"}
$cfg=Get-TcmConfig $root
$cfg.gui.enabled=$true
$cfg.gui.language='zh'
$cfg.gui.startupMode='tray'
$cfg.gui.theme='light'
$cfg.requests.confirmation='auto'
$cfg.management.enabled=$true
$cfg.management.lifetime='manager'
$cfg.emergencyStop.enabled=$false
$cfg.elevation.elevateOnStartup=$false
$cfg.idleSeconds=60
$runtime=New-TcmRuntime $root $cfg
$context='panel-'+[guid]::NewGuid().ToString('N')
$client=New-TcmClient $runtime '' $false $context ''
$instance=$null
# Geometry checks supplement the language test. UIA alone cannot verify pixels.
function Assert-PanelButtons($window,[string[]]$names){
    $byType=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ControlTypeProperty,[Windows.Automation.ControlType]::Button)
    $buttons=$window.FindAll([Windows.Automation.TreeScope]::Descendants,$byType)
    $visible=foreach($element in $buttons){
        $button=$element.Current
        $rect=$button.BoundingRectangle
        if(!$button.IsOffscreen -and $button.Name -and $rect.Width -gt 0 -and $rect.Height -gt 0){$button.AutomationId}
    }
    foreach($name in $names){
        if($name -notin $visible){throw "MISSING_PANEL_BUTTON $name"}
    }
}
try{
    Initialize-TcmCaller $client
    $client.Starter='gui'
    if(Invoke-TcmRequest $client @{action='status'}){throw 'MANAGER_ALREADY_RUNNING'}
    Start-TcmIfNeeded $client
    if(!$client['Started']){throw 'DIFFERENT_MANAGER'}
    $s=cu status -Full
    $instance=$s.instance
    if(!$s.gui.tray -or $s.gui.visible -or $s.backend.state -ne 'stopped'){throw 'NOT_LAZY'}
    $g=cu gui -Page Settings
    if(!$g.visible -or $g.pid -ne $s.gui.pid){throw 'GUI_NOT_REUSED'}
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $w=[Windows.Automation.AutomationElement]::FromHandle((Get-Process -Id $g.pid).MainWindowHandle)
    Assert-PanelButtons $w @('emergency','language','toTray','wake','standby','pin','schedule','cancelTimer','quit')
    $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,'language')
    $lang=$w.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
    if(!$lang -or $lang.Current.Name -ne 'English'){throw 'LANGUAGE_BUTTON_MISSING'}
    $lang.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 300
    $ticket=cu request -Type Control -Context $context -Reason 'UI test only'
    if($ticket.confirmation -ne 'dialog'){throw 'DIALOG_REQUIRED'}
    $g=cu gui -RequestId $ticket.requestId
    if($g.language -ne 'en'){throw 'LANGUAGE_NOT_CHANGED'}
    Assert-PanelButtons $w @('emergency','approve','deny','revoke','revokeAll','shutdownHigh')
    $hide=cu gui -Hide
    if(!$hide.tray -or $hide.visible){throw 'HIDE_FAILED'}
    $g=cu gui -Page Sessions
    Assert-PanelButtons $w @('emergency','renew','release','pauseSession','resumeSession','saveNote')
    $null=cu gui -Hide
    $g=cu gui -Restart
    if(!$g.tray -or $g.pid -eq $s.gui.pid -or $g.language -ne 'en'){throw 'RESTART_FAILED'}
    $null=cu gui -Exit
    try{
        $null=cu request -Context $context -Confirm -RequestId $ticket.requestId
        throw 'UNEXPECTED_APPROVAL'
    }catch{if($_.Exception.Message -notmatch 'DIALOG_REQUIRED'){throw}}
    $null=cu request -Context $context -Cancel -RequestId $ticket.requestId
    $after=cu status -Full
    if($after.gui.running -or $after.instance -ne $instance -or $after.backend.state -ne 'stopped'){throw 'UNEXPECTED_WAKE'}
    'PASS tray, window, language, button geometry on all pages, UIA, restart, dialog policy, no backend wake'
}finally{
    if($instance -and (cu status -Full).instance -eq $instance){$null=cu stop}
    $runtime.Mutex.Dispose()
}
