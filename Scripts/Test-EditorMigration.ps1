# Called by Test-Desktop.ps1 -Mode Migration. The only input target is a fresh Code profile.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Root,[Parameter(Mandatory)][string]$CodePath,
    [Parameter(Mandatory)][Management.Automation.FunctionInfo]$Entry)
$ErrorActionPreference='Stop'
$run=Split-Path -Leaf $Root
if ($run -notmatch '^[a-f0-9]{32}$' -or !(Test-Path -LiteralPath $CodePath -PathType Leaf) -or
    (Split-Path -Leaf $CodePath) -ne 'Code.exe') { throw 'Expected a private test directory and Code.exe' }
$profileDir=Join-Path $Root 'CodeProfile'
$userDir=Join-Path $profileDir 'User'
if(Test-Path -LiteralPath $profileDir) {throw 'Profile must be new'}
[void][IO.Directory]::CreateDirectory($userDir)
$scratch=Join-Path $Root 'Probe.txt'
$title="CuaMux-$run"
$marker='CuaMuxProbe'+$run.Substring(0,6)
$preferences=@{
    'window.title'=$title+' ${activeEditorShort}'
    'workbench.startupEditor'='none'
    'workbench.tips.enabled'=$false
    'files.autoSave'='afterDelay'
    'files.autoSaveDelay'=350
    'editor.accessibilitySupport'='on'
    'editor.cursorBlinking'='solid'
    'update.mode'='none'
    'extensions.autoCheckUpdates'=$false
    'telemetry.telemetryLevel'='off'
}
[IO.File]::WriteAllText((Join-Path $userDir 'settings.json'),($preferences|ConvertTo-Json))
[IO.File]::WriteAllText($scratch,'Original')
$wake=& $Entry wake
Assert-Check ($wake.online -and !$wake.simulated -and $wake.executorReady -and $wake.driverReady) 'Driver unavailable'
Record-Check 'PASS real executor and driver ready'
$appMap=@{probe=@{file=$CodePath;arguments=@('--new-window','--force-renderer-accessibility','--disable-extensions',
    '--skip-welcome','--skip-release-notes',('--user-data-dir='+$profileDir),$scratch)}}
[IO.File]::WriteAllText((Join-Path $Root 'Config/Applications.local.json'),($appMap|ConvertTo-Json -Depth 4))
$binding=$null
$editor=$null
try {
    try { $window=& $Entry launch probe -ConfirmAction -Title "$title Probe.txt" -TimeoutMs 45000 -IntervalMs 250 }
    catch {
        if ($_.Exception.Data['detail'].started) {
            $editor=Get-Process -Id $_.Exception.Data['detail'].pid -ErrorAction SilentlyContinue
        }
        throw
    }
    $editor=Get-Process -Id $window.details.pid
    Assert-Check ($editor.Path -eq $CodePath) 'Unexpected executable'
    $observed=& $Entry waitWindow -ProcessId $editor.Id -Title "$title Probe.txt" -TimeoutMs 10000 -IntervalMs 250
    Assert-Check ($observed.id -eq $window.id) 'Launched window changed'
    Assert-Check (!$editor.HasExited -and $window.details.privilege -eq 'standard') 'Unexpected editor privilege'
    $reserved=& $Entry reserve
    $binding=& $Entry bind -Session $reserved.session -WindowId $window.id -ProcessId $editor.Id -ProbeMode off
    Assert-Check ($reserved.session -eq $binding.session -and (& $Entry owner).owners[0].session -eq $binding.session) 'Lease changed'
    Record-Check 'PASS configured application launch, reserve, bind and owner'
    Record-Check "PASS exact PID plus title then window ID, standard Code PID $($editor.Id)"
    # Hand off a dedicated, unprivileged binding. Rotation cannot steal the controller's grant.
    $share=& $Entry acquire -Owner verify -WindowId $window.id -ProcessId $editor.Id -ProbeMode off
    $null=& $Entry identity -Owner verify -ExportTo (Join-Path $Root 'Resume.dpapi')
    $proof=& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'Test-Session.ps1') -Root $Root -Phase LiveRead
    Assert-Check ($LASTEXITCODE -eq 0 -and $proof.StartsWith($share.session+' ')) 'Cross-process resume failed'
    Record-Check "PASS second process info, shot and heartbeat, image $(($proof -split ' ')[1])"
    $tree=& $Entry tree -TimeoutMs 20000
    $matched=$null
    foreach ($node in $tree.tree.nodes) {
        if (!$node.name -or $node.protected -or $node.nameLength -or $node.nameTruncated) { continue }
        $candidate=& $Entry find -Snapshot $tree.snapshot -Role $node.role -ExactName $node.name -Interactive $node.actionable -Count 2
        if ($candidate.matches -eq 1) { $matched=$candidate.nodes[0];break }
    }
    Assert-Check ($null -ne $matched) 'No unique accessible node'
    $detail=& $Entry element -Snapshot $tree.snapshot -Element $matched.id
    $part=& $Entry element -Snapshot $tree.snapshot -Element $matched.id -Field name -Count 2
    $read=$part.text
    while ($null -ne $part.nextOffset) {
        $part=& $Entry element -Snapshot $tree.snapshot -Element $matched.id -Field name -Offset $part.nextOffset -Count 256
        $read+=$part.text
    }
    Assert-Check ($detail.node.id -eq $matched.id -and $read -ceq $matched.name) 'Element text mismatch'
    Record-Check "PASS tree=$($tree.tree.total) unique role=$($matched.role) path=$($detail.path.Count) textLength=$($read.Length)"
    $image=& $Entry shot -Preset small -Format jpeg -Quality 82 -Cursor -Save -PassThru
    $bytes=[Convert]::FromBase64String($image.base64)
    Assert-Check ($bytes[0] -eq 255 -and $bytes[1] -eq 216 -and $image.path.EndsWith('.jpg') -and
        [IO.File]::ReadAllBytes($image.path).Length -eq $bytes.Length -and $image.frame.width -le 640) 'JPEG capture or save'
    try { $null=& $Entry shot $image.path -Save -Format jpeg; throw 'Overwrote image' }
    catch { if ($_.Exception.Message -ne 'DESTINATION_EXISTS') {throw} }
    Record-Check "Frame window=$($image.frame.window.width)x$($image.frame.window.height) raw=$($image.frame.source.width)x$($image.frame.source.height) offset=$($image.frame.imageBounds.x),$($image.frame.imageBounds.y) dpi=$($image.frame.dpi)"
    $projected=& $Entry snapshot -Id $tree.snapshot -Frame $image.frame.id -Count 100
    Assert-Check (@($projected.nodes|Where-Object screenshot).Count -gt 0) 'No mapped elements'
    $crop=& $Entry shot -Region 0,0,250,160 -MaxDimension 125
    Assert-Check ($crop.frame.width -eq 125 -and $crop.frame.height -eq 80) 'Crop failed'
    try { $null=& $Entry snapshot -Frame $image.frame.id; throw 'Old projection still allowed' }
    catch { if ($_.Exception.Message -ne 'STALE_FRAME') {throw} }
    Record-Check "PASS JPEG both outputs bytes=$($bytes.Length), no overwrite, projection, crop and stale frame"
    $newTree=& $Entry tree
    $prior=& $Entry snapshot -Id $tree.snapshot -Count 1
    Assert-Check (!$prior.actionable -and (& $Entry snapshot -Id $newTree.snapshot -Count 1).actionable) 'Snapshot lifetime'
    Record-Check 'PASS historical snapshot remains read-only and current snapshot remains usable'
    $delta=& $Entry diff -Against $tree.snapshot -Id $newTree.snapshot -Summary
    $historyPage=& $Entry snapshot -Id $newTree.snapshot -Count 90 -Paged -Full
    $pages=@(& $Entry results)
    Assert-Check ($null -ne $delta.counts -and $pages.resultId -contains $historyPage.resultId) 'Diff or stored result'
    $null=& $Entry dropResult -Id $historyPage.resultId
    $null=& $Entry dropSnapshot -Id $tree.snapshot
    $null=& $Entry clearSnapshots
    Assert-Check (@(& $Entry snapshots).Count -eq 1) 'Expected one protected current snapshot'
    Record-Check 'PASS diff summary, result list, drop, clear and current protection'
    $null=& $Entry waitStable -Samples 3 -IntervalMs 120 -Region 0,0,150,25 -TimeoutMs 8000
    $watch=& $Entry waitChange -IntervalMs 120 -Queue -TimeoutMs 10000
    Start-Sleep -Milliseconds 850
    $progress=& $Entry history -Id $watch.taskId
    Assert-Check ($progress.state -eq 'running') 'Wait finished before stimulus'
    [IO.File]::WriteAllText($scratch,('Changed by test '+$run))
    $end=[Environment]::TickCount64+12000
    do {
        Start-Sleep -Milliseconds 200
        $observed=& $Entry task -Id $watch.taskId
    } while (!$observed.steps -and [Environment]::TickCount64 -lt $end)
    Assert-Check ($observed.steps[0].status -eq 'completed' -and $observed.steps[0].dispatch -eq 'notSent') 'Change not observed'
    Record-Check 'PASS region stable and queued visual change after scratch update'
    $current=& $Entry info
    if (!$current.details.focused) {Record-Check 'WAIT user focus on private Probe.txt (no activation)'}
    $null=& $Entry waitFocus -TimeoutMs 90000
    $current=& $Entry info
    Assert-Check ($current.details.pid -eq $editor.Id -and $current.details.title -ceq "$title Probe.txt" -and
        $current.details.focused -and !$editor.HasExited) 'Scratch editor not focused'
    if ($current.details.pointerInside) {
        $null=& $Entry waitPointerInside -TimeoutMs 1800
        Record-Check 'PASS pointer already inside, no movement requested'
    } else {
        try { $null=& $Entry waitPointerInside -TimeoutMs 550; Record-Check 'PASS pointer entered' }
        catch {
            if ($_.Exception.Message -notin 'DEADLINE_EXPIRED','Deadline','Cancelled') {throw}
            Record-Check "PASS pointer remained outside, wait ended $($_.Exception.Message)"
        }
    }
    $frame=(& $Entry shot -Preset small).frame
    $motion=& $Entry movePointer -Frame $frame.id -Space normalized -X 0.53 -Y 0.54 -Foreground -TimeoutMs 4500
    Assert-Check ($motion.steps[0].effect -eq 'verified') 'Pointer not verified'
    $typed=& $Entry type -Text $marker -Foreground -WaitForFocus -AfterShot -Preset small -TimeoutMs 8000
    Assert-Check ($typed.frame.width -le 640 -and $typed.base64.Length -gt 100 -and !$typed.path) 'Post-action frame missing'
    Record-Check 'PASS foreground move verified and post-action capture returned in memory'
    $history=& $Entry history -Id $typed.taskId
    Assert-Check ($history.dispatch -eq 'sent' -and $history.lastCompleted -eq 1) 'No delivery receipt'
    $until=[Environment]::TickCount64+6000
    do {
        Start-Sleep -Milliseconds 200
        $updated=[IO.File]::ReadAllText($scratch)
    } while (!$updated.Contains($marker) -and [Environment]::TickCount64 -lt $until)
    Assert-Check (($updated.Split($marker,[StringSplitOptions]::None)).Length -eq 2) 'Expected exactly one insertion in scratch file'
    Record-Check 'PASS focused input dispatched once, verified independently in autosaved scratch file'
    $pending=& $Entry waitStable -Queue -Samples 100 -IntervalMs 200 -TimeoutMs 20000
    Start-Sleep -Milliseconds 350
    $null=& $Entry emergency
    $end=[Environment]::TickCount64+5000
    do {
        $entryState=& $Entry history -Id $pending.taskId
    } while ($entryState.state -ne 'finished' -and [Environment]::TickCount64 -lt $end)
    Assert-Check ($entryState.dispatch -eq 'notSent' -and $entryState.code -eq 'STOPPED') 'Unexpected stop receipt'
    Record-Check "PASS software stop, sanitized history after stop, dispatch=$($entryState.dispatch)"
} finally {
    if ($binding) { $null=& $Entry release -Session $binding.session }
    if ($editor -and !$editor.HasExited -and $editor.Path -eq $CodePath) {
        $editor.Refresh()
        if ($editor.MainWindowTitle.StartsWith($title)) {
            [void]$editor.CloseMainWindow()
            Record-Check "Private editor exited=$($editor.WaitForExit(8000))"
        }
    }
}
