#requires -Version 7.2
# Explicit live test: requires an offline manager and an already running application.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Target)
$ErrorActionPreference='Stop'
Import-Module (Join-Path $PSScriptRoot '../scripts/cu.psm1') -Force
$ctx='smoke-'+[guid]::NewGuid().ToString('N')
$state=cu status -Json | ConvertFrom-Json
if(!$state.PSObject.Properties['running'] -or $state.running -ne $false){throw 'MANAGER_ALREADY_RUNNING'}
$created=cu acquire -Target $Target -Owner $ctx -Context $ctx -Json | ConvertFrom-Json
try {
    $status=cu status -Json | ConvertFrom-Json
    if($status.instance -ne $created.instance){throw 'INSTANCE_MISMATCH'}
    $first=cu info -Owner $ctx -Context $ctx -Json | ConvertFrom-Json
    $rows=cu run -File "$PSScriptRoot/read-only.json" -Owner $ctx -Context $ctx -Json | ConvertFrom-Json
    if($rows.Count -ne 3 -or $rows[0].id -ne $first.id -or $rows[1].waited -ne 30){throw 'UNEXPECTED_BATCH'}
    $exe=(Get-Process -Id $PID).Path
    $renew=& $exe -NoProfile -File "$PSScriptRoot/../scripts/cu.ps1" heartbeat -Session $created.session -Owner $ctx -Context $ctx -Json | ConvertFrom-Json
    if($LASTEXITCODE -or $renew.session -ne $created.session){throw 'RENEW_FAILED'}
    try {cu stop -Owner $ctx;throw 'STOP_ALLOWED'} catch {if($_ -notmatch 'SERVICE_BUSY'){throw}}
    [pscustomobject]@{Reconnected=$true;BatchCount=$rows.Count;Instance=$status.instance;WindowState=$first.state}
} finally {
    $null=cu release -Owner $ctx -Context $ctx -Session $created.session
    $after=cu status -Json | ConvertFrom-Json
    if($after.instance -eq $created.instance -and !$after.pinned -and !$after.leases){cu stop -Owner $ctx -Json}
}
