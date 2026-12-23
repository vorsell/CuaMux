# Opt-in only. No driver, input hook, real authorization, banner or system settings change.
if (!$CheckSounds -or $Library -or $Notice -or $Preview) {throw 'Use Test-Panel.ps1 -CheckSounds alone'}
if (!('PanelSoundMeter' -as [type])) {Add-Type -LiteralPath (Join-Path $PSScriptRoot 'Panel.SoundMeter.cs')}

function Measure-LabCue([string]$Label,[bool]$Expected,[scriptblock]$Action,[int]$TailMs=1350) {
    $quiet=[PanelSoundMeter]::ShellState()
    $meter=[PanelSoundMeter]::new()
    try {
        $result=& $Action
        Start-Sleep -Milliseconds $TailMs
    } finally { $meter.Dispose() }
    $seen=$meter.Active -ge 3
    $outcome=if ($meter.Readings -lt 10 -or $Expected -ne $seen -or (!$Expected -and $meter.Active)) {'CHECK'} else {'PASS'}
    $peak=$meter.Peak.ToString('F6',[cultureinfo]::InvariantCulture)
    Write-Check "$outcome $Label expected=$Expected shell=$quiet peak=$peak active=$($meter.Active)/$($meter.Readings) firstToLastMs=$($meter.SpanMs)"
    if ($outcome -ne 'PASS') {$inconclusive.Add($Label)}
    return $result
}

function Test-LabSounds([int]$ProcessId) {
    $inconclusive=[Collections.Generic.List[string]]::new()
    $start=& $cu status -Owner lab
    Assert-Panel ($start.simulated -and !$start.brokerOnline -and !$start.stopped -and !$start.gui.pending) 'Unexpected live fixture'
    Invoke-TestControl $ProcessId settings
    $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
    Invoke-TestControl $ProcessId tab.alerts
    Invoke-TestControl $ProcessId group.feedback
    $order=@('notification','emergencyStop','resume','warning')
    $buttons=@{}
    foreach ($cue in $order) {
        $button=Get-TestControl $ProcessId "preview.$cue"
        Assert-Panel ($button.Current.IsEnabled -and !$button.Current.IsOffscreen) "Preview unavailable: $cue"
        $buttons[$cue]=$button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
    }
    Write-Check 'READY preview buttons: notification, emergencyStop, resume, warning'
    Measure-LabCue 'baseline' $false {} 850
    foreach ($cue in $order) {
        $null=Get-TestPanel $ProcessId
        Measure-LabCue "preview.$cue" $true {$buttons[$cue].Invoke()} 1900
    }
    $state=& $cu status -Owner lab
    $log=Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -File -Recurse -Filter 'Audit-*.jsonl'
    $played=@($log | Get-Content | ConvertFrom-Json | Where-Object {$_.Action -eq 'PanelPreviewSound' -and $_.Outcome -eq 'OK'})
    Assert-Panel ($played.Count -eq 4 -and ($played.Reference -join ',') -ceq ($order -join ',') -and
        $state.epoch -eq $start.epoch -and !$state.stopped -and !$state.gui.pending -and $state.gui.pid -eq $ProcessId) 'Unexpected preview audit or state'
    Write-Check 'PASS four ordered preview receipts, same epoch, no pending approval or actual emergency'
    $null=& $cu gui exit -Owner lab
    $null=Wait-Panel {!$args[0].gui.running -and !$args[0].gui.starting -and $args[0].online}
    Write-Check 'READY headless Manager: pending request, emergency, resume. No window or physical keys needed.'
    $file=Join-Path $test 'Config/Manager.local.json'
    $settings.sounds.enabled=$true
    $settings.approvalNotification.sound=$true
    [IO.File]::WriteAllText($file,($settings|ConvertTo-Json -Depth 6))
    $null=& $cu reload -Owner lab
    $canNotify=[PanelSoundMeter]::ShellState() -eq 5
    $req=Measure-LabCue 'event.notification' $canNotify {& $cu request -Owner second -Kind management}
    Assert-Panel ($req.requestId -and $req.state -eq 'pending' -and (& $cu gui status -Owner lab).pending -eq 1) 'Missing synthetic approval'
    $null=& $cu withdraw -Owner second -Id $req.requestId -Version $req.version
    $halt=Measure-LabCue 'event.emergencyStop' $canNotify {& $cu emergency -Owner lab}
    Assert-Panel ($halt.epoch -gt $state.epoch -and (& $cu status -Owner lab).stopped) 'No stop'
    $again=Measure-LabCue 'silent.duplicateStop' $false {& $cu emergency -Owner lab} 650
    $null=Measure-LabCue 'event.resume' $canNotify {& $cu resume -Owner lab -Epoch $again.epoch}
    $null=Measure-LabCue 'silent.pauseContinue' $false {
        $null=& $cu pause -Owner lab
        $null=& $cu resume -Owner lab
    } 650
    $settings.sounds.enabled=$false
    [IO.File]::WriteAllText($file,($settings|ConvertTo-Json -Depth 6))
    $null=& $cu reload -Owner lab
    $null=Measure-LabCue 'silent.masterOff' $false {
        $off=& $cu emergency -Owner lab
        $null=& $cu resume -Owner lab -Epoch $off.epoch
    }
    $final=& $cu status -Owner lab
    Assert-Panel ($final.instance -eq $start.instance -and !$final.gui.running -and !$final.gui.pending -and
        !$final.stopped -and !$final.paused -and !$final.brokerOnline) 'Unexpected final headless state'
    Write-Check 'PASS request withdrawn, client stop and resume, no GUI or Broker restart'
    if (!$canNotify) {Write-Check 'CHECK Windows notification state suppressed automatic cues. Do not infer audible output.'}
    if ($inconclusive.Count) {throw "Shared meter inconclusive: $($inconclusive -join ', ')"}
    Write-Check 'System Sounds peaks are shared evidence only. Verify perceived clipping, order and output with the listener.'
}
