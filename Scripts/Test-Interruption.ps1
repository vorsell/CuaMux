# Test-Desktop.ps1 supplies the private executable, session, report and local module.
# Lock and Sleep require the operator. This script never requests a power transition.
if ($Mode -notin 'InterruptionCheck','Lock','Sleep','ExecutorLoss' -or !$online -or $started.simulated -or
    !$fixture -or $fixture.HasExited -or $fixture.MainModule.FileName -ne $exe -or
    $binding.details.pid -ne $fixture.Id -or $start.clicks -ne 0) { throw 'Private fixture required' }

function Read-TestPowerEvents([datetime]$since) {
    $filter=@{LogName='System';ProviderName='Microsoft-Windows-Kernel-Power';Id=42,107;StartTime=$since}
    try { Get-WinEvent -FilterHashtable $filter -MaxEvents 12 -ErrorAction Stop }
    catch { if ($_.FullyQualifiedErrorId -notlike 'NoMatchingEventsFound*') {throw} }
}
function Check-InterruptionTask([string]$label,[string]$id,[int]$count) {
    $entry=& $cu history -Id $id
    Record-Check "$label state=$($entry.state) code=$($entry.code) submitted=$($entry.submitted) received=$($entry.received) dispatch=$($entry.dispatch)"
    Assert-Check ($entry.state -eq 'finished' -and $entry.code -eq 'STOPPED' -and
        $entry.submitted -eq $count -and $entry.dispatch -eq 'notSent') "Unexpected receipt $label"
}
if ($Mode -in 'Lock','Sleep') { Assert-Check $start.observeSession 'Missing Windows session notifications' }
if ($Mode -eq 'Sleep') { $null=Get-WinEvent -LogName System -MaxEvents 1 -ErrorAction Stop }
$oldNode=Get-Node 'Fixture Count'
$crop=@($($start.x+15),$($start.y+40),220,80)
$oldImage=& $cu shot -Region $crop -MaxDimension 110
$oldFrame=$oldImage.frame.id
$oldSnapshot=& $cu snapshot -Id $oldNode.Snapshot -Count 1
Assert-Check ($oldImage.frameActionable -and $oldFrame -and $oldSnapshot.actionable) 'References unusable before interruption'
$oldImage=$null
$before=& $cu status
Assert-Check (!$before.locked -and !$before.stopped -and $before.emergencyStop.hookReady -and
    $before.emergencyStop.source -eq 'local' -and $before.auditHealthy) 'Initial desktop unavailable'
# Waiting and deferred work are read-only, even if the operator misses the time window.
$running=& $cu run -Queue -TtlSeconds 170 -Steps @(@{action='wait';delayMs=145000},@{action='tree'})
$backlog=& $cu run -Queue -TtlSeconds 170 -Steps @(@{action='tree'})
$ready=& $cu status
Record-Check "Baseline epoch=$($ready.epoch) active=$($ready.active) queued=$($ready.queued) submitted=$($ready.execution.submitted) coverage=$($ready.emergencyStop.coverage)"
Assert-Check ($ready.active -eq 1 -and $ready.queued -eq 1 -and $ready.epoch -eq $before.epoch -and
    $ready.execution.submitted -eq ($before.execution.submitted+1)) 'Failed to stage both tasks'
if ($Mode -eq 'ExecutorLoss') {
    $path=Join-Path $bin 'CuaMux.Executor/release/CuaMux.Executor.exe'
    $targets=@(Get-Process -Name CuaMux.Executor | Where-Object Path -eq $path)
    Assert-Check ($targets.Count -eq 1 -and $tag -match '^[a-f0-9]{32}$' -and
        $bin -eq (Join-Path $root "Results/DesktopTests/$tag/Results/bin")) 'No unique private worker'
    $targetProcess=$targets[0]
    try {
        $null=$targetProcess.Handle
        Assert-Check (!$targetProcess.HasExited -and $targetProcess.MainModule.FileName -eq $path) 'Wrong worker'
        $targetProcess.Kill()
        Assert-Check ($targetProcess.WaitForExit(5000)) 'Worker did not exit'
    } finally { $targetProcess.Dispose() }
    $limit=[datetime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 250
        $lost=& $cu status
    } until ((!$lost.executorReady -and !$lost.sessions -and !$lost.active -and !$lost.queued) -or [datetime]::UtcNow -ge $limit)
    Assert-Check ($lost.instance -eq $before.instance -and !$lost.executorReady -and !$lost.sessions -and
        !$lost.active -and !$lost.queued -and $lost.emergencyStop.hookReady) 'Worker loss not contained'
    $executing=& $cu history -Id $running.taskId
    $queued=& $cu history -Id $backlog.taskId
    Record-Check "Running code=$($executing.code) submitted=$($executing.submitted) dispatch=$($executing.dispatch) queued code=$($queued.code) submitted=$($queued.submitted) dispatch=$($queued.dispatch)"
    Assert-Check ($executing.state -eq 'finished' -and $executing.code -ne 'OK' -and $executing.submitted -eq 1 -and
        $queued.state -eq 'finished' -and $queued.code -eq 'SESSION_EXPIRED' -and $queued.submitted -eq 0 -and
        $queued.dispatch -eq 'notSent' -and $lost.execution.submitted -eq $ready.execution.submitted) 'Unexpected work after disconnect'
    try { $null=& $cu info -Session $binding.session; throw 'Old session survived worker loss' }
    catch { if ($_.Exception.Message -ne 'SESSION_EXPIRED') {throw} }
    $replacement=& $cu acquire "CuaMux-Check-$tag" -ProcessId $fixture.Id -ProbeMode off
    $state=& $cu status
    Assert-Check ($state.instance -eq $ready.instance -and $state.generation -and $state.generation -ne $ready.generation -and
        $replacement.session -ne $binding.session -and $replacement.details.pid -eq $fixture.Id) 'Failed lazy worker restart'
    $binding=$replacement
    Record-Check 'PASS old session expired and fresh worker bound to original fixture'
} else {
    $since=Get-Date
    $lastTime=[datetime]::UtcNow
    $limit=$lastTime.AddSeconds(115)
    $lockedSeen=$false
    $secure=$false
    $maxGap=0
    $denied=$false
    $lockedSamples=0
    $earlySamples=0
    $stable=0
    Record-Check "READY $Mode at $($since.ToString('O'))"
    if ($Mode -eq 'InterruptionCheck') {
        $halt=& $cu emergency
        Assert-Check ($halt.epoch -eq $ready.epoch+1) 'No software stop'
        $null=& $cu resume -Epoch $halt.epoch
    }
    do {
        Start-Sleep -Milliseconds 450
        $state=& $cu status
        $now=[datetime]::UtcNow
        $maxGap=[math]::Max([double]$maxGap,($now-$lastTime).TotalSeconds)
        $lastTime=$now
        $events=Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
        $osLocked=$events.sessionLockAt -gt $events.sessionUnlockAt
        if ($osLocked -and $events.sessionLockAt -lt ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()-1500)) {
            $lockedSamples++
            if (!$state.locked) { $earlySamples++ }
            elseif (!$denied -and $Mode -eq 'Lock') {
                # Read-only and bound to this test's private counter even if the user unlocks.
                try { $null=& $cu tree -Depth 1 -MaxChildren 1 }
                catch {
                    if ($_.Exception.Message -notin 'STOPPED','DESKTOP_LOCKED') {throw}
                    $denied=$true
                    Record-Check "While locked rejected read=$($_.Exception.Message)"
                }
            }
        }
        if ($state.locked) {
            if (!$lockedSeen) { Record-Check "LOCKED epoch=$($state.epoch) active=$($state.active) queued=$($state.queued) coverage=$($state.emergencyStop.coverage)" }
            $lockedSeen=$true
            if ($state.emergencyStop.coverage -eq 'secureDesktop') { $secure=$true }
        }
        $transition=switch($Mode) {
            'InterruptionCheck' { $state.epoch -gt $ready.epoch }
            'Lock' { $lockedSeen -and $events.sessionLockAt -gt 0 -and !$osLocked }
            'Sleep' { $maxGap -ge 5 -and !$osLocked }
        }
        if ($transition -and !$state.locked -and !$state.active -and !$state.queued) { $stable++ } else { $stable=0 }
    } until ($stable -ge 2 -or $now -ge $limit)
    Record-Check "Windows lockAt=$($events.sessionLockAt) unlockAt=$($events.sessionUnlockAt) samplesWhileLocked=$lockedSamples premature=$earlySamples"
    Assert-Check ($stable -ge 2 -and $earlySamples -eq 0) 'Premature or missing desktop recovery'
    Record-Check "After $Mode epoch=$($state.epoch) locked=$($state.locked) observedLock=$lockedSeen secureCoverage=$secure longestGapSeconds=$([math]::Round($maxGap,2)) active=$($state.active) queued=$($state.queued) submitted=$($state.execution.submitted) cancelled=$($state.execution.cancelled)"
    if ($Mode -eq 'Sleep') {
        for ($n=0;$n -lt 10;$n++) {
            $events=@(Read-TestPowerEvents $since)
            $enter=$events | Where-Object Id -eq 42 | Select-Object -First 1
            $leave=$events | Where-Object { $_.Id -eq 107 -and $_.RecordId -gt $enter.RecordId } | Select-Object -First 1
            if ($enter -and $leave) {break}
            Start-Sleep -Seconds 1
        }
        Assert-Check ($null -ne $enter -and $null -ne $leave) 'No paired sleep/resume in System log'
        $level=(([xml]$enter.ToXml()).Event.EventData.Data | Where-Object Name -eq 'EffectiveState').'#text'
        Record-Check "Kernel-Power 42=$($enter.RecordId) 107=$($leave.RecordId) effectiveState=$level"
    }
    Assert-Check ($transition -and !$fixture.HasExited -and !$state.locked -and !$state.stopped -and
        $state.instance -eq $ready.instance -and $state.auditHealthy) 'No return to the same usable instance'
    if ($Mode -eq 'Lock') {Assert-Check ($secure -and $denied -and $lockedSamples -ge 2) 'No sustained lock and verified read refusal'}
    if ($Mode -ne 'InterruptionCheck') {Assert-Check ($state.epoch -ge $ready.epoch+2) 'No desktop boundary pair'}
    Check-InterruptionTask 'Running' $running.taskId 1
    Check-InterruptionTask 'Pending' $backlog.taskId 0
    Assert-Check ($state.execution.submitted -eq $ready.execution.submitted -and $state.execution.cancelled -gt $before.execution.cancelled) 'Missing cancellation or late dispatch'
}

try { $null=& $cu click -Frame $oldFrame -X 48 -Y 19; throw 'Previous frame was accepted' }
catch { if ($_.Exception.Message -ne 'STALE_FRAME') {throw} }
try { $null=& $cu click @oldNode; throw 'Previous control was accepted' }
catch { if ($_.Exception.Message -ne 'STALE_REFERENCE') {throw} }
Assert-Check ((Read-Counts).clicks -eq 0) 'Unexpected fixture click'
Record-Check 'PASS no replay, old frame and AXTree control refused'
$freshNode=Get-Node 'Fixture Count'
$freshPic=& $cu shot -MaxDimension 320
Assert-Check ($freshPic.frameActionable -and $freshPic.frame.id -ne $oldFrame -and $freshNode.Snapshot -ne $oldNode.Snapshot) 'References not refreshed'
$null=& $cu click @freshNode
$counts=Read-Counts
$endState=& $cu status
Record-Check "New control clicks=$($counts.clicks) activations=$($counts.activations) listener=$($endState.emergencyStop.source) coverage=$($endState.emergencyStop.coverage)"
Assert-Check ($counts.clicks -eq 1 -and $endState.emergencyStop.hookReady -and
    $endState.emergencyStop.source -eq 'local' -and $endState.emergencyStop.coverage -ne 'secureDesktop' -and
    $endState.instance -eq $ready.instance -and $endState.auditHealthy) 'Fresh operation or listener failed'
Record-Check "PASS $Mode, original manager, fresh capture and one verified counter click"
