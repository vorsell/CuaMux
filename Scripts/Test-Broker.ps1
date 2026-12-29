# Explicit interactive Windows acceptance. No key injection, mouse actions, edits or stored window content.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Library,
    [Parameter(Mandatory)][int]$AdminPid,
    [Parameter(Mandatory)][int]$StandardPid,
    [switch]$Activate,
    [switch]$CheckLoss
)
$ErrorActionPreference='Stop'
if ($CheckLoss -and ($Activate -or (Get-Process CuaMux.Client,CuaMux.Broker -ErrorAction SilentlyContinue))) {
    throw 'Read-loss test needs isolated processes and no activation'
}
if ($AdminPid -eq $StandardPid) {throw 'Need different Code processes'}
if (!(Test-Path -LiteralPath $Library -PathType Leaf) -or
    (Get-FileHash -LiteralPath $Library -Algorithm SHA256).Hash -ne '46839334D3EC05076390880EEB686B8B8367695CC53B6AB7804A6ACB8EA3AB96') { throw 'Unexpected driver' }
if (!('CuaMuxChecks.Front' -as [type])) {
    Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
namespace CuaMuxChecks;
public static class Front {
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    public static int Pid(){GetWindowThreadProcessId(GetForegroundWindow(),out int pid);return pid;}
}
'@
}
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
foreach ($dir in 'Scripts','Config') { [void][IO.Directory]::CreateDirectory((Join-Path $test $dir)) }
$report=Join-Path $test 'Report.txt'
function Record-Check([string]$message){Add-Content -LiteralPath $report -Value $message; Write-Output $message}
function Assert-Check([bool]$condition,[string]$message){if (!$condition){throw $message}}
function Assert-Denied([scriptblock]$call) {
    try { $null=& $call; throw 'Unexpected permission' }
    catch { if($_.Exception.Message -ne 'PERMISSION_REQUIRED'){throw} }
}
function Find-CodeTarget([int]$codePid) {
    Assert-Check ((Get-Process -Id $codePid).ProcessName -eq 'Code') 'Expected Code'
    $items=@(& $cu windows -ProcessId $codePid)
    Assert-Check ($items.Count -eq 1 -and $items[0].details.pid -eq $codePid -and
        $items[0].details.state -ne 'minimized') 'Need a unique visible Code window'
    return $items[0]
}
function Get-ApprovedGrant([string]$context,[string[]]$allowed) {
    $request=& $cu request -Context $context -Kind elevation -Abilities $allowed -MaxOperations 4 -DurationSeconds 90
    Assert-Check ($request.next -eq 'askUserThenConfirm' -and $request.state -eq 'pending') 'Expected two-step'
    $granted=& $cu confirm -Context $context -Id $request.requestId -Version $request.version
    Assert-Check ($granted.state -eq 'active' -and $granted.remainingOperations -eq 4) 'Not active'
    return $granted
}
# Called only from Test-Broker.ps1 -CheckLoss after an authorized read and revocation.
# The helper has already left the UAC desktop when the real wait starts. A prompt
# during the wait could cancel it before the disconnect being tested.
function Test-ActiveReadLoss([int]$BrokerPid) {
    $tag=Split-Path -Leaf $test
    $guard=Join-Path $PSScriptRoot 'Test-BrokerLoss.ps1'
    $prefix="Local\CuaMux-ReadLoss-$tag-$BrokerPid"
    $gate=[Threading.EventWaitHandle]::new($false,'ManualReset',"$prefix-Go")
    $armed=[Threading.EventWaitHandle]::new($false,'ManualReset',"$prefix-Ready")
    $helper=$null
    try {
        Record-Check 'READY UAC for guarded test termination. Keep a standard window in front.'
        $helper=Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -Verb RunAs -WindowStyle Hidden -ArgumentList @(
            '-NoProfile','-NonInteractive','-File',('"{0}"' -f $guard),'-TestId',$tag,
            '-DisposablePid',$BrokerPid,'-WaitForRead'
        ) -PassThru
        Assert-Check ($armed.WaitOne(12000)) 'Guarded test helper not ready'
        $limit=[DateTime]::UtcNow.AddSeconds(25)
        do {
            Start-Sleep -Milliseconds 300
            $s=& $cu status
            $front=[CuaMuxChecks.Front]::Pid()
        } until ((!$s.locked -and $s.emergencyStop.source -eq 'elevated' -and $front -gt 0 -and $front -ne $AdminPid) -or [DateTime]::UtcNow -gt $limit)
        Assert-Check ($s.instance -eq $start.instance -and !$s.locked -and !$s.stopped -and $s.elevatedListenerReady -and
            $s.brokerOnline -and $front -gt 0 -and $front -ne $AdminPid) 'Did not return to the ordinary desktop'
        $null=Get-ApprovedGrant high @('read')
        $work=& $cu run -Context high -Queue -TimeoutMs 45000 -TtlSeconds 45 -Steps @(
            @{action='waitFocus';intervalMs=200},@{action='tree'})
        $limit=[DateTime]::UtcNow.AddSeconds(6)
        do {
            Start-Sleep -Milliseconds 250
            $r=& $cu history -Context high -Id $work.taskId
        } until ($r.submitted -or $r.ended -or [DateTime]::UtcNow -gt $limit)
        $s=& $cu status
        Assert-Check ($r.state -eq 'running' -and $r.submitted -eq 1 -and !$r.received -and $s.elevatedExecutorReady -and
            $s.active -eq 1 -and !$s.locked -and !$s.stopped -and [CuaMuxChecks.Front]::Pid() -ne $AdminPid) 'No confirmed in-flight read'
        Record-Check 'PASS read-only waitFocus outstanding, second tree not submitted'
        [void]$gate.Set()
        Assert-Check ($helper.WaitForExit(12000) -and $helper.ExitCode -eq 0) 'Guarded test termination failed'
    } finally {
        $armed.Dispose()
        $gate.Dispose()
        if ($helper) { $helper.Dispose() }
    }
    $limit=[DateTime]::UtcNow.AddSeconds(18)
    do {
        Start-Sleep -Milliseconds 350
        $after=& $cu status
        $listener=$after.emergencyStop
        $restored=!$after.brokerOnline -and !$after.brokerClosing -and !$after.elevatedListenerReady -and
            !$after.elevatedExecutorReady -and !$after.active -and !$after.queued -and !$after.locked -and
            !$listener.switching -and $listener.hookReady -and $listener.source -eq 'local'
    } until ($restored -or [DateTime]::UtcNow -ge $limit)
    $r=& $cu history -Context high -Id $work.taskId
    Record-Check "After loss restored=$restored fallback=$($listener.fallback) result=$($r.code) submitted=$($r.submitted)/$($r.total) received=$($r.received) dispatch=$($r.dispatch)"
    Assert-Check ($restored -and $after.auditHealthy -and $after.instance -eq $start.instance -and
        $listener.fallback -eq 'BROKER_EXITED' -and !$after.stopped -and $after.epoch -eq $s.epoch) 'Missing takeover or unexpected stop'
    Assert-Check ($r.state -eq 'finished' -and $r.code -and $r.code -ne 'OK' -and $r.submitted -eq 1 -and $r.total -eq 2 -and
        $r.received -le 1 -and $r.dispatch -ne 'sent' -and $after.execution.submitted -eq $s.execution.submitted) 'Unexpected trailing dispatch'
    Assert-Denied {& $cu tree -Context high}
    $normalAfter=& $cu tree -Context normal -Depth 1 -MaxChildren 3 -TimeoutMs 16000
    Assert-Check ($normalAfter.snapshot -and $normalAfter.observed.privilege -eq 'standard') 'Lost ordinary session'
    Record-Check 'PASS no trailing tree, elevated permission refused, standard tree succeeded, local hook ready'
    $pending=& $cu run -Context normal -Queue -TtlSeconds 130 -Steps @(@{action='wait';delayMs=115000},@{action='tree'})
    $prepared=& $cu status
    Assert-Check ($prepared.active -eq 1 -and !$prepared.stopped -and $prepared.emergencyStop.source -eq 'local') 'No pending standard job'
    Record-Check 'READY physical Ctrl+F10 once in a standard window'
    $limit=[DateTime]::UtcNow.AddSeconds(100)
    do {
        Start-Sleep -Milliseconds 350
        $final=& $cu status
    } until (($final.stopped -and $final.stop.stopConfirmed -and !$final.active) -or [DateTime]::UtcNow -ge $limit)
    $record=& $cu history -Context normal -Id $pending.taskId
    Assert-Check ($final.stopped -and $final.stop.stopConfirmed -and $final.stop.userResume -and $final.stop.origin -eq 'local' -and
        $final.epoch -eq $prepared.epoch+1 -and !$final.active -and !$final.queued -and $record.submitted -eq 1 -and
        $record.code -eq 'STOPPED' -and $record.dispatch -eq 'notSent') 'Unexpected physical stop result'
    try { $null=& $cu resume -Epoch $final.epoch;throw 'Client resumed physical stop' }
    catch { if ($_.Exception.Message -ne 'USER_RESUME_REQUIRED') {throw} }
    Record-Check 'PASS exactly one physical local stop, no trailing step, client cannot resume'
}
function Test-Focus([string]$context,[int]$from,[int]$to) {
    Assert-Check ([CuaMuxChecks.Front]::Pid() -eq $from) 'Foreground changed, no replay'
    $reply=& $cu activate -Context $context -TimeoutMs 6000
    $samples=@([CuaMuxChecks.Front]::Pid())
    foreach($delay in 100,300,600){Start-Sleep -Milliseconds $delay; $samples+=[CuaMuxChecks.Front]::Pid()}
    Record-Check "activate $from -> $to dispatch=$($reply.steps[0].dispatch) effect=$($reply.steps[0].effect) actual=$($samples -join ',')"
    if ($context -eq 'high') { Assert-Check ($reply.observed.privilege -eq 'elevated') 'Missing elevated target evidence' }
    Assert-Check ($reply.steps[0].effect -eq 'verified' -and @($samples|Where-Object { $_ -ne $to }).Count -eq 0) 'No stable activation'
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
    elevation=@{notification='always'};gui=@{startup='off'};sounds=@{enabled=$false}}
if ($CheckLoss) {
    $settings.idleSeconds=300
    $settings.executorIdleSeconds=300
    $settings.emergencyStop=@{enabled=$true;hotkey='Ctrl+F10';consume=$true;followElevation=$true}
}
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 6))
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
$online=$false
try {
    Record-Check "Report=$report"
    $start=& $cu start
    $online=$true
    Assert-Check (!$start.simulated -and !$start.brokerOnline) 'Expected live ordinary Manager'
    if ($CheckLoss) {
        Assert-Check ($start.emergencyStop.hookReady -and $start.emergencyStop.source -eq 'local') 'No local listener'
    }
    $a=Find-CodeTarget $AdminPid
    $b=Find-CodeTarget $StandardPid
    Record-Check "ordinaryPid=$StandardPid level=$($b.details.privilege) adminPid=$AdminPid ordinaryView=$($a.details.privilege)"
    Assert-Check ($a.details.privilege -in 'elevated','unknown' -and $b.details.privilege -eq 'standard') 'Unexpected levels'
    $null=& $cu acquire $b.id -ProcessId $StandardPid -Context normal -ProbeMode off
    Assert-Denied { & $cu acquire $a.id -ProcessId $AdminPid -Context high -ProbeMode off }
    $null=& $cu acquire $a.id -ProcessId $AdminPid -Context high -Elevated -ProbeMode off
    Assert-Denied { & $cu tree -Context high }
    Record-Check 'PASS pending binding cannot read before approval. Starting Broker through UAC'
    $old=@(Get-Process -Name CuaMux.Broker -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
    $ready=& $cu start -Elevated -TimeoutMs 110000
    Assert-Check ($ready.instance -eq $start.instance -and $ready.brokerOnline -and
        !$ready.elevatedExecutorReady -and [bool]$ready.elevatedListenerReady -eq [bool]$CheckLoss) 'Incorrect prestart state'
    if ($CheckLoss) {
        $children=@(Get-Process -Name CuaMux.Broker | Where-Object Id -notin $old)
        Assert-Check ($children.Count -eq 1 -and $ready.emergencyStop.source -eq 'elevated') 'Expected one isolated Broker with listener'
    }
    Assert-Denied { & $cu tree -Context high }
    Record-Check 'PASS same Manager, Broker online without worker or grants'
    $allowed=if($Activate){@('read','activate')}else{@('read')}
    $high=Get-ApprovedGrant high $allowed
    $tree=& $cu tree -Context high -Depth 1 -MaxChildren 3 -TimeoutMs 18000
    Assert-Check ($tree.snapshot -and $tree.steps[0].status -eq 'completed') 'Missing tree'
    Assert-Check ($tree.observed.privilege -eq 'elevated') 'Expected elevated target reported by worker'
    $now=& $cu status
    Assert-Check ($now.elevatedExecutorReady -and $now.brokerOnline) 'Expected live elevated worker'
    Record-Check "PASS elevated tree coverage=$($tree.accessibility.coverage) count=$($tree.accessibility.count)"
    if($Activate){
        $normal=Get-ApprovedGrant normal @('activate')
        $front=[CuaMuxChecks.Front]::Pid()
        $expected=2
        if ($front -notin $StandardPid,$AdminPid) {
            # Explicitly bring only the approved normal window forward. Never interact with the prior foreground.
            Record-Check "Preparing selected window, prior foreground pid=$front"
            $prepare=& $cu activate -Context normal -Elevated -TimeoutMs 6000
            Start-Sleep -Milliseconds 600
            Assert-Check ($prepare.steps[0].effect -eq 'verified' -and
                [CuaMuxChecks.Front]::Pid() -eq $StandardPid) 'Failed to prepare normal window'
            $expected++
        }
        if([CuaMuxChecks.Front]::Pid() -eq $StandardPid){
            Test-Focus high $StandardPid $AdminPid
            Test-Focus normal $AdminPid $StandardPid
        } else {
            Test-Focus normal $AdminPid $StandardPid
            Test-Focus high $StandardPid $AdminPid
        }
        $events=& $cu notifications
        $activations=@($events.items|Where-Object operation -eq 'activate')
        Assert-Check ($activations.Count -eq $expected) 'Expected both routes to use Broker'
        Record-Check 'PASS two metered Broker activations confirmed'
        $null=& $cu revoke -Context normal -Id $normal.requestId
    }
    $null=& $cu revoke -Context high -Id $high.requestId
    Assert-Denied {& $cu tree -Context high}
    $null=& $cu info -Context normal
    Record-Check 'PASS revoked read refused, standard session retained'
    if ($CheckLoss) { Test-ActiveReadLoss $children[0].Id; return }
    $null=& $cu brokerStop
    $final=& $cu status
    $null=& $cu info -Context normal
    Assert-Check (!$final.brokerOnline -and $final.executorReady -and $final.instance -eq $start.instance) 'Ordinary Manager affected'
    Record-Check 'PASS revocation, Broker shutdown and ordinary session continuity'
} catch {
    Record-Check "FAILED $($_.Exception.Message) line=$($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    if($online) {try{$null=& $cu stop -Now}catch{Write-Warning $_.Exception.Message}}
    Remove-Module -ModuleInfo $module
}
