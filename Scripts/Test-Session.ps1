# Called only by Test-Client.ps1 against its own simulated background.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Root,
    [Parameter(Mandatory)][ValidateSet('Acquire','Continue','Release','LiveRead')][string]$Phase)
$ErrorActionPreference='Stop'
$module=Import-Module (Join-Path $Root 'Scripts/Cu.psm1') -PassThru
$entry=$module.ExportedFunctions['Invoke-CuaMux']
$file=Join-Path $Root 'Resume.dpapi'
if ($Phase -eq 'LiveRead') {
    if ((& $entry status).simulated) {throw 'Missing real driver'}
    $binding=& $entry info -IdentityFile $file
    $pic=& $entry shot -MaxDimension 640 -IdentityFile $file
    $renew=& $entry heartbeat -IdentityFile $file -LeaseSeconds 120
    if (!$pic.frame -or $pic.base64.Length -lt 100 -or $renew.session -ne $binding.session) { throw 'Resume failed' }
    $null=& $entry release -IdentityFile $file
    Write-Output "$($renew.session) $($pic.frame.width)x$($pic.frame.height)"
    return
}
if (!(& $entry status).simulated) { throw 'Expected a simulated instance' }
function Assert-ResumeDenied([scriptblock]$Call,[string]$Reason) {
    try { $null=& $Call; throw 'Unexpected access' }
    catch { if ($_.Exception.Message -ne $Reason) {throw} }
}
if ($Phase -eq 'Acquire') {
    $binding=& $entry acquire -Owner demo -Context handoff -WindowId 'window' -ProbeMode off
    $key=& $entry identity -Owner demo
    $rejoined=& $entry info -Owner demo -Context handoff -Identity $key
    if (!$key -or $rejoined.session -ne $binding.session) {throw 'Explicit resume failed'}
    $null=& $entry identity -Owner demo -Context handoff -ExportTo $file
    if ([IO.File]::ReadAllText($file) -notmatch '^[a-fA-F0-9]+$') {throw 'Unexpected export format'}
} elseif ($Phase -eq 'Continue') {
    Assert-ResumeDenied {& $entry info -Owner demo -Context handoff -NoResume} 'SESSION_EXPIRED'
    Assert-ResumeDenied {& $entry info -IdentityFile $file -Context other} 'IDENTITY_SCOPE_MISMATCH'
    Assert-ResumeDenied {& $entry release -IdentityFile $file -All} 'IDENTITY_SCOPE_MISMATCH'
    $binding=& $entry info -IdentityFile $file
    $pic=& $entry shot -IdentityFile $file
    $renew=& $entry heartbeat -IdentityFile $file -LeaseSeconds 120
    if ($binding.target -ne 'window' -or !$pic.base64 -or $renew.session -ne $binding.session) {throw 'Wrong binding'}
} else {
    Assert-ResumeDenied {& $entry info -IdentityFile $file} 'STALE_CREDENTIAL'
    $resumed=& $entry info -Owner demo -Context handoff
    if ($resumed.target -ne 'window') {throw 'Automatic resume failed'}
    $null=& $entry acquire Editor -Owner demo -Context other
    $null=& $entry release -Owner demo -Context handoff -All
    $cache=& $module {Get-CuaMuxCachePath 'demo'}
    if (Test-Path -LiteralPath $cache) {throw 'Release left an automatic continuation file'}
    Assert-ResumeDenied {& $entry info -Owner demo -Context handoff} 'SESSION_EXPIRED'
}
