#requires -Version 7.2
# Live backend, no desktop input. The short timeout is passed only to this Manager.
$ErrorActionPreference='Stop'
$root=(Get-Item -LiteralPath "$PSScriptRoot/..").FullName
Import-Module "$root/scripts/cu.psm1" -Force
foreach($name in 'config','runtime','ipc','lease'){. "$root/scripts/$name.ps1"}
$cfg=Get-TcmConfig $root
$cfg.idleSeconds=2
$cfg.idleAction='standby'
$label='idle-'+[guid]::NewGuid().ToString('N')
$runtime=New-TcmRuntime $root $cfg
$instance=$null
$lease=$null
try {
    $client=New-TcmClient $runtime $label $true $label ''
    if(Invoke-TcmRequest $client @{action='status'}){throw 'MANAGER_ALREADY_RUNNING'}
    Start-TcmIfNeeded $client
    $cold=cu status -Json | ConvertFrom-Json
    if($cold.idleSeconds -ne 2 -or $cold.idleAction -ne 'standby'){throw 'DIFFERENT_MANAGER'}
    $instance=$cold.instance
    if($cold.state -ne 'standby' -or $cold.spacesdPid){throw 'COLD_START_NOT_LAZY'}
    $lease=cu acquire -Owner $label -Context $label -LeaseSeconds 120 -Json | ConvertFrom-Json
    $one=cu doctor -Live -Json | ConvertFrom-Json
    if($one.manager -ne 'running' -or !$one.portBusy -or !$one.backend.instance){throw 'BACKEND_NOT_RUNNING'}
    $until=[DateTime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 300
        $state=cu status -Json | ConvertFrom-Json
        if($state.instance -ne $instance){throw 'INSTANCE_CHANGED'}
    }while($state.backend.state -ne 'stopped' -and [DateTime]::UtcNow -lt $until)
    $idle=cu doctor -Json | ConvertFrom-Json
    if($idle.portBusy -or $idle.manager -ne 'standby' -or $idle.backend.lastError){throw 'IDLE_NOT_CONFIRMED'}
    $proof=cu heartbeat -Owner $label -Context $label -Session $lease.session
    if($proof.leaseSeconds -ne 120 -or (cu status).state -ne 'standby'){throw 'LEASE_LOST_OR_WAKE'}
    $two=cu doctor -Live -Json | ConvertFrom-Json
    if($two.manager -ne 'running' -or $two.backend.instance -eq $one.backend.instance -or !$two.portBusy){throw 'RESTART_NOT_CONFIRMED'}
    [pscustomobject]@{ManagerPid=$cold.managerPid;Port=$cfg.port;IdlePortReleased=$true;LeaseRetained=$true;FirstPid=$one.privilege.executor.pid;SecondPid=$two.privilege.executor.pid;Level=$two.privilege.executor.level}
}finally{
    try {
        if($lease){$null=cu release -Owner $label -Context $label -Session $lease.session}
        if($instance){
            $after=cu status -Json | ConvertFrom-Json
            if($after.instance -eq $instance -and !$after.pinned -and !$after.leases){$null=cu stop -Owner $label}
        }
    }finally{$runtime.Mutex.Dispose()}
}
