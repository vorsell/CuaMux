# User-driven checks only. Observe the staged Qt window, not global input or other apps.
if ($Editors -notin 'Desktop','Access' -or !$ready.simulated -or $ready.emergencyStop.hookReady -or
    $ready.brokerOnline -or $ready.instance -ne $initial.instance) { throw 'Isolated desktop required' }

. (Join-Path $PSScriptRoot 'Panel.QtDisplay.ps1')

function Test-QtPreviewOrder([string[]]$References) {
    # People can replay previews. Require a contiguous, ordered sequence; a
    # partial set, an unknown cue, or unordered actions alone are insufficient.
    $order=@('notification','emergencyStop','resume','warning')
    if (@($References | Where-Object {$_ -cnotin $order}).Count) {return $false}
    return ($References -join ',') -cmatch '(^|,)notification,emergencyStop,resume,warning(,|$)'
}

function Test-QtGuided([int]$ProcessId) {
    Initialize-QtObserver
    $child=Get-QtPanel $ProcessId
    $main=$child.MainWindowHandle
    Assert-Panel ($main -ne 0) 'Staged main window not visible'
    $original=[IO.File]::ReadAllText($local)
    $who=& $cu status -Owner second -Context notes
    if ($Editors -eq 'Access') {
        Invoke-EditorControl Nav.permissions
        $null=Wait-Panel {$args[0].gui.page -eq 'permissions'}
        $list=Find-QtControl $ProcessId ActorList
        $grid=$list.GetCurrentPattern([Windows.Automation.GridPattern]::Pattern)
        $rows=@(0..($grid.Current.RowCount-1)|Where-Object {$grid.GetItem($_,4).Current.Name -ceq $who.id})
        Assert-Panel ($rows.Count -eq 1) 'Expected exactly one mock recipient'
        $grid.GetItem($rows[0],0).GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-EditorControl grant
        $null=Find-QtControl $ProcessId GrantTable
        $null=Find-QtControl $ProcessId CancelAction
        # Leave keyboard focus alone. The user enters and exits the matrix unaided.
    } else {
        Invoke-EditorControl Nav.settings
        $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
        $null=Find-QtControl $ProcessId Setting.idleSeconds
        Select-EditorItem '提醒与急停'
        $null=Find-QtControl $ProcessId Preview.notification
    }
    Write-Check "READY $Editors pid=$ProcessId. User controls the window. Esc on the main window finishes."
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $prior=''
    $lastScan=-2000
    $seen=@{}
    $rights=''
    do {
        $focused=$false
        $geometry=[QtTestObserver]::Read($main,$ProcessId,[ref]$focused)
        $now=$clock.ElapsedMilliseconds
        $label='background'
        if ($focused) {
            try {$label=Get-QtFocusTag $ProcessId}
            catch [Windows.Automation.ElementNotAvailableException] { $label='changing' }
        }
        $sample="$geometry focus=$label"
        if ($sample -cne $prior) {Write-Check "OBS $now $sample"; $prior=$sample}
        if ($now-$lastScan -ge 1700) {
            $lastScan=$now
            $s=& $cu status -Owner second -Context notes
            Assert-Panel ($s.instance -eq $initial.instance -and $s.gui.pid -eq $ProcessId -and
                $s.auditHealthy -and $s.simulated -and !$s.brokerOnline -and !$s.emergencyStop.hookReady) 'Unexpected desktop change'
            if ($s.gui.mode -eq 'tray' -and !$s.gui.visible) {break}
            $grant="$($s.access) version=$($s.assignmentVersion) until=$($s.accessUntil)"
            if ($rights -ne $grant) { Write-Check "OBS $now rights=$grant"; $rights=$grant }
            if ($Editors -eq 'Desktop' -and $s.gui.page -eq 'settings' -and $seen.Count -lt 2) {
                try {
                    $mainElement=[Windows.Automation.AutomationElement]::FromHandle($main)
                    foreach ($key in 'logsDirectory','desktop.library') {
                        if ($seen[$key]) {continue}
                        $condition=[Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::AutomationIdProperty,"Setting.$key")
                        $item=$mainElement.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
                        if (!$item -or $item.Current.ProcessId -ne $ProcessId) {continue}
                        $value=$item.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value
                        $expected=if ($key -eq 'logsDirectory') {$env:windir} else {Join-Path $env:windir 'System32/version.dll'}
                        if ($value -eq $expected) { $seen[$key]=$true; Write-Check "OBS $now draft $key matched test path" }
                    }
                } catch [Windows.Automation.ElementNotAvailableException] {}
            }
        }
        Start-Sleep -Milliseconds 220
    } while ($clock.Elapsed.TotalMinutes -lt 20)
    Assert-Panel ($s.gui.mode -eq 'tray' -and !$s.gui.visible) 'User desktop test timed out'
    Assert-Panel ([IO.File]::ReadAllText($local) -ceq $original -and !(Test-Path -LiteralPath $groupsFile)) 'Unexpected persistent change'
    $log=Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -File -Recurse -Filter 'Audit-*.jsonl' | Get-Content | ConvertFrom-Json
    $played=@($log | Where-Object {$_.Action -eq 'PanelPreviewSound' -and $_.Outcome -eq 'OK'})
    if ($Editors -eq 'Desktop') {
        $refs=@($played | ForEach-Object Reference)
        Write-Check "OBS previews=$($refs -join ',') draftPaths=$($seen.Count)/2"
        Assert-Panel ((Test-QtPreviewOrder $refs) -and !$s.stopped -and $s.epoch -eq $ready.epoch -and
            !$s.gui.pending) 'Missing ordered preview sequence or unexpected event'
        Write-Check "PASS ordered four-cue sequence, $($refs.Count) receipts including repeats. Record human findings separately."
    }
    Write-Check 'PASS same unprivileged test instance, panel hidden, configuration unchanged. Record human findings separately.'
}
