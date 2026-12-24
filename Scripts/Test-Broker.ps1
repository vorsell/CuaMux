# Explicit interactive Windows acceptance. No key injection, mouse actions, edits or stored window content.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Library,
    [Parameter(Mandatory)][int]$AdminPid,
    [Parameter(Mandatory)][int]$StandardPid,
    [switch]$Activate
)
$ErrorActionPreference='Stop'
if ($AdminPid -eq $StandardPid) {throw 'Need different Code processes'}
if (!(Test-Path -LiteralPath $Library -PathType Leaf) -or
    (Get-FileHash -LiteralPath $Library -Algorithm SHA256).Hash -ne '8B00D7E43D37886DBA165BE7B16AC3D6038F3E7E3B29020340C61372D0C83AF7') { throw 'Unexpected driver' }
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
    elevation=@{notification='always'}}
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 6))
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
$online=$false
try {
    Record-Check "Report=$report"
    $start=& $cu start
    $online=$true
    Assert-Check (!$start.simulated -and !$start.brokerOnline) 'Expected live ordinary Manager'
    $a=Find-CodeTarget $AdminPid
    $b=Find-CodeTarget $StandardPid
    Record-Check "ordinaryPid=$StandardPid level=$($b.details.privilege) adminPid=$AdminPid ordinaryView=$($a.details.privilege)"
    Assert-Check ($a.details.privilege -in 'elevated','unknown' -and $b.details.privilege -eq 'standard') 'Unexpected levels'
    $null=& $cu acquire $b.id -ProcessId $StandardPid -Context normal -ProbeMode off
    Assert-Denied { & $cu acquire $a.id -ProcessId $AdminPid -Context high -ProbeMode off }
    $null=& $cu acquire $a.id -ProcessId $AdminPid -Context high -Elevated -ProbeMode off
    Assert-Denied { & $cu tree -Context high }
    Record-Check 'PASS pending binding cannot read before approval. Starting Broker through UAC'
    $ready=& $cu start -Elevated -TimeoutMs 110000
    Assert-Check ($ready.instance -eq $start.instance -and $ready.brokerOnline -and
        !$ready.elevatedExecutorReady -and !$ready.elevatedListenerReady) 'Incorrect prestart state'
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
    $null=& $cu brokerStop
    $final=& $cu status
    $null=& $cu info -Context normal
    Assert-Check (!$final.brokerOnline -and $final.executorReady -and $final.instance -eq $start.instance) 'Ordinary Manager affected'
    Record-Check 'PASS revocation, Broker shutdown and ordinary session continuity'
} catch {
    Record-Check "FAILED $($_.Exception.Message) line=$($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    if($online) {try{$null=& $cu stop}catch{Write-Warning $_.Exception.Message}}
    Remove-Module -ModuleInfo $module
}
