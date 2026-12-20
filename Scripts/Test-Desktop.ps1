# Explicit live checks. Editor mode is read-only. Every input targets a fresh private fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Library,
    [ValidateSet('Editor','Controls','Pointer','Window','Foreground','Stop','StopReads','StopClicks','StopKeys','Coordinates','Boundary')][string]$Mode='Editor',
    [switch]$PassThrough,
    [int]$BoundaryPid
)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$tag=[guid]::NewGuid().ToString('N')
$test=Join-Path $root "Results/DesktopTests/$tag"
$bin=Join-Path $test 'Results/bin'
foreach ($dir in 'Scripts','Config') { [void][IO.Directory]::CreateDirectory((Join-Path $test $dir)) }
$report=Join-Path $test 'Report.txt'
function Record-Check([string]$message) { Add-Content -LiteralPath $report -Value $message; Write-Output $message }
function Assert-Check([bool]$condition,[string]$name) { if (!$condition) { throw $name } }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Cu.psm1') -Destination (Join-Path $test 'Scripts')
foreach($name in 'CuaMux.Client','CuaMux.Executor','CuaMux.ExecutorTests'){
    $sub="Results/bin/$name/release"
    $dest=Join-Path $test $sub
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.exe','.dll','.json' |
        Copy-Item -Destination $dest
}
$settings=@{desktop=@{library=$Library};idleSeconds=10}
if($Mode -eq 'StopKeys') { $settings.emergencyStop=@{enabled=$true;hotkey='Ctrl+F10';consume=!$PassThrough} }
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json))
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
$online=$false
$fixture=$null
$evidence=Join-Path $bin "CuaMux.ExecutorTests/release/$tag.json"
function Read-Counts {
    Start-Sleep -Milliseconds 240
    Get-Content -LiteralPath $evidence -Raw | ConvertFrom-Json
}
function Get-Node([string]$text){
    $tree=& $cu tree
    $nodes=@($tree.tree.nodes|Where-Object name -eq $text|Where-Object actionable -eq $true)
    if($nodes.Count -ne 1){throw "Fixture control not unique ($text) $($nodes.Count)"}
    return @{Snapshot=$tree.snapshot;Element=$nodes[0].id}
}
function Report-Step([string]$name,[scriptblock]$call) {
    try {
        $reply=& $call
        Record-Check "$name dispatch=$($reply.steps[-1].dispatch) effect=$($reply.steps[-1].effect)"
    } catch {
        Record-Check "$name rejected=$($_.Exception.Message)"
    }
}
try {
    Record-Check "Mode=$Mode Report=$report"
    $started=& $cu start
    $online=$true
    Assert-Check (!$started.simulated) 'Unexpected simulation'
    if ($Mode -eq 'Boundary') {
        Assert-Check ($BoundaryPid -gt 0 -and (Get-Process -Id $BoundaryPid).ProcessName -eq 'Code') 'Expected a specific Code process'
        $targets=@(& $cu windows -ProcessId $BoundaryPid)
        Assert-Check ($targets.Count -gt 0) 'Window not advertised by driver'
        foreach($w in $targets) {
            Assert-Check ($w.details.pid -eq $BoundaryPid) 'Mismatched target PID'
            Record-Check "pid=$BoundaryPid privilege=$($w.details.privilege)"
            Assert-Check ($w.details.privilege -in 'unknown','elevated') 'Unexpected standard target'
            try { $null=& $cu acquire $w.id -ProcessId $BoundaryPid -ProbeMode off; throw 'Unexpected acquisition' }
            catch { if($_.Exception.Message -ne 'PERMISSION_REQUIRED'){throw} }
            Record-Check 'PASS rejected before tree, screenshot or input'
        }
    } elseif ($Mode -eq 'Editor') {
        $codeIds=@(Get-Process -Name Code | Select-Object -ExpandProperty Id)
        $all=@(& $cu windows)
        $editors=@($all|Where-Object {$_.details.pid -in $codeIds})
        Record-Check "Code windows=$($editors.Count)"
        $verified=0
        foreach($editor in $editors) {
            $d=$editor.details
            Record-Check "pid=$($d.pid) privilege=$($d.privilege) state=$($d.state) dpi=$($d.dpi)"
            if($d.privilege -ne 'standard' -or $d.state -eq 'minimized'){continue}
            $session=& $cu acquire $editor.id -ProbeMode async
            try {
                $t=& $cu tree
                $found=& $cu find -Snapshot $t.snapshot -Role button
                $image=& $cu shot -MaxDimension 640
                $original=& $cu snapshot -Id $t.snapshot -Count 3
                Assert-Check ($original.total -gt 0 -and $image.base64.Length -gt 100 -and $image.frame.width -le 640) 'Editor evidence missing'
                Record-Check "probe=$($session.accessibility.state) nodes=$($t.tree.total) buttons=$($found.matches) complete=$($t.tree.complete) frame=$($image.frame.width)x$($image.frame.height) cached=$($original.total)"
                $fresh=& $cu tree
                $prior=& $cu snapshot -Id $t.snapshot -Count 1
                $change=& $cu diff -Against $t.snapshot -Id $fresh.snapshot -Count 1
                $history=@(& $cu snapshots)
                Assert-Check (!$prior.actionable -and $history.Count -eq 2 -and $change.from -eq $t.snapshot -and $fresh.snapshot -ne $t.snapshot) 'History invalidation'
                Record-Check "history=$($history.Count) oldActionable=$($prior.actionable) diff=$($change.total)"
                $verified++
            } finally { $null=& $cu release }
        }
        Assert-Check ($verified -gt 0) 'No eligible VS Code window'
    } else {
        $exe=Join-Path $bin 'CuaMux.ExecutorTests/release/CuaMux.ExecutorTests.exe'
        if($Mode -eq 'Foreground'){
            $fixture=Start-Process -FilePath $exe -ArgumentList @('--foreground',$tag) -WorkingDirectory (Split-Path $exe) -WindowStyle Normal -PassThru
        } else {
            $flag=if($Mode -eq 'StopReads'){'--large'}else{'--fixture'}
            $fixture=Start-Process -FilePath $exe -ArgumentList @($flag,$tag) -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
        }
        for($i=0;$i -lt 80 -and !(Test-Path -LiteralPath $evidence);$i++){ Start-Sleep -Milliseconds 100 }
        Assert-Check (Test-Path -LiteralPath $evidence) 'No test fixture'
        $binding=& $cu acquire "CuaMux-Check-$tag" -ProcessId $fixture.Id -ProbeMode off
        Assert-Check ($binding.details.pid -eq $fixture.Id -and $binding.details.privilege -eq 'standard') 'Wrong target'
        $start=Read-Counts
        if($Mode -eq 'StopKeys'){
            Assert-Check ($started.emergencyStop.hookReady) 'Listener not installed'
            Record-Check "FOCUS the private counter CuaMux-Check-$tag before synthetic check. Do not press keys yet"
            $limit=[Environment]::TickCount64+80000
            do {
                Start-Sleep -Milliseconds 450
                $before=& $cu status
            } until ($before.emergencyStop.foregroundPid -eq $fixture.Id -or [Environment]::TickCount64 -ge $limit)
            Assert-Check ($before.emergencyStop.foregroundPid -eq $fixture.Id) 'Skipped input without fixture focus'
            $edit=Get-Node 'Fixture Edit'
            $info=& $cu info
            Assert-Check ($info.details.pid -eq $fixture.Id -and $info.details.focused) 'Fixture not in front'
            $null=& $cu press @edit -Key f10 -Modifiers ctrl -Foreground -TimeoutMs 3000
            $c=Read-Counts
            $state=& $cu status
            Record-Check "Injected Ctrl+F10 down=$($c.hotDown) up=$($c.hotUp) ctrl=$($c.hotCtrl) stopped=$($state.stopped)"
            Assert-Check ($c.hotDown -eq 1 -and $c.hotUp -eq 1 -and $c.hotCtrl -eq 1 -and !$state.stopped) 'Synthetic chord'
            if($PassThrough){
                Record-Check 'READY for one physical Ctrl+F10 on the private counter'
                $limit=[Environment]::TickCount64+65000
                do {
                    Start-Sleep -Milliseconds 400
                    $state=& $cu status
                } until ($state.stopped -or [Environment]::TickCount64 -ge $limit)
                Start-Sleep -Milliseconds 2000
                $state=& $cu status
                $c=Read-Counts
                Record-Check "Physical pass-through total down=$($c.hotDown) up=$($c.hotUp) ctrl=$($c.hotCtrl) origin=$($state.stop.origin) epoch=$($before.epoch)->$($state.epoch)"
                Assert-Check ($state.stop.stopConfirmed -and $state.stop.capture.foregroundPid -eq $fixture.Id -and
                    $state.epoch -eq ($before.epoch+1) -and $c.hotDown -ge 2 -and $c.hotUp -eq 2 -and $c.hotCtrl -ge 2) 'Pass-through'
                Record-Check 'Completed StopKeys'
                return
            }
        }
        if($Mode -in 'StopReads','StopClicks'){
            if($Mode -eq 'StopReads'){
                $tree=& $cu tree -Depth 1 -MaxChildren 2 -TimeoutMs 20000
                Record-Check "Tree nodes=$($tree.accessibility.count)"
                $steps=@(1..24|ForEach-Object {@{action='tree'}})
            } else {
                foreach($i in 1..2){
                    $node=Get-Node 'Fixture Count'
                    $null=& $cu click @node
                }
                $node=Get-Node 'Fixture Count'
                $steps=@(@{action='click';snapshot=$node.Snapshot;element=$node.Element},@{action='wait';delayMs=5000})
            }
            $steps+=@{action='press';key='f8'}
            $null=& $cu run -Queue -Steps $steps
            $requested=[Environment]::TickCount64
            $halt=& $cu emergency
            $early=& $cu status
            Start-Sleep -Milliseconds 2000
            $c=Read-Counts
            $late=& $cu status
            Record-Check "requested=$requested fence=$($late.stop.blockedTick) ack=$($late.stop.confirmedTick) lastDispatch=$($late.execution.lastDispatchTick) lastReceipt=$($late.execution.lastReceiptTick) submitted=$($late.execution.submitted) cancelled=$($late.execution.cancelled) clicks=$($c.clicks) lastClick=$($c.lastClickTick) key=$($c.down)"
            Assert-Check ($late.stop.stopConfirmed -and !$late.active -and $late.execution.cancelled -gt 0 -and
                $early.execution.submitted -eq $late.execution.submitted -and $c.down -eq 0 -and
                $late.execution.lastDispatchTick -le $late.stop.blockedTick) 'Stop dispatch'
            if($Mode -eq 'StopClicks'){Assert-Check ($c.clicks -in 2,3) 'Unexpected click count'}
            $null=& $cu resume -Epoch $halt.epoch
        }
        if($Mode -eq 'Controls'){
            $button=Get-Node 'Fixture Count'
            Report-Step 'click' { & $cu click @button }
            $c=Read-Counts
            Record-Check "clicks=$($c.clicks)"
            Assert-Check ($c.clicks -eq 1) 'Click count'
            try { $null=& $cu click @button;throw 'Unexpected stale click' } catch { if($_.Exception.Message -ne 'STALE_REFERENCE'){throw} }
            $edit=Get-Node 'Fixture Edit'
            Report-Step 'press' { & $cu press @edit -Key f8 }
            $edit=Get-Node 'Fixture Edit'
            Report-Step 'type' { & $cu type @edit -Text MuxTest }
            $c=Read-Counts
            Record-Check "F8=$($c.down)/$($c.up) text=$($c.match)"
            Assert-Check ($c.down -eq 1 -and $c.up -eq 1 -and $c.match) 'Background keyboard'
            $edit=Get-Node 'Fixture Edit'
            Report-Step 'setValue' { & $cu setValue @edit -Text MuxValue }
            $c=Read-Counts
            Record-Check "UIA value=$($c.value) extraActivations=$($c.activations-$start.activations)"
            Assert-Check ($c.activations -eq $start.activations) 'Unexpected focus'
        }
        if($Mode -eq 'Coordinates'){
            $crop=@($($start.x+15),$($start.y+40),220,80)
            $image=& $cu shot -Region $crop -MaxDimension 110
            Assert-Check ($image.frame.width -eq 110 -and $image.frame.height -eq 40) 'Frame dimensions'
            $null=& $cu acquire $binding.target -Context another -ProbeMode off
            try {
                $sibling=& $cu shot -Context another -MaxDimension 240
                Assert-Check ($sibling.frame.id -ne $image.frame.id) 'Duplicate frame'
                try { $null=& $cu click -Context another -Frame $image.frame.id -X 48 -Y 19; throw 'Cross-session input' }
                catch { if($_.Exception.Message -ne 'STALE_FRAME'){throw} }
            } finally { $null=& $cu release -Context another }
            Report-Step 'frameClick' { & $cu click -Frame $image.frame.id -X 48 -Y 19 }
            $c=Read-Counts
            Record-Check "frame=$($image.frame.width)x$($image.frame.height) actualClicks=$($c.clicks) extraActivations=$($c.activations-$start.activations)"
            Assert-Check ($c.clicks -eq 1 -and $c.activations -eq $start.activations) 'Coordinate click failed'
            $path=Join-Path $test 'Fixture.png'
            $saved=& $cu shot -Save $path -MaxDimension 180
            Assert-Check ($saved.path -eq $path -and (Get-Item -LiteralPath $path).Length -gt 100) 'Save failed'
            $auto=& $cu shot -Save -MaxDimension 128
            Assert-Check (Test-Path -LiteralPath $auto.path -PathType Leaf) 'Default save failed'
            Record-Check 'Two scoped frames, explicit and default saves verified'
        }
        if($Mode -in 'Pointer','Stop'){
            $first=& $cu shot
            $fx=$start.x+65
            $fy=$start.y+222
            $argsForDrag=@{Frame=$first.frame.id;X=$fx;Y=$fy;ToX=$fx+310;ToY=$fy+20;DurationMs=1234}
            if($Mode -eq 'Stop'){
                $action=@{action='drag';frame=$first.frame.id;x=$fx;y=$fy;toX=$fx+310;toY=$fy+20;durationMs=2500}
                $q=& $cu run -Queue -Steps @($action,@{action='press';key='f8'})
                for($i=0;$i -lt 20;$i++){
                    $before=Read-Counts
                    if($before.press){ break }
                }
                $requested=[Environment]::TickCount64
                $halt=& $cu emergency
                $mid=Read-Counts
                Start-Sleep -Milliseconds 2800
                $end=Read-Counts
                Record-Check "pressBefore=$($before.press) releasedAtStop=$($mid.release) releasedLater=$($end.release) moves=$($end.move) key=$($end.down) duration=$($end.dragMs)"
                $late=& $cu status
                Record-Check "requested=$requested fence=$($late.stop.blockedTick) ack=$($late.stop.confirmedTick) lastDispatch=$($late.execution.lastDispatchTick) lastReceipt=$($late.execution.lastReceiptTick) press=$($end.started) release=$($end.releasedTick) unknown=$($late.execution.unknown) releaseUnconfirmed=$($late.execution.releaseUnconfirmed)"
                Assert-Check ($before.press -gt 0 -and $late.stop.stopConfirmed -and $late.execution.lastDispatchTick -le $late.stop.blockedTick) 'Missing drag evidence'
                $null=& $cu resume -Epoch $halt.epoch
                Assert-Check ($end.down -eq 0 -and $end.press -eq $end.release) 'Stop or release failure'
            } else {
                Report-Step 'drag' { & $cu drag @argsForDrag }
                $c=Read-Counts
                Record-Check "drag down=$($c.press) up=$($c.release) moves=$($c.move) duration=$($c.dragMs)"
                $f=& $cu shot
                Report-Step 'wheel' { & $cu scroll -Frame $f.frame.id -X $fx -Y $fy -Direction down -Amount 2 }
                $c=Read-Counts
                Record-Check "wheel=$($c.wheel) extraActivations=$($c.activations-$start.activations)"
                Assert-Check ($c.activations -eq $start.activations -and $c.press -eq $c.release) 'Unexpected focus or unmatched pair'
            }
        }
        if($Mode -eq 'Window'){
            $rect=$binding.details.bounds
            Report-Step 'move' { & $cu move -X ($rect.x-15) -Y ($rect.y-15) }
            Report-Step 'resize' { & $cu resize -Width ($rect.width+12) -Height ($rect.height+16) }
            foreach($action in 'minimize','restore','maximize','restore') {Report-Step $action { & $cu $action }}
        }
        if($Mode -eq 'Foreground'){
            Record-Check "Initial foreground=$($binding.details.focused)"
            Report-Step 'activate' { & $cu activate }
            if(!(& $cu info).details.focused){
                Record-Check 'Waiting up to 20 seconds for fixture focus'
                for($attempt=0;$attempt -lt 14;$attempt++) {
                    if((& $cu info).details.focused){ break }
                    Start-Sleep -Milliseconds 650
                }
            }
            if((& $cu info).details.focused){
                $edit=Get-Node 'Fixture Edit'
                Report-Step 'ctrl-f8' { & $cu press @edit -Key f8 -Modifiers ctrl -Foreground -TimeoutMs 3000 }
                $c=Read-Counts
                Record-Check "F8=$($c.down)/$($c.up) ctrl=$($c.modifier)"
                if((& $cu info).details.focused){
                    $f=& $cu shot
                    Report-Step 'foreground wheel' { & $cu scroll -Frame $f.frame.id -X ($c.x+65) -Y ($c.y+222) -Direction down -Amount 2 -Foreground -TimeoutMs 3000 }
                    $c=Read-Counts
                    Record-Check "wheel=$($c.wheel)"
                }
            } else { Record-Check 'Skipped, no foreground focus' }
        }
        Report-Step 'requestClose' { & $cu close }
        $closingAt=[Environment]::TickCount64
        $null=& $cu release
        if($Mode -eq 'StopReads'){
            # Retire the reader before waiting for the UI Automation provider to leave.
            $null=& $cu standby
        }
        Assert-Check ($fixture.WaitForExit(10000)) 'Close timed out'
        Record-Check "Fixture exited after $([Environment]::TickCount64-$closingAt) ms including cleanup"
    }
    Record-Check "Completed $Mode"
} catch {
    Record-Check "FAILED $($_.Exception.Message) at $($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    if ($online) { try { $null=& $cu stop } catch { Write-Warning $_.Exception.Message } }
    if ($fixture -and !$fixture.HasExited -and $fixture.MainModule.FileName -eq $exe) { [void]$fixture.CloseMainWindow(); [void]$fixture.WaitForExit(2000) }
    Remove-Module -ModuleInfo $module
}
