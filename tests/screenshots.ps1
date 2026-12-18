#requires -Version 7.2
# Use an isolated runtime and a local replacement for pipe requests.
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
function Assert-Result($ok,$label){if(!$ok){throw "FAILED: $label"}}
function Assert-Rejected([scriptblock]$call,$message){
    try{& $call}catch{if($_.Exception.Message -eq $message){return};throw}
    throw "Expected $message"
}
$project=Split-Path $PSScriptRoot
$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot=Join-Path $temp ('tcm-shots-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $testRoot
Push-Location $testRoot
try{
    $null=New-Item -ItemType Directory -Path scripts,config,caller
    foreach($file in 'cu.ps1','Invoke-Tcm.ps1','management.ps1','lease.ps1','screenshots.ps1','accessibility.ps1','config.ps1','results.ps1','results.format.ps1xml'){
        Copy-Item -LiteralPath "$project/scripts/$file" -Destination scripts
    }
    # The offline fixture must not set real key ACLs or share the startup mutex.
    Copy-Item -LiteralPath "$project/scripts/runtime.ps1" -Destination scripts/runtime-impl.ps1
    $fakeRuntime=@'
. "$PSScriptRoot/runtime-impl.ps1"
function New-TcmRuntime($root,$cfg){
    return @{Root=$root;Directory=$root;Config=$cfg;Mutex=[Threading.Mutex]::new();Key=('0'*64)}
}
'@
    Set-Content -LiteralPath scripts/runtime.ps1 -Value $fakeRuntime
    Copy-Item -LiteralPath "$project/scripts/ipc.ps1" -Destination scripts/protocol.ps1
    $mock=@'
. "$PSScriptRoot/protocol.ps1"
function New-Picture($format){
    if(!$format){$format='JPEG'}
    return @{format=$format;frame=@{id='fixture'};image='VE5PRw=='}
}
function Invoke-TcmRequest($client,$request,[int]$ms=350,[long]$deadline=0){
    $data=switch($request.action){
        'status' {@{inputWait=$true;resultPaging=$true}}
        'acquire' {@{instance='test';session='test';lease='test';token='test';owner=$client.OwnerKey;context=$client.Context}}
        'release' {@{released=$request.session}}
        'shot' {New-Picture $request['format']}
        'run' {
            if($request['summary']){@{completed=$request.steps.Count;failed=0}}
            else{@((New-Picture 'PNG'),@{snapshot=(New-Picture 'WEBP')})}
        }
        default {@{result=$request;snapshot=(New-Picture 'JPEG')}}
    }
    return @{ok=$true;data=$data}
}
'@
    Set-Content -LiteralPath scripts/ipc.ps1 -Value $mock
    $fixture=Get-Content -Raw -LiteralPath "$project/config/default.json" | ConvertFrom-Json
    $fixture.screenshotDir='./pictures'
    $fixture | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath config/default.json
    Set-Content -LiteralPath batch.json -Value '[{"action":"shot"},{"action":"info","shot":true}]'
    # Use the script directly so this test never shadows an imported cu alias.
    $cli=Join-Path $testRoot 'scripts/cu.ps1'
    Set-Location caller
    . "$testRoot/scripts/runtime-impl.ps1"
    . "$testRoot/scripts/protocol.ps1"
    Assert-Rejected {Get-TcmStartupSeconds ([pscustomobject]@{startupSeconds=1.5})} 'BAD_STARTUP_SECONDS'
    Assert-Rejected {Get-TcmReadBudget 1 5} 'START_TIMEOUT'
    $budget=Get-TcmReadBudget ([DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()+3000) 5
    Assert-Result ($budget.TotalMilliseconds -le 3000 -and $budget.TotalMilliseconds -gt 0) 'pipe read shares deadline'
    $defaults=& $cli config
    Assert-Result ([IO.Path]::IsPathFullyQualified($defaults.node) -and [IO.Path]::IsPathFullyQualified($defaults.sdk)) 'auto discovery paths'
    Assert-Result ($defaults.screenshotDir -eq (Join-Path $testRoot 'pictures')) 'project relative config'
    $lease=& $cli acquire
    Assert-Result (!$lease.Contains('token') -and !$lease.Contains('lease')) 'redacted credentials'
    Assert-Rejected {& $cli acquire -NoProbe -ForceProbe} 'PROBE_CONFLICT'
    Assert-Rejected {& $cli acquire -ForceProbe} 'PROBE_TARGET_REQUIRED'
    Assert-Rejected {& $cli tree -NoProbe} 'BAD_PROBE'
    Assert-Rejected {& $cli target Example -ProbeMode sync -NoProbe} 'PROBE_CONFLICT'
    Assert-Rejected {& $cli info -ProbeTimeoutMs 1000} 'BAD_PROBE'
    Assert-Rejected {& $cli target Example -ProbeMode off -ProbeTimeoutMs 1000} 'BAD_PROBE'
    $sync=(& $cli target Example -ProbeMode Sync -ProbeTimeoutMs 2500).result
    Assert-Result ($sync.probeMode -eq 'sync' -and $sync.probeTimeoutMs -eq 2500) 'probe settings forwarded'
    Assert-Result ((& $cli info -ForceProbe -ProbeTimeoutMs 1200).result.probeTimeoutMs -eq 1200) 'manual timeout'
    Assert-Result ($defaults.accessibility.probeMode -eq 'async') 'default async'
    try {& $cli info -ProbeTree; throw 'Legacy switch accepted'}catch [System.Management.Automation.ParameterBindingException]{}
    Assert-Result ((& $cli info -ForceProbe).result.forceProbe) 'force probe'
    Assert-Result ((& $cli target Example -NoProbe).result.noProbe) 'skip probe'
    $info=& $cli info -Diagnostic
    Assert-Result ($info.result.diagnostic -eq $true) 'request window diagnostics'
    Assert-Rejected {& $cli shot -Diagnostic} 'BAD_DIAGNOSTIC_ACTION'
    Assert-Rejected {& $cli info -Live} 'LIVE_REQUIRES_DOCTOR'
    $search=& $cli find -Regex -Name '^test' -CaseSensitive -Json | ConvertFrom-Json
    Assert-Result ($search.result.regex -and $search.result.caseSensitive) 'regex switches'
    $comparison=& $cli diff -From old -Snapshot fresh -Summary -Json | ConvertFrom-Json
    Assert-Result ($comparison.result.from -eq 'old' -and $comparison.result.snapshotId -eq 'fresh' -and $comparison.result.summary) 'comparison flags'
    Assert-Result ((& $cli snapshot -Drop old -Json | ConvertFrom-Json).result.drop -eq 'old') 'snapshot flags'
    Assert-Rejected {& $cli shot -Regex} 'BAD_TREE_ACTION'
    $pic=& $cli shot
    $also=& $cli shot -Base64
    Assert-Result ($pic.image -eq 'VE5PRw==' -and $also.image -eq $pic.image -and $pic.bytes -eq 4) 'default and explicit Base64'
    Assert-Result (!(Test-Path ../pictures) -and !($pic | Out-String).Contains($pic.image)) 'no file or console payload'
    Assert-Result ((& $cli shot -Json | ConvertFrom-Json).image -eq $pic.image) 'JSON retains image'
    $saved=& $cli shot -Save
    Assert-Result ($saved.path.StartsWith("$testRoot\pictures\") -and $saved.path -match '\\\d{4}-\d\d-\d\d\\\d\d-\d\d-\d\d-\d{3}\.jpg$') 'default directory and name'
    Assert-Result (!$saved.Contains('image') -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($saved.path)) -eq $pic.image) 'saved bytes and fields'
    $dir=Join-Path $testRoot 'custom root'
    @{screenshotDir=$dir;results=@{cacheSeconds=91}}|ConvertTo-Json|Set-Content -LiteralPath ../config/user.local.json
    $merged=& $cli config
    Assert-Result ($merged.results.cacheSeconds -eq 91 -and $merged.results.maxResults -eq $defaults.results.maxResults) 'nested config merge'
    $previous=$env:TCM_SCREENSHOT_DIR
    try{
        $env:TCM_SCREENSHOT_DIR='./override'
        Assert-Result ((& $cli config).screenshotDir -eq (Join-Path $testRoot 'override')) 'environment overrides local'
    }finally{[Environment]::SetEnvironmentVariable('TCM_SCREENSHOT_DIR',($previous ?? [NullString]::Value))}
    $both=& $cli shot -Save -Format png -Base64 -Region 0,0,1,1 -ErrorAction Stop
    Assert-Result ($both.path.StartsWith("$dir\") -and $both.path.EndsWith('.png') -and $both.image -eq $pic.image) 'absolute config and combined flags'
    $file=& $cli shot -Save './my picture.jpg'
    Assert-Result ($file.path -eq (Join-Path $PWD 'my picture.jpg')) 'relative filename'
    Assert-Rejected {& $cli shot -Save $file.path} 'BAD_SAVE_DESTINATION'
    Assert-Rejected {& $cli shot -Save './missing/name.jpg'} 'BAD_SAVE_DESTINATION'
    Assert-Rejected {& $cli info -Save} 'SAVE_REQUIRES_SCREENSHOT'
    $click=& $cli click 12 34 -Shot -Save './new dir/'
    Assert-Result ($click.result.x -eq 12 -and $click.result.y -eq 34 -and (Test-Path -LiteralPath $click.snapshot.path)) 'nested shot and argument order'
    $tree=& $cli tree -Bounds -Space screenshot -Frame fixture -Shot
    Assert-Result ($tree.result.bounds -and $tree.result.space -eq 'screenshot' -and $tree.result.frame -eq 'fixture') 'bounds and frame binding'
    $scroll=& $cli scroll-into-view -Snapshot 's' -Id 0
    Assert-Result ($scroll.result.action -eq 'scroll-into-view' -and $scroll.result.id -eq '0') 'reserved action mapping'
    Assert-Rejected {& $cli click 1 2 -Bounds} 'BAD_TREE_ACTION'
    $button=& $cli click -Snapshot 's' -Id 0 -Shot
    Assert-Result ($button.result.id -eq '0' -and !$button.result.ContainsKey('x') -and $button.result.snapshotId -eq 's') 'element click without coordinates'
    $empty=& $cli set -Snapshot 's2' -Id 1 -Value '' -Shot
    Assert-Result ($empty.result.ContainsKey('value') -and $empty.result.value -ceq '') 'explicit empty value'
    Assert-Rejected {& $cli click 12 34 -Id 0 -Snapshot 's'} 'BAD_ELEMENT_ACTION'
    Assert-Rejected {& $cli click -Id 0} 'SNAPSHOT_REQUIRED'
    Assert-Rejected {& $cli set -Snapshot 's' -Id 1} 'VALUE_REQUIRED'
    $literal=& $cli type '-Save' -Shot -Save -Base64
    Assert-Result ($literal.result.text -eq '-Save' -and $literal.snapshot.image -eq $pic.image -and !($literal|Out-String).Contains($pic.image)) 'literal switch and hidden nested data'
    $summary=& $cli run -File ../batch.json -Summary -Json | ConvertFrom-Json
    Assert-Result ($summary.completed -eq 2 -and !$summary.failed) 'workflow summary'
    Assert-Rejected {& $cli run -File ../batch.json -Summary -Save} 'SUMMARY_CONFLICT'
    Assert-Rejected {& $cli run -File ../batch.json -Paged -Base64} 'BAD_OUTPUT_MODE'
    Assert-Rejected {& $cli click 1 2 -Search 'x'} 'RESULT_ACTION_REQUIRED'
    $rows=& $cli run -File ../batch.json -Save './new dir'
    Assert-Result ($rows.Count -eq 2 -and $rows[0].path.EndsWith('.png') -and $rows[1].snapshot.path.EndsWith('.webp')) 'batch'
    Assert-Rejected {& $cli run -File ../batch.json -Save './single.png'} 'MULTIPLE_SCREENSHOTS_REQUIRE_DIRECTORY'
    $null=& $cli release -Session $lease.session
    Assert-Rejected {& $cli shot} 'NO_CONTEXT: check cu owner or acquire first'
    . "$testRoot/scripts/screenshots.ps1"
    function Get-Date { '01-02-03-004' }
    $dest=@{path=$dir;directory=$true}
    $first=Write-ScreenshotFile $dest JPEG ([byte[]]@(1))
    $second=Write-ScreenshotFile $dest JPEG ([byte[]]@(2))
    Assert-Result ($second.EndsWith('-1.jpg') -and [IO.File]::ReadAllBytes($first)[0] -eq 1) 'collision'
    'Screenshot CLI offline checks passed'
}finally{
    Pop-Location
    $item=Get-Item -LiteralPath $testRoot -Force
    if($item.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator($temp) -or
       $item.Name -notmatch '^tcm-shots-[0-9a-f]{32}$' -or $item.LinkType -or
       (Get-ChildItem -LiteralPath $item.FullName -Force -Recurse | Where-Object LinkType)){throw 'Unsafe test directory'}
    [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($item.FullName,'OnlyErrorDialogs','SendToRecycleBin')
    if(Test-Path -LiteralPath $testRoot){throw 'Test fixture cleanup failed'}
}
