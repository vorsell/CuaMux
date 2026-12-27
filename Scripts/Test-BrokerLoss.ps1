# Test-Desktop -Mode BrokerLoss runs a single real Broker with no elevated task grant.
# Only the second invocation is privileged. It can terminate only this test's Broker.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{32}$')][string]$TestId,
    [ValidateRange(1,2147483647)][int]$DisposablePid,
    [switch]$WaitForRead
)
$ErrorActionPreference='Stop'
$base=Split-Path -Parent $PSScriptRoot
$privateRoot=Join-Path $base "Results/DesktopTests/$TestId"
$expected=Join-Path $privateRoot 'Results/bin/CuaMux.Broker/release/CuaMux.Broker.exe'
if ($PSBoundParameters.ContainsKey('DisposablePid')) {
    # No general purpose process name, arbitrary path, command or wildcard is accepted.
    $who=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (!$who.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'UAC required'}
    $target=Get-Process -Id $DisposablePid -ErrorAction Stop
    try {
        $null=$target.Handle
        if ($target.HasExited -or $target.ProcessName -ne 'CuaMux.Broker' -or
            $target.SessionId -ne [Diagnostics.Process]::GetCurrentProcess().SessionId -or
            $target.MainModule.FileName -ne $expected -or
            $target.StartTime.ToUniversalTime() -lt [IO.Directory]::GetCreationTimeUtc($privateRoot) -or
            $target.StartTime.ToUniversalTime() -lt [datetime]::UtcNow.AddMinutes(-3)) { throw 'Wrong test process' }
        if ($WaitForRead) {
            # Hold the verified process handle across the wait. No path, command,
            # process name or event name is supplied by the ordinary client.
            $prefix="Local\CuaMux-ReadLoss-$TestId-$DisposablePid"
            $gate=[Threading.EventWaitHandle]::OpenExisting("$prefix-Go")
            try {
                $armed=[Threading.EventWaitHandle]::OpenExisting("$prefix-Ready")
                try { [void]$armed.Set() } finally { $armed.Dispose() }
                if (!$gate.WaitOne(55000) -or $target.HasExited) {throw 'No live in-flight test'}
            } finally { $gate.Dispose() }
        }
        $target.Kill()
        if (!$target.WaitForExit(5000)) { throw 'Temporary Broker still alive' }
    } finally { $target.Dispose() }
    return
}
if ($Mode -ne 'BrokerLoss' -or $tag -cne $TestId -or $test -ne $privateRoot -or !$online -or
    $started.simulated -or $fixture.HasExited -or $binding.details.pid -ne $fixture.Id -or
    $fixture.MainModule.FileName -ne $exe -or !(Test-Path -LiteralPath $expected -PathType Leaf)) {
    throw 'Start with Test-Desktop -Mode BrokerLoss'
}
$before=& $cu status
Assert-Check (!$before.brokerOnline -and $before.emergencyStop.source -eq 'local' -and
    $before.emergencyStop.hookReady -and $before.auditHealthy) 'No local hook'
$old=@(Get-Process -Name CuaMux.Broker -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Id)
Record-Check 'Requesting UAC for isolated CuaMux.Broker'
$high=& $cu start -Elevated -TimeoutMs 120000
Assert-Check ($high.instance -eq $before.instance -and $high.brokerOnline -and $high.elevatedListenerReady -and
    !$high.elevatedExecutorReady -and $high.emergencyStop.source -eq 'elevated') 'Elevated listener not ready'
$child=@(Get-Process -Name CuaMux.Broker | Where-Object Id -notin $old)
Assert-Check ($child.Count -eq 1) 'No unique new Broker'
$childId=$child[0].Id
Record-Check "Handoff local -> elevated pid=$childId, no elevated worker. Requesting UAC for test termination"
$hostPath=Join-Path $PSHOME 'pwsh.exe'
$helper=Start-Process -FilePath $hostPath -Verb RunAs -WindowStyle Hidden -ArgumentList @(
    '-NoProfile','-NonInteractive','-File',('"{0}"' -f $PSCommandPath),'-TestId',$TestId,'-DisposablePid',$childId
) -PassThru
try {
    Assert-Check ($helper.WaitForExit(20000) -and $helper.ExitCode -eq 0) 'Guarded test termination failed'
} finally { $helper.Dispose() }
$limit=[datetime]::UtcNow.AddSeconds(15)
do {
    Start-Sleep -Milliseconds 300
    $after=& $cu status
    $listener=$after.emergencyStop
    $restored=!$after.brokerOnline -and !$after.brokerClosing -and !$after.elevatedListenerReady -and
        !$after.locked -and !$listener.switching -and $listener.hookReady -and $listener.source -eq 'local'
} until ($restored -or [datetime]::UtcNow -gt $limit)
Record-Check "After loss restored=$restored source=$($listener.source) fallback=$($listener.fallback) coverage=$($listener.coverage) stopped=$($after.stopped)"
Assert-Check ($restored -and $after.instance -eq $before.instance -and $listener.fallback -eq 'BROKER_EXITED' -and
    !$after.elevatedExecutorReady -and $after.auditHealthy -and !$after.stopped) 'No confirmed unexpected-exit fallback'
$node=Get-Node 'Fixture Count'
Assert-Check ($node.Snapshot -and !$fixture.HasExited) 'Standard executor unavailable'
$work=& $cu run -Queue -TtlSeconds 130 -Steps @(@{action='wait';delayMs=115000},@{action='tree'})
$ready=& $cu status
Assert-Check ($ready.active -eq 1 -and !$ready.stopped) 'No pending work'
Record-Check "READY physical Ctrl+F10 in a standard window, coverage=$($ready.emergencyStop.coverage)"
$limit=[datetime]::UtcNow.AddSeconds(95)
do {
    Start-Sleep -Milliseconds 400
    $status=& $cu status
} until (($status.stopped -and $status.stop.stopConfirmed -and !$status.active) -or [datetime]::UtcNow -ge $limit)
Assert-Check $status.stopped 'No physical stop observed'
$receipt=& $cu history -Id $work.taskId
$status=& $cu status
Record-Check "Stop origin=$($status.stop.origin) epoch=$($ready.epoch)->$($status.epoch) userResume=$($status.stop.userResume) job=$($receipt.code) submitted=$($receipt.submitted) dispatch=$($receipt.dispatch)"
Assert-Check ($status.stop.stopConfirmed -and $status.stop.origin -eq 'local' -and $status.stop.userResume -and
    $status.epoch -eq ($ready.epoch+1) -and $status.active -eq 0 -and $status.queued -eq 0 -and
    $status.execution.submitted -eq $ready.execution.submitted -and $receipt.submitted -eq 1 -and
    $receipt.code -eq 'STOPPED' -and $receipt.dispatch -eq 'notSent') 'Wrong source, duplicate stop or trailing dispatch'
try { $null=& $cu resume -Epoch $status.epoch; throw 'Physical stop resumed by client' }
catch { if ($_.Exception.Message -ne 'USER_RESUME_REQUIRED') {throw} }
Record-Check 'PASS unexpected Broker exit, local listener takeover, one physical stop and blocked client resume'
