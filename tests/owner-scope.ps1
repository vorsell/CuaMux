#requires -Version 7.2
# No window target or desktop input; starts a private test run on an idle installation.
$ErrorActionPreference='Stop'
$entry=Join-Path $PSScriptRoot '../scripts/cu.ps1'
Import-Module (Join-Path $PSScriptRoot '../scripts/cu.psm1') -Force
$state=cu status -Json | ConvertFrom-Json
if(!$state.PSObject.Properties['running'] -or $state.running -ne $false){throw 'MANAGER_ALREADY_RUNNING'}
$owner='example/agent:'+[guid]::NewGuid().ToString('N')
$names='TCM_OWNER','TCM_OWNER_ENV','TCM_CONTEXT','TCM_TEST_AI_ID','TCM_PAGE_CHARS'
$old=@{}
foreach($n in $names){$old[$n]=[Environment]::GetEnvironmentVariable($n)}
$first=$null
$owned=@()
try {
    foreach($n in $names){[Environment]::SetEnvironmentVariable($n,[NullString]::Value)}
    $env:TCM_PAGE_CHARS='256'
    $default=cu owner -Json | ConvertFrom-Json
    if($env:CODEX_THREAD_ID -and $default.source -ne 'CODEX_THREAD_ID'){throw 'BAD_CODEX_DEFAULT'}
    $first=cu acquire -Json | ConvertFrom-Json
    $owned+=$first
    if($first.context -ne 'default' -or $first.owner -ne $default.owner){throw 'BAD_DEFAULT'}
    $more=cu acquire -Context editor -Json | ConvertFrom-Json
    $owned+=$more
    $cold=cu status -Json | ConvertFrom-Json
    if($cold.state -ne 'standby' -or $cold.spacesdPid -or $cold.privilege.executor){throw 'UNBOUND_ACQUIRE_STARTED_BACKEND'}
    $other=cu acquire -Owner $owner -LeaseSeconds 3600 -Json | ConvertFrom-Json
    if($first.owner -eq $other.owner -or $other.context -ne 'default'){throw 'NAMESPACE_COLLISION'}
    if(@(cu sessions).Count -ne 2 -or @(cu sessions -Owner $owner).Count -ne 1 -or @(cu sessions -All).Count -ne 3){throw 'BAD_LIST'}
    try{cu acquire -Owner $owner;throw 'DUPLICATE_ALLOWED'}catch{if($_ -notmatch 'CONTEXT_IN_USE'){throw}}
    try{cu heartbeat -Owner $owner -Session $first.session;throw 'WRONG_SESSION_ALLOWED'}catch{if($_ -notmatch 'SESSION_MISMATCH'){throw}}
    $env:TCM_OWNER_ENV='TCM_TEST_AI_ID'
    try{cu owner;throw 'MISSING_ID_FALLBACK'}catch{if($_ -notmatch 'MISSING_OWNER_ENV'){throw}}
    $env:TCM_TEST_AI_ID=$owner
    $exe=(Get-Process -Id $PID).Path
    $proof=& $exe -NoProfile -File $entry heartbeat -Session $other.session -Json | ConvertFrom-Json
    if($LASTEXITCODE -or $proof.session -ne $other.session){throw 'RECONNECT_FAILED'}
    if($proof.leaseSeconds -ne 3600 -or $proof.expires -lt $other.expires -or (cu status).backend.state -ne 'stopped'){throw 'BAD_LEASE_RENEWAL'}
    [Environment]::SetEnvironmentVariable('TCM_OWNER_ENV',[NullString]::Value)
    try{cu sessions -Owner $owner -All;throw 'UNAUTHORIZED_LIST'}catch{if($_ -notmatch 'CONTROL_REQUIRED'){throw}}
    $null=cu control -Release
    $grant=cu control -Acquire -Owner $owner
    $null=cu request -Confirm -RequestId $grant.requestId -Owner $owner
    $sessions=@(cu sessions -Owner $owner -All)
    if($sessions.Count -ne 3 -or !$sessions[0].TcmPreview.ResultId -or ($sessions | Out-String) -notmatch 'Next: cu result'){throw 'PREVIEW_FAILED'}
    $all=cu sessions -Owner $owner -All -Paged -Json | ConvertFrom-Json
    if($all.page -ne 1 -or $all.totalPages -lt 2 -or $all.pageChars -ne 256){throw 'PAGE_CONFIG_FAILED'}
    $second=cu result -Owner $owner -Id $all.resultId -Page 2
    if($second.page -ne 2 -or ($second | Out-String) -notmatch 'Page 2'){throw 'SECOND_PAGE_FAILED'}
    if($env:CODEX_THREAD_ID){
        $part=& $exe -NoProfile -File $entry result -Owner $owner -Id $all.resultId -Page 2 -Offset 2 -Count 6 -Json | ConvertFrom-Json
        if($LASTEXITCODE){throw 'PAGE_RECONNECT_FAILED'}
    }else{
        $part=cu result -Owner $owner -Id $all.resultId -Page 2 -Offset 2 -Count 6 -Json | ConvertFrom-Json
    }
    if($part.page -ne 2 -or $part.text -cne $second.text.Substring(2,6)){throw 'PAGE_SLICE_FAILED'}
    $hits=cu result -Owner $owner -Id $all.resultId -Page 2 -Search $part.text -Json | ConvertFrom-Json
    if(!$hits.hits.Count -or $hits.hits[0].page -ne 2){throw 'PAGE_SEARCH_FAILED'}
    $hits=cu result -Owner $owner -Id $all.resultId -Search '"session"' -Regex -CaseSensitive
    if(!$hits.hits.Count -or ($hits | Out-String) -notmatch 'Matches'){throw 'RESULT_SEARCH_FAILED'}
    foreach($scope in @(@{Owner=$owner;Context='other'},@{Owner='other'})){
        try{cu result -Id $all.resultId @scope;throw 'CROSS_SCOPE_READ'}catch{if($_ -notmatch 'RESULT_NOT_FOUND'){throw}}
    }
    if(!(cu result -Owner $owner).results.Count){throw 'RESULT_LIST_FAILED'}
    if((cu result -Owner $owner -Drop $all.resultId).removed -ne 1){throw 'RESULT_DROP_FAILED'}
    if(!(cu result -Owner $owner -Clear).removed){throw 'RESULT_CLEAR_FAILED'}
    $null=cu control -Release -Owner $owner
    $env:TCM_OWNER=$owner+'-override'
    if((cu owner).source -ne 'TCM_OWNER' -or (cu owner -Owner $owner).owner -ne $other.owner){throw 'BAD_PRECEDENCE'}
    [Environment]::SetEnvironmentVariable('TCM_OWNER',[NullString]::Value)
    [Environment]::SetEnvironmentVariable('TCM_OWNER_ENV',[NullString]::Value)
    $grant=cu control -Acquire
    $null=cu request -Confirm -RequestId $grant.requestId
    $released=cu release -All
    if($released.released.Count -ne 2 -or @(cu sessions).Count -ne 0){throw 'BAD_RELEASE'}
    $null=cu heartbeat -Owner $owner -Session $other.session
    $rows=@(cu history -Owner $owner)
    if(!$rows.Count -or @($rows|Where-Object {$_.owner -ne $other.owner}).Count){throw 'BAD_HISTORY'}
    if(!@(cu history -All -Last 100|Where-Object {$_.session -eq $first.session}).Count){throw 'MISSING_GLOBAL_HISTORY'}
    [pscustomobject]@{DefaultSource=$default.source;Reconnected=$true;Total=3;Released=$released.released.Count;OtherStillLive=$true;HistoryFiltered=$true;Paging=$true}
} finally {
    foreach($n in $names){[Environment]::SetEnvironmentVariable($n,[NullString]::Value)}
    try{
        if($first){
            if((cu control -Status -Owner $owner).mine){$null=cu control -Release -Owner $owner}
            $live=@(cu sessions)
            foreach($test in $owned){
                if($test.session -in $live.session){$null=cu release -Session $test.session -Context $test.context}
            }
            $null=cu release -Owner $owner -All
            $after=cu status -Json | ConvertFrom-Json
            if($after.instance -eq $first.instance -and !$after.pinned -and !$after.leases){$null=cu stop}
        }
    }finally{foreach($n in $names){[Environment]::SetEnvironmentVariable($n,($old[$n] ?? [NullString]::Value))}}
}
