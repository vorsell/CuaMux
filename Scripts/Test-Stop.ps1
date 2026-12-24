# Interactive only. User focuses the selected Code window and presses the physical key.
# No generated input, screenshots, saved titles or tree content.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Library,
    [Parameter(Mandatory)][int]$CodePid,
    [switch]$Elevated
)
$ErrorActionPreference='Stop'
if (!(Test-Path -LiteralPath $Library -PathType Leaf) -or
    (Get-FileHash -LiteralPath $Library -Algorithm SHA256).Hash -ne '8B00D7E43D37886DBA165BE7B16AC3D6038F3E7E3B29020340C61372D0C83AF7') { throw 'Unexpected driver' }
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
foreach ($dir in 'Scripts','Config') { [void][IO.Directory]::CreateDirectory((Join-Path $test $dir)) }
$report=Join-Path $test 'Report.txt'
function Record-Check([string]$message){Add-Content -LiteralPath $report -Value $message; Write-Output $message}
function Assert-Check([bool]$condition,[string]$message){if (!$condition){throw $message}}
function Find-CodeTarget([int]$codePid) {
    Assert-Check ((Get-Process -Id $codePid).ProcessName -eq 'Code') 'Expected Code'
    $items=@(& $cu windows -ProcessId $codePid)
    Assert-Check ($items.Count -eq 1 -and $items[0].details.pid -eq $codePid -and
        $items[0].details.state -ne 'minimized') 'Need a unique visible Code window'
    return $items[0]
}
function Get-ApprovedGrant([string]$context,[string[]]$allowed) {
    $request=& $cu request -Context $context -Kind elevation -Abilities $allowed -MaxOperations 4 -DurationSeconds 180
    Assert-Check ($request.next -eq 'askUserThenConfirm' -and $request.state -eq 'pending') 'Expected two-step'
    $granted=& $cu confirm -Context $context -Id $request.requestId -Version $request.version
    Assert-Check ($granted.state -eq 'active' -and $granted.remainingOperations -eq 4) 'Not active'
    return $granted
}
Copy-Item -LiteralPath @((Join-Path $PSScriptRoot 'Cu.psm1'),(Join-Path $PSScriptRoot 'Cu.Output.ps1'),(Join-Path $PSScriptRoot 'Cu.Windows.ps1')) -Destination (Join-Path $test 'Scripts')
foreach($name in 'CuaMux.Client','CuaMux.Executor','CuaMux.Broker'){
    $sub="Results/bin/$name/release"
    $dest=Join-Path $test $sub
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.exe','.dll','.json' |
        Copy-Item -Destination $dest
}
$settings=@{desktop=@{library=$Library;probeMode='off'};idleSeconds=15;requests=@{elevation='twoStep'};
    emergencyStop=@{enabled=$true;hotkey='Ctrl+F10';consume=$true;followElevation=$true}
    elevation=@{executorIdleSeconds=2}}
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 6))
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
$online=$false
try {
    Record-Check "Report=$report"
    $start=& $cu start
    $online=$true
    Assert-Check (!$start.simulated -and !$start.brokerOnline) 'Expected live ordinary Manager'
    $target=Find-CodeTarget $CodePid
    $expected='local'
    $level='standard'
    Assert-Check ($start.emergencyStop.hookReady -and $start.emergencyStop.source -eq 'local') "Local not armed $($start.emergencyStop.error)"
    if($Elevated){
        $expected='elevated'
        $level='elevated'
        Assert-Check ($target.details.privilege -in 'elevated','unknown') 'Expected admin target'
        $null=& $cu acquire $target.id -ProcessId $CodePid -Elevated -ProbeMode off -Context check
        Record-Check 'UAC requested for the temporary Broker'
        $ready=& $cu start -Elevated -TimeoutMs 140000
        Assert-Check ($ready.instance -eq $start.instance -and $ready.brokerOnline -and $ready.elevatedListenerReady) "No handoff $($ready.emergencyStop.fallback)"
        $high=Get-ApprovedGrant check @('read')
        $tree=& $cu tree -Context check -Depth 1 -MaxChildren 3 -TimeoutMs 18000
        Assert-Check ($tree.observed.privilege -eq 'elevated') 'High target not verified'
        $null=& $cu revoke -Context check -Id $high.requestId
        Start-Sleep -Milliseconds 3200
        $idle=& $cu status
        Assert-Check (!$idle.elevatedExecutorReady -and $idle.elevatedListenerReady) 'Listener did not survive worker retirement'
        Record-Check 'PASS high target, revocation and idle retirement without loss of listener'
        $high=Get-ApprovedGrant check @('read')
    } else {
        Assert-Check ($target.details.privilege -eq 'standard') 'Expected normal target'
        $null=& $cu acquire $target.id -ProcessId $CodePid -ProbeMode off -Context check
        $tree=& $cu tree -Context check -Depth 1 -MaxChildren 3 -TimeoutMs 18000
        Assert-Check ([bool]$tree.snapshot) 'Missing standard tree'
    }
    $batch=& $cu run -Context check -Queue -TtlSeconds 170 -Steps @(@{action='wait';delayMs=145000},@{action='tree'})
    $state=& $cu status
    $submitted=$state.execution.submitted
    $epoch=$state.epoch
    Assert-Check ($state.active -eq 1 -and $state.emergencyStop.source -eq $expected) 'No active wait'
    Record-Check "READY source=$expected target=$CodePid submitted=$submitted front=$($state.emergencyStop.foregroundPid) coverage=$($state.emergencyStop.coverage)"
    $deadline=[Environment]::TickCount64+120000
    do {
        Start-Sleep -Milliseconds 450
        $state=& $cu status
    } until ($state.stopped -or [Environment]::TickCount64 -ge $deadline)
    Assert-Check ($state.stopped) 'No physical stop observed before timeout'
    Start-Sleep -Milliseconds 1500
    $state=& $cu status
    $stop=$state.stop
    $exec=$state.execution
    $listener=$state.emergencyStop
    Record-Check "source=$($stop.origin) capturedPid=$($stop.capture.foregroundPid) front=$($listener.foregroundPid) level=$($listener.foreground) coverage=$($listener.coverage) epoch=$epoch->$($state.epoch)"
    Record-Check "capture=$($stop.capture.tick) fence=$($stop.blockedTick) ack=$($stop.confirmedTick) lastDispatch=$($exec.lastDispatchTick) lastReceipt=$($exec.lastReceiptTick) submitted=$($exec.submitted) completed=$($exec.completed) cancelled=$($exec.cancelled) unknown=$($exec.unknown) releaseUnconfirmed=$($exec.releaseUnconfirmed)"
    Assert-Check ($stop.origin -eq $expected -and $stop.capture.foregroundPid -eq $CodePid -and $stop.stopConfirmed -and
        $stop.userResume -and $state.epoch -eq ($epoch+1)) 'Incorrect stop source or duplicate'
    Assert-Check ($listener.hookReady -and $listener.foreground -eq $level -and $listener.foregroundPid -eq $CodePid -and
        $listener.coverage -eq 'sufficient') 'Unexpected coverage, keep target in front'
    Assert-Check ($state.active -eq 0 -and $state.queued -eq 0 -and $exec.submitted -eq $submitted -and
        $exec.cancelled -ge 1 -and $exec.lastDispatchTick -le $stop.blockedTick) 'Trailing dispatch'
    try { $null=& $cu resume -Epoch $state.epoch; throw 'Client resumed physical stop' }
    catch { if($_.Exception.Message -ne 'USER_RESUME_REQUIRED'){throw} }
    try { $null=& $cu tree -Context check; throw 'Unexpected read' }
    catch { if($_.Exception.Message -ne 'STOPPED'){throw} }
    Record-Check 'PASS one physical stop, no trailing tree, denied client resume and read'
    if($Elevated){
        $null=& $cu revoke -Context check -Id $high.requestId
        $null=& $cu brokerStop
        $state=& $cu status
        $local=$state.emergencyStop
        Assert-Check ($state.stopped -and !$state.brokerOnline -and !$state.elevatedListenerReady -and
            $local.hookReady -and $local.source -eq 'local') 'No fallback'
        Record-Check "PASS ordinary listener restored while stopped, fallback=$($local.fallback) coverage=$($local.coverage)"
    }
} catch {
    Record-Check "FAILED $($_.Exception.Message) line=$($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    if($online) {try{$null=& $cu stop}catch{Write-Warning $_.Exception.Message}}
    Remove-Module -ModuleInfo $module
}
