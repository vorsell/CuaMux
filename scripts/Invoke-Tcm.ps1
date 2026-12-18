#requires -Version 7.2
[CmdletBinding(PositionalBinding=$false)]
param(
    [Parameter(Position=0)][string]$Action='status',
    [Parameter(Position=1)][string]$A,[Parameter(Position=2)][string]$B,
    [Parameter(Position=3)][string]$C,[Parameter(Position=4)][string]$D,
    [string]$Page,[string]$Search,[int]$Skip,[switch]$Paged,[switch]$Full,
    [string]$Owner,[string]$Context=$env:TCM_CONTEXT,[string]$Session,[switch]$All,
    [ValidateSet('off','tray','window')][string]$Gui,[switch]$Show,[switch]$Hide,[switch]$Restart,[switch]$Exit,
    [ValidateSet('finish','afterStep','cancelPending')][string]$Policy,[switch]$Drain,[switch]$IncludeInput,
    [ValidateRange(1,2592000)][int]$AfterSeconds,[ValidateRange(1,2592000)][int]$IdleSeconds,[string]$At,[switch]$WhenNoSessions,
    [switch]$Queue,[ValidateRange(1,3600)][int]$QueueTtlSeconds,
    [switch]$Elevated,[switch]$Status,[switch]$Acquire,[switch]$Release,[switch]$Renew,[switch]$Shutdown,
    [switch]$List,[switch]$Cancel,[switch]$Deny,[switch]$Confirm,[string]$RequestId,
    [ValidateSet('Control','Elevation')][string]$Type,[string]$Reason,[string[]]$Abilities,
    [ValidateRange(1,86400)][int]$DurationSeconds,[ValidateRange(1,100000)][int]$MaxOperations,
    [string]$Target,[Alias("Pid")][int]$ProcessId,[string]$WindowId,[string]$Title,
    [string]$Space,[string]$Frame,[int[]]$Region,[string]$Format,[int]$Quality,[int]$MaxDimension,
    [ValidateRange(1,86400)][int]$LeaseSeconds,[switch]$Privilege,
    [switch]$Diagnostic,[switch]$Live,[switch]$Bounds,[ValidateSet('off','async','sync')][string]$ProbeMode,[ValidateRange(100,60000)][int]$ProbeTimeoutMs,
    [switch]$ForceProbe,[switch]$NoProbe,[string]$Snapshot,[switch]$Refresh,[string]$Node,[int]$Depth,[int]$MaxChildren,[int]$MaxNodes,
    [int]$Offset,[switch]$Raw,[string]$Id,[string]$Name,[string]$Value,[string]$Role,[string[]]$State,
    [switch]$Regex,[switch]$CaseSensitive,[string]$From,[switch]$Summary,[string]$Drop,[switch]$Clear,
    [switch]$Exact,[switch]$Interactive,[switch]$Path,[string]$Field,
    [string]$Save,[string]$Button,[int]$Count,[int]$Delay,[int]$Timeout,[int]$Duration,
    [int]$Retries,[int]$Interval,[int]$Samples,[int]$Last,[switch]$Wait,[switch]$Foreground,[switch]$ConfirmAction,
    [switch]$WaitForFocus,[switch]$WaitForPointerInside,[int]$WaitTimeout,
    [switch]$Ctrl,[switch]$Shift,[switch]$Alt,[switch]$Cursor,[switch]$Shot,[switch]$Json,
    [string]$Text,[string[]]$Keys,[string]$File,[string]$Workflow,[string]$Executable,[switch]$Base64
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$root=Split-Path $PSScriptRoot
. "$PSScriptRoot/config.ps1"
$cfg=Get-TcmConfig $root
$Action=$Action.ToLowerInvariant()
$canPage=$Action -in 'windows','history','logs','sessions','info','run','target','wait-window','wait-focus','wait-pointer-inside','status','launch','focus','move-window','resize','restore','maximize','minimize'
if($Action -ne 'result' -and (($Action -ne 'gui' -and $PSBoundParameters.ContainsKey('Page')) -or $PSBoundParameters.ContainsKey('Skip') -or $PSBoundParameters.ContainsKey('Search'))){throw 'RESULT_ACTION_REQUIRED'}
$saveRequested=$PSBoundParameters.ContainsKey('Save')
if($Action -eq 'result' -and $PSBoundParameters.ContainsKey('Page')){$PSBoundParameters['Page']=[int]$Page}
if($QueueTtlSeconds -and !$Queue){throw 'QUEUE_REQUIRED'}
if($Queue -and ($saveRequested -or $Paged -or $Action -notin 'info','shot','run','tree','find','snapshot','element','diff','wait','wait-window','wait-focus','wait-pointer-inside','wait-stable','wait-change','click','set','double','right','middle','move','scroll','drag','down','up','type','hotkey','key','hold','keydown','keyup','close','focus','move-window','resize','restore','maximize','minimize')){throw 'BAD_QUEUE_ACTION'}
if($Gui -and $Action -notin 'start','restart'){throw 'BAD_GUI_ACTION'}
if(($Show -or $Hide -or $Restart -or $Exit) -and $Action -ne 'gui'){throw 'BAD_GUI_ACTION'}
if(($Policy -or $Drain) -and $Action -ne 'pause'){throw 'BAD_PAUSE_ACTION'}
if($IncludeInput -and $Action -ne 'resume'){throw 'BAD_RESUME_ACTION'}
$timed=$AfterSeconds -or $IdleSeconds -or $PSBoundParameters.ContainsKey('At') -or $WhenNoSessions
if($timed -and $Action -ne 'stop'){throw 'BAD_STOP_SCHEDULE'}
if($Paged -and (!$canPage -or $Full -or $saveRequested -or $Base64 -or $Shot -or $Summary)){throw 'BAD_OUTPUT_MODE'}
if($Summary -and $Action -notin 'run','diff'){throw 'BAD_TREE_ACTION'}
if($Action -eq 'run' -and $Summary -and ($saveRequested -or $Base64 -or $Shot)){throw 'SUMMARY_CONFLICT'}
$outputMode=if($Paged){'paged'}elseif($canPage -and !$Full -and !$Json -and !$Summary -and !$saveRequested -and !$Base64 -and !$Shot){'auto'}
$hasProbeTimeout=$PSBoundParameters.ContainsKey('ProbeTimeoutMs')
if($ProbeMode -and ($NoProbe -or $ForceProbe)){throw 'PROBE_CONFLICT'}
if($ProbeMode -and $Action -notin 'acquire','target'){throw 'BAD_PROBE'}
if($hasProbeTimeout -and ($NoProbe -or $ProbeMode -eq 'off' -or ($Action -notin 'acquire','target' -and !($Action -eq 'info' -and $ForceProbe)))){throw 'BAD_PROBE'}
if($ForceProbe -and $NoProbe){throw 'PROBE_CONFLICT'}
if(($ForceProbe -and $Action -notin 'acquire','target','info') -or ($NoProbe -and $Action -notin 'acquire','target')){throw 'BAD_PROBE'}
if($Action -eq 'acquire' -and ($ForceProbe -or $hasProbeTimeout -or $ProbeMode -in 'async','sync') -and !($A -or $Target -or $WindowId -or $Title -or $ProcessId)){throw 'PROBE_TARGET_REQUIRED'}
if($PSBoundParameters.ContainsKey('LeaseSeconds') -and $Action -ne 'acquire'){throw 'BAD_LEASE_ACTION'}
if($Privilege -and $Action -ne 'windows'){throw 'BAD_PRIVILEGE_ACTION'}
if($Diagnostic -and $Action -ne 'info'){throw 'BAD_DIAGNOSTIC_ACTION'}
if($Live -and $Action -ne 'doctor'){throw 'LIVE_REQUIRES_DOCTOR'}
$guarded=$WaitForFocus -or $WaitForPointerInside -or $PSBoundParameters.ContainsKey('WaitTimeout')
if($guarded -and $Action -notin 'wait-window','wait-focus','wait-pointer-inside','click','set','double','right','middle','move','scroll','drag','down','up','type','hotkey','key','hold','keydown','keyup'){throw 'BAD_WAIT_ACTION'}
function Show-TcmProbeStatus($value){
    if($Json -or $Paged -or $Full -or $value -isnot [System.Collections.IDictionary]){return}
    $probe=$value['accessibility']
    $p=$value['privilege']
    if($p -is [System.Collections.IDictionary] -and $p['target']){
        $level=$p['executor']['level']
        $limited=$probe -is [System.Collections.IDictionary] -and $probe['status'] -in 'limited','access_denied','empty'
        if($p['relation'] -eq 'lower' -or $level -in 'high','system','protected' -or ($limited -and $p['relation'] -eq 'unknown')){
            Write-Information "Integrity: executor=$level target=$($p['target']['level']) relation=$($p['relation']) (cu info -Diagnostic)" -InformationAction Continue
        }
    }
    if($probe -is [System.Collections.IDictionary] -and $probe['status'] -eq 'pending'){
        Write-Information "AXTree: Probing... ($($probe['elapsedMs']) ms, check with cu info in the same context)" -InformationAction Continue
    }
}
function Result($value){
    if($Action -eq 'acquire'){Show-TcmProbeStatus $value}
    if($Json){ConvertTo-Json -InputObject $value -Depth 25 -Compress}
    else { $value }
}
if($Action -in 'help','-h','--help'){
    @'
cu doctor [-Live] | version | config | status | start | stop | restart | history [-Last N]
cu start [-Gui off|tray|window] [-Elevated] | cu restart [-Gui off|tray|window]
cu gui [-Show|-Hide|-Restart|-Exit] [-Page Sessions|Permissions|Settings] [-RequestId id]
cu pause [-Policy finish|afterStep|cancelPending] [-Drain] | cu resume [-IncludeInput] | cu emergency
cu stop [-AfterSeconds n|-IdleSeconds n [-WhenNoSessions]|-At HH:mm|-Cancel] [-Elevated]
cu manage pause|resume|renew|release -Session id
Add -Queue [-QueueTtlSeconds n] to a bound action. cu task -List | cu task -Id id [-Cancel]
cu control -Status|-Acquire|-Renew|-Release
cu request -Type Control|Elevation [-Reason text] [-Context name]
cu request -List [-All] | cu request -Status|-Confirm|-Cancel|-Deny -RequestId id
cu acquire -Elevated -Pid n | cu elevate -Context name [-Abilities read,input,window] [-DurationSeconds n] [-MaxOperations n]
cu elevate -Status | cu elevate -Release [-All] | cu elevate -Shutdown
A pending request does not grant access. Confirm only within the user's approved scope.
cu result [-Id id [-Page n] [-Offset chars] [-Count chars] [-Search term [-Regex] [-CaseSensitive] [-Skip hits]]]
cu result [-Drop id | -Clear]
Page starts at 1. Offset is zero-based within that page. Search without -Page covers all pages.
-Paged caches the result and returns only page one. -Full or -Json preserves the entire result.
cu acquire [-Target app] [-Pid n] [-Title exact] [-WindowId id] [-Context name] [-LeaseSeconds 1..86400] [-Wait] [-NoProbe | -ForceProbe | -ProbeMode off|async|sync] [-ProbeTimeoutMs n]
cu target app [-NoProbe | -ForceProbe | -ProbeMode off|async|sync] [-ProbeTimeoutMs n]
cu owner | sessions [-All] | history [-All] | heartbeat | release [-All] | windows [-Privilege] | info
Unbound acquire leaves TC asleep. Binding, windows, start and doctor -Live wake it.
heartbeat renews the acquired duration. status shows Manager and backend separately.
cu info [-Diagnostic] [-ForceProbe] [-ProbeTimeoutMs n]
Automatic probes are shared per window. Default: async. Check pending via cu info.
-ProbeTimeoutMs overrides the probe deadline, not the async return delay.
-ForceProbe reads a fresh tree and can invalidate existing control actions.
cu tree [-Node id] [-Depth n] [-MaxNodes n] [-MaxChildren n] [-Raw]
cu snapshot [-Drop snapshotId | -Clear]
cu diff [-From oldId [-Snapshot newId]] [-Summary] [-Node id] [-Bounds] [-Path] [-Count n]
Use both IDs with -Offset to continue a diff without recapturing.
cu find [-Name text] [-Value text] [-Exact | -Regex] [-CaseSensitive] [-Role role] [-State state,...] [-Node id] [-Interactive] [-Path]
cu element -Id id [-Path] [-Text [-Field name|value|description]]
AXTree: [-Snapshot id] [-Offset n] [-Count n] [-Json]. Use -Refresh for a new tree or search.
cu shot [-Region x,y,w,h] [-Format jpeg|png|webp] [-MaxDimension n] [-Quality 1..100] [-Save [path]] [-Base64]
No -Save: return image (Base64, hidden in normal display). -Json includes the image.
-Save: use screenshotDir/date. -Save dir/ or -Save file: use that destination.
Saved shots return path; add -Base64 to keep image too. Never overwrite files.
AXTree bounds: [-Bounds] [-Space screen|window|screenshot] (-Frame id for screenshot).
cu scroll-into-view -Snapshot snapshotId -Id elementId (reserved; UNSUPPORTED)
cu click -Snapshot snapshotId -Id elementId | cu set -Snapshot snapshotId -Id elementId -Value text
Use a fresh tree or find result. Do not replay an unconfirmed action.
cu click|right|middle|double x y [-Space window|screen|normalized|screenshot] [-Frame id]
cu scroll x y dy [dx] | drag x y x2 y2 [-Duration ms] | key name | hotkey Ctrl S | type 'text'
Drag duration (1..3000 ms) is a request. Actual timing depends on TC.
cu wait ms | wait-window | wait-focus | wait-pointer-inside | wait-change | wait-stable
Input: [-WaitForFocus] [-WaitForPointerInside] [-WaitTimeout seconds] [-Interval ms]
Wait conditions share one deadline. Timeout cancels the pending input, never resends.
Oversized waits are rejected before execution: WAIT_LIMIT_EXCEEDED (requestedSeconds, maxWaitSeconds).
cu workflows | run Example/check-window | run -Workflow Group/Name | run -File path.json [-Summary]
Named workflows use <project>/workflows/<group>/<name>.json and the CURRENT target.
-Context names a saved control task; use a different name per simultaneous target.
cu focus|minimize|maximize|restore|resize|move-window|move|hold -Foreground
hold and paired down/up require TC support. Check (cu status -Full).compatibility.inputPairs.
cu close -Foreground -ConfirmAction | launch path.exe -Foreground -ConfirmAction
Session commands: [-Owner id] [-Context name] [-Session expected-uuid] [-Json] [-Timeout seconds]
Owner: -Owner > TCM_OWNER > variable selected by TCM_OWNER_ENV > CODEX_THREAD_ID > process.
Use a stable, non-secret task ID. Owner and Context are case-sensitive. Context defaults to default.
release -All only releases this owner's locally held PowerShell leases, not other clients.
No automatic foreground fallback.
'@
    return
}
$workflowRoot=Join-Path $root 'workflows'
if($Action -eq 'workflows'){
    $names=@(foreach($group in Get-ChildItem -LiteralPath $workflowRoot -Directory | Sort-Object Name){
        if($group.LinkType){continue}
        foreach($entry in Get-ChildItem -LiteralPath $group.FullName -Filter '*.json' -File | Sort-Object Name){
            if(!$entry.LinkType){$group.Name+'/'+$entry.BaseName}
        }
    })
    Result $names
    return
}
if($Workflow -and $Action -ne 'run'){throw 'WORKFLOW_REQUIRES_RUN'}
if($Action -eq 'run'){
    if(@(@($File,$Workflow,$A) | Where-Object {$_}).Count -ne 1){throw 'SPECIFY_ONE_WORKFLOW_OR_FILE'}
    if($A){
        if([IO.Path]::GetExtension($A) -eq '.json'){$File=$A}
        else{$Workflow=$A}
    }
    if($Workflow){
        $parts=($Workflow -replace '\.json$','') -split '[\\/]'
        if($parts.Count -ne 2 -or @($parts | Where-Object {$_ -notmatch '^[\p{L}\p{N}_-][\p{L}\p{N}_. -]*$' -or $_ -match '[ .]$'}).Count){
            throw 'INVALID_WORKFLOW: use Group/Name'
        }
        $folder=Join-Path $workflowRoot $parts[0]
        $File=Join-Path $folder ($parts[1]+'.json')
        if(!(Test-Path -LiteralPath $File -PathType Leaf)){throw 'WORKFLOW_NOT_FOUND: use cu workflows'}
        foreach($p in $workflowRoot,$folder,$File){
            if((Get-Item -LiteralPath $p -Force).LinkType){throw 'WORKFLOW_LINK_NOT_ALLOWED'}
        }
    }
    $steps=Get-Content -LiteralPath $File -Raw | ConvertFrom-Json -AsHashtable -NoEnumerate -Depth 20
    if($steps -isnot [array] -or $steps.Count -notin 1..100){throw 'BAD_BATCH'}
}
if($Action -eq 'config'){Result $cfg;return}
if($Action -eq 'version'){Result (Get-Content "$root/package.json" -Raw | ConvertFrom-Json).version;return}
if($Action -eq 'doctor'){
    . "$PSScriptRoot/runtime.ps1"
    . "$PSScriptRoot/ipc.ps1"
    . "$PSScriptRoot/lease.ps1"
    . "$PSScriptRoot/doctor.ps1"
    $report=Get-TcmDoctor $root $cfg $Live.IsPresent
    Result $report
    if(!$report.checksPassed){throw 'CHECK_FAILED'}
    return
}
if($Action -eq 'logs'){$Action='history'}
if(!$IsWindows){throw 'WINDOWS_REQUIRED'}

. "$PSScriptRoot/runtime.ps1"
. "$PSScriptRoot/ipc.ps1"
. "$PSScriptRoot/lease.ps1"
. "$PSScriptRoot/management.ps1"
if($Elevated -and $Action -notin 'start','acquire' -and !($Action -eq 'stop' -and ($timed -or $Cancel))){throw 'BAD_ELEVATION_ACTION'}
if($Elevated -and $Action -eq 'acquire' -and !($A -or $Target -or $ProcessId -or $WindowId -or $Title)){throw 'NO_TARGET'}
if($Action -notin 'request','control','elevate'){
    if(($Status -and $Action -ne 'task') -or $Acquire -or $Release -or $Renew -or $Shutdown -or ($List -and $Action -ne 'task') -or ($Cancel -and $Action -notin 'stop','task') -or $Deny -or $Confirm -or ($RequestId -and $Action -ne 'gui') -or $Type){throw 'BAD_MANAGEMENT_ACTION'}
    if(($Reason -or $Abilities -or $DurationSeconds -or $MaxOperations) -and !($Elevated -and $Action -eq 'acquire')){throw 'BAD_MANAGEMENT_ACTION'}
}
$runtime=New-TcmRuntime $root $cfg
try{
    if($All -and $Action -notin 'sessions','history','release','request','elevate'){throw 'BAD_ALL'}
    if($All -and $Action -eq 'release' -and ($Session -or $PSBoundParameters.ContainsKey('Context'))){throw 'AMBIGUOUS_RELEASE'}
    $client=New-TcmClient $runtime $Owner $PSBoundParameters.ContainsKey('Owner') $Context $Session
    Initialize-TcmCaller $client
    $client.Starter=$Action
    if($Gui){$client.GuiMode=$Gui.ToLowerInvariant()}
    if($Action -in 'pause','resume','emergency','gui','manage','task' -or ($Action -eq 'stop' -and ($timed -or $Cancel))){
        Result (Invoke-TcmOperation $client $PSBoundParameters $Action)
        return
    }
    if($Action -in 'control','request','elevate'){
        Result (Invoke-TcmManagement $client $PSBoundParameters $Action)
        return
    }
    if($Action -eq 'owner'){
        Result ([pscustomobject]@{owner=$client.OwnerTag;source=$client.Source;context=$client.Context})
        return
    }
    . "$PSScriptRoot/results.ps1"
    if($Action -eq 'result'){
        $req=Get-TcmResultRequest $PSBoundParameters
        $reply=Invoke-TcmRequest $client $req
        Assert-TcmResponse $reply
        if($Json -or $reply.data.Contains('removed')){Result $reply.data}
        else{Show-TcmPreview $reply.data $reply.data}
        return
    }
    if($Action -eq 'history'){
        $n=if($Last){[Math]::Clamp($Last,1,500)}else{20}
        if($outputMode -or $All){
            $req=@{action='history';last=$n;all=$All.IsPresent}
            if($outputMode){$req.output=$outputMode}
            if($Session){$req.session=$Session}
            $reply=Invoke-TcmRequest $client $req
            if($reply){
                Assert-TcmResponse $reply
                Write-TcmOutput $reply $Paged.IsPresent $Json.IsPresent
                return
            }
            if($Paged){throw 'MANAGER_OFFLINE'}
        }
        $rows=@()
        if(Test-Path "$root/logs"){
            $rows=@(Get-ChildItem -LiteralPath "$root/logs" -Filter 'manager-*.jsonl' -File | Sort-Object LastWriteTimeUtc -Descending | ForEach-Object {
                $lines=@(Get-Content -LiteralPath $_.FullName)
                [array]::Reverse($lines)
                foreach($line in $lines){if($line){$line|ConvertFrom-Json}}
            } | Where-Object {
                ($All -or ($_.PSObject.Properties['owner'] -and $_.owner -ceq $client.OwnerTag)) -and
                (!$Session -or ($_.PSObject.Properties['session'] -and $_.session -eq $Session))
            } | Select-Object -First $n)
        }
        if($outputMode){Show-TcmOfflineHistory $rows $cfg.results.pageChars}
        else{Result $rows}
        return
    }

    $q=@{action=$Action}
    if($Queue){
        $q.queue=$true
        if($QueueTtlSeconds){$q.queueTtlSeconds=$QueueTtlSeconds}
    }elseif($outputMode){$q.output=$outputMode}
    foreach($p in 'Target','WindowId','Title','Space','Frame','Region','Format','Quality','MaxDimension','Button','Count','Delay','Timeout','Duration','Retries','Interval','Samples','Executable'){
        if($PSBoundParameters.ContainsKey($p)){$q[$p.Substring(0,1).ToLowerInvariant()+$p.Substring(1)]=$PSBoundParameters[$p]}
    }
    . "$PSScriptRoot/accessibility.ps1"
    Add-TreeParameters $q $PSBoundParameters
    if($PSBoundParameters.ContainsKey('ProcessId')){$q.pid=$ProcessId}
    if($PSBoundParameters.ContainsKey('LeaseSeconds')){$q.leaseSeconds=$LeaseSeconds}
    if($Privilege){$q.privilege=$true}
    if($Diagnostic){$q.diagnostic=$true}
    if($Wait){$q.wait=$true}
    if($WaitForFocus){$q.waitForFocus=$true}
    if($WaitForPointerInside){$q.waitForPointerInside=$true}
    if($PSBoundParameters.ContainsKey('WaitTimeout')){$q.waitTimeout=$WaitTimeout}
    if($ConfirmAction){$q.confirm=$true}
    if($Foreground){$q.foreground=$true}
    if($Cursor){$q.cursor=$true}
    if($Shot){$q.shot=$true}
    $q.modifiers=@(if($Ctrl){'ctrl'};if($Shift){'shift'};if($Alt){'alt'})
    function Num($n){
        if(!$n -and $n -ne '0'){throw 'MISSING_NUMBER'}
        [double]::Parse($n,[Globalization.CultureInfo]::InvariantCulture)
    }
    switch($Action){
        {$_ -in 'target','windows','acquire'} {if($A){$q.target=$A}}
        {$_ -in 'click','right','double','middle','move','drag','scroll','move-window','down','up'} {if(!$q.ContainsKey('id')){$q.x=Num $A;$q.y=Num $B}}
        'drag' {$q.x2=Num $C;$q.y2=Num $D}
        'scroll' {$q.dy=Num $C;if($D){$q.dx=Num $D}}
        'resize' {$q.width=Num $A;$q.height=Num $B}
        'wait' {$q.ms=Num $A}
        {$_ -in 'key','hold','keydown','keyup'} {$q.key=$A}
        'type' {$q.text=if($Text){$Text}else{$A}}
        'hotkey' {if($Keys){$q.keys=$Keys}else{$q.keys=@(@($A,$B,$C,$D)|Where-Object {$_})}}
        'launch' {if($A){$q.executable=$A}}
        'run' {
            $q.steps=$steps
            foreach($item in $steps){
                if($item -is [System.Collections.IDictionary] -and ($item.Contains('waitForFocus') -or $item.Contains('waitForPointerInside'))){$guarded=$true}
            }
        }
    }
    . "$PSScriptRoot/screenshots.ps1"
    $destination=$null
    if($PSBoundParameters.ContainsKey('Save')){
        $countShots=if($Action -eq 'run'){
            @($steps | Where-Object {$_ -is [System.Collections.IDictionary] -and
                ($_['action'] -eq 'shot' -or $_['shot'] -eq $true)}).Count
        }elseif($Action -eq 'shot' -or $Shot){1}else{0}
        if(!$countShots){throw 'SAVE_REQUIRES_SCREENSHOT'}
        try{
            $destination=Resolve-ScreenshotDestination $Save $cfg.screenshotDir $root $countShots
        }catch{
            $failure=Get-TcmDiskFailure $_.Exception 'destination' $null
            if($failure){throw ($failure | ConvertTo-Json -Compress)}
            throw
        }
    }

    if($guarded -or ($Action -eq 'run' -and $Summary) -or ($Paged -and $Action -notin 'windows','status','sessions')){
        $cap=Invoke-TcmRequest $client @{action='status'}
        Assert-TcmResponse $cap
        if($guarded -and (!$cap.data.Contains('inputWait') -or !$cap.data.inputWait)){throw 'MANAGER_UPDATE_REQUIRED'}
        if(($Summary -or $Paged) -and !$cap.data['resultPaging']){throw 'MANAGER_UPDATE_REQUIRED'}
    }
    if($Action -eq 'restart'){
        $prev=Invoke-TcmRequest $client @{action='stop'}
        if($prev){Assert-TcmResponse $prev;Start-Sleep -Milliseconds 850}
        $Action='start';$q.action='start';$client.Starter='start'
    }
    if($Action -in 'start','acquire','windows'){Start-TcmIfNeeded $client}
    if($Action -eq 'start' -and $Gui -and !$client['Started'] -and !$Elevated){
        $reply=Invoke-TcmRequest $client @{action='status'}
        Assert-TcmResponse $reply
        $reply.data.alreadyRunning=$true
        $reply.data.hint='cu gui -Show'
        Result $reply.data
        return
    }
    if($Action -eq 'sessions' -and $All){$q.all=$true;if($Session){$q.session=$Session}}
    if($Action -eq 'release' -and $All){Result (Release-TcmLeases $client);return}
    if($Action -eq 'start' -and $Elevated){$q.elevated=$true}
    if($Action -eq 'acquire'){
        $lease=New-TcmLease $client $q
        if($Elevated){$lease.elevation=Invoke-TcmManagement $client $PSBoundParameters 'elevate'}
        Result $lease
        return
    }

    if($Action -notin 'windows','sessions','start','stop','status'){
        $q+=Read-TcmLease $client
    }
    $r=Invoke-TcmRequest $client $q
    if(!$r -and $Action -eq 'status' -and !$Paged){Result @{running=$false;state='stopped'};return}
    Assert-TcmResponse $r
    if($Queue){Result $r.data;return}
    if($Action -eq 'release'){Remove-TcmLease $client $q.session}
    try{
        if($r.data -is [array]){
            for($i=0;$i -lt $r.data.Count;$i++){
                $r.data[$i]=Convert-ScreenshotResult $r.data[$i] $destination $Base64.IsPresent
            }
        }else{
            $r.data=Convert-ScreenshotResult $r.data $destination $Base64.IsPresent
        }
    }catch{
        if($destination){
            $failure=Get-TcmDiskFailure $_.Exception 'screenshot' $destination.path
            if($failure){throw ($failure | ConvertTo-Json -Compress)}
        }
        throw
    }
    if(!$Json -and $Action -in 'tree','find','element','snapshot','diff'){Format-TreeResult $r.data;return}
    if($Action -in 'info','target'){Show-TcmProbeStatus $r.data}
    Write-TcmOutput $r $Paged.IsPresent $Json.IsPresent
}finally{
    $runtime.Mutex.Dispose()
}
