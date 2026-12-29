# Explicit live checks. Editor mode is read-only. Every input targets a fresh private fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Library,
    [ValidateSet('Editor','Launch','Controls','ScrollControl','Overlay','OverlayDirect','CoordinateContext','CoordinateRefusal','Pointer','Mouse','MouseFront','Window','Foreground','Stop','StopReads','StopClicks','StopKeys','Coordinates','Thumbnails','InterruptionCheck','Lock','Sleep','ExecutorLoss','BrokerLoss','Boundary','Migration')][string]$Mode='Editor',
    [switch]$PassThrough,
    [string]$CodePath,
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
Copy-Item -LiteralPath @((Join-Path $PSScriptRoot 'Cu.psm1'),(Join-Path $PSScriptRoot 'Cu.Output.ps1'),(Join-Path $PSScriptRoot 'Cu.Windows.ps1')) -Destination (Join-Path $test 'Scripts')
$components='CuaMux.Client','CuaMux.Executor','CuaMux.ExecutorTests'
if($Mode -eq 'BrokerLoss'){ $components+='CuaMux.Broker' }
foreach($name in $components){
    $sub="Results/bin/$name/release"
    $dest=Join-Path $test $sub
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.exe','.dll','.json' |
        Copy-Item -Destination $dest
}
$settings=@{desktop=@{library=$Library};idleSeconds=10}
$interruptTest=$Mode -in 'InterruptionCheck','Lock','Sleep','ExecutorLoss','BrokerLoss'
if($interruptTest -or $Mode -in 'Migration','Thumbnails','ScrollControl','Overlay','OverlayDirect','CoordinateContext','CoordinateRefusal') {
    $settings.sounds=@{enabled=$false}
    $settings.idleSeconds=120
    $settings.gui=@{startup='off'}
}
if($interruptTest){
    $settings.idleSeconds=300
    $settings.executorIdleSeconds=300
    $settings.emergencyStop=@{enabled=$true;hotkey='Ctrl+F10';consume=$true;followElevation=$true}
}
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
    if ($Mode -in 'Overlay','OverlayDirect') {
        . (Join-Path $PSScriptRoot 'Test-Overlay.ps1')
    } elseif ($Mode -in 'CoordinateContext','CoordinateRefusal') {
        . (Join-Path $PSScriptRoot 'Test-CoordinateContext.ps1')
    } elseif ($Mode -eq 'Migration') {
        & (Join-Path $PSScriptRoot 'Test-EditorMigration.ps1') -Root $test -CodePath $CodePath -Entry $cu
    } elseif ($Mode -eq 'Boundary') {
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
        if($Mode -eq 'Launch'){
            # Fixed aliases in the disposable copy. Never launch a caller-supplied command line.
            $map=@{fixture=@{file=$exe;arguments=@('--fixture',$tag)}
                   invalid=@{file=(Join-Path $test 'Config/Manager.local.json')}}
            [IO.File]::WriteAllText((Join-Path $test 'Config/Applications.local.json'),($map|ConvertTo-Json -Depth 4))
            $null=& $cu wake
            foreach($case in @(@('missing','APPLICATION_NOT_CONFIGURED'),@('invalid','INVALID_APPLICATION'))){
                try { $null=& $cu launch $case[0] -ConfirmAction; throw 'Unexpected launch' }
                catch { if($_.Exception.Message -ne $case[1]){throw} }
            }
            Record-Check 'PASS unknown alias and non-executable rejected'
            try {
                $launched=& $cu launch fixture -ConfirmAction -Title "CuaMux-Check-$tag" -TimeoutMs 15000
                $fixture=Get-Process -Id $launched.details.pid -ErrorAction Stop
            } catch {
                if($_.Exception.Data['detail'].started){
                    $fixture=Get-Process -Id $_.Exception.Data['detail'].pid -ErrorAction SilentlyContinue
                }
                throw
            }
            Assert-Check ($fixture.MainModule.FileName -eq $exe -and !$fixture.HasExited) 'Unexpected launch path'
        } elseif($Mode -in 'Foreground','MouseFront'){
            $fixture=Start-Process -FilePath $exe -ArgumentList @('--foreground',$tag) -WorkingDirectory (Split-Path $exe) -WindowStyle Normal -PassThru
        } else {
            $flag=switch($Mode) {
                'StopReads' {'--large'}
                'ScrollControl' {'--list'}
                {$_ -in 'Lock','Sleep'} {'--interruption'}
                'Thumbnails' {'--thumbnails'}
                default {'--fixture'}
            }
            $fixture=Start-Process -FilePath $exe -ArgumentList @($flag,$tag) -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
        }
        for($i=0;$i -lt 80 -and !(Test-Path -LiteralPath $evidence);$i++){ Start-Sleep -Milliseconds 100 }
        Assert-Check (Test-Path -LiteralPath $evidence) 'No test fixture'
        $binding=& $cu acquire "CuaMux-Check-$tag" -ProcessId $fixture.Id -ProbeMode off
        Assert-Check ($binding.details.pid -eq $fixture.Id -and $binding.details.privilege -eq 'standard') 'Wrong target'
        $start=Read-Counts
        if($Mode -eq 'Launch'){
            Assert-Check ($binding.target -eq $launched.id -and $start.clicks -eq 0) 'Launched window identity changed'
            Record-Check 'PASS launch alias, standard privilege, process path, PID, title and stable binding'
        }
        if($Mode -eq 'BrokerLoss'){
            & (Join-Path $PSScriptRoot 'Test-BrokerLoss.ps1') -TestId $tag
            $null=& $cu release
            Record-Check 'Completed BrokerLoss'
            return
        }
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
        if($Mode -eq 'ScrollControl'){
            $list=Get-Node 'Fixture List'
            $reply=& $cu scrollControl @list -Direction down -Amount 3
            $after=Read-Counts
            Assert-Check ($after.firstRow -gt $start.firstRow -and $after.otherRow -eq $start.otherRow -and $after.activations -eq $start.activations) 'No scroll or unexpected focus change'
            Assert-Check ($reply.steps[0].dispatch -eq 'sent' -and $reply.steps[0].effect -eq 'unverified') 'Unexpected delivery report'
            try { $null=& $cu scrollControl @list -Direction up; throw 'Reused old token' }
            catch { if($_.Exception.Message -ne 'STALE_REFERENCE'){throw} }
            $fresh=Get-Node 'Fixture List'
            $null=& $cu scrollControl @fresh -Direction up -Amount 3
            $last=Read-Counts
            Assert-Check ($last.firstRow -lt $after.firstRow -and $last.activations -eq $start.activations) 'Fresh reference scroll failed'
            $other=Get-Node 'Another List'
            $null=& $cu scrollControl @other -Direction down -Amount 1
            $second=Read-Counts
            Assert-Check ($second.otherRow -gt $start.otherRow -and $second.firstRow -eq $last.firstRow -and $second.activations -eq $start.activations) 'Wrong scroll target'
            Record-Check "PASS scrollControl firstRow=$($start.firstRow)/$($after.firstRow)/$($last.firstRow) otherRow=$($start.otherRow)/$($second.otherRow) stale rejected, no activation"
        }
        if($Mode -eq 'Controls'){
            $button=Get-Node 'Fixture Count'
            $before=& $cu find -Snapshot $button.Snapshot -AutomationId FixtureCount -Actions invoke -ExactName 'Fixture Count'
            Assert-Check ($before.matches -eq 1 -and $before.nodes[0].id -eq $button.Element) 'Button metadata'
            $byId=& $cu find -Snapshot $button.Snapshot -Field automationId -Search '^FixtureEd.t$' -Regex -Actions set_value,text
            Assert-Check ($byId.matches -eq 1 -and $byId.nodes[0].automationId -ceq 'FixtureEdit') 'Edit metadata'
            $byAction=& $cu find -Snapshot $button.Snapshot -Field actions -Search '^set_value$' -Regex -AutomationId FixtureEdit
            Assert-Check ($byAction.matches -eq 1 -and $byAction.nodes[0].id -eq $byId.nodes[0].id) 'Action filter'
            Record-Check 'PASS metadata: automationId, actions intersection, scoped regex'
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
            Assert-Check $c.value 'Target did not receive the requested value'
            # A cached search cannot see an upcoming change. Poll only fresh snapshots,
            # never repeat the action. Keep just the last miss and first hit for diff.
            $previous=$edit.Snapshot
            $old=& $cu find -Snapshot $previous -ExactName 'Fixture Ready'
            Assert-Check ($old.matches -eq 0) 'Pre-action snapshot unexpectedly changed'
            $end=[Environment]::TickCount64+10000
            $polls=0
            do {
                $remaining=$end-[Environment]::TickCount64
                Assert-Check ($remaining -gt 0) 'AXTree condition timed out'
                $fresh=& $cu tree -Count 1 -TimeoutMs $remaining
                $remaining=$end-[Environment]::TickCount64
                Assert-Check ($remaining -gt 0 -and $fresh.snapshot -ne $previous) 'No fresh sample'
                $found=& $cu find -Snapshot $fresh.snapshot -ExactName 'Fixture Ready' -TimeoutMs $remaining
                $polls++
                Assert-Check ($found.matches -le 1) 'Ambiguous fixture result'
                if ($found.matches -eq 1) { break }
                $previous=$fresh.snapshot
                Start-Sleep -Milliseconds 120
            } while ($true)
            $delta=& $cu diff -Against $previous -Snapshot $fresh.snapshot
            $hit=$found.nodes[0].id
            $added=@($delta.changes | Where-Object { $_.after -eq $hit -and
                ($_.kind -eq 'added' -or ($_.kind -eq 'ambiguous' -and $_.candidate -eq 'added')) })
            Assert-Check ($added.Count -eq 1) 'No matching change for the new control'
            $renamed=& $cu find -Snapshot $fresh.snapshot -AutomationId FixtureCount -ExactName 'Fixture Complete'
            $rename=@($delta.changes | Where-Object { $_.kind -eq 'changed' -and $_.after -eq $renamed.nodes[0].id })
            Assert-Check ($renamed.matches -eq 1 -and $rename.Count -eq 1 -and $rename[0].matchedBy -eq 'automationId' -and
                $rename[0].fields.name.before -ceq 'Fixture Count' -and $rename[0].fields.name.after -ceq 'Fixture Complete') 'Control rename'
            $summary=& $cu diff -Against $previous -Snapshot $fresh.snapshot -Summary
            Assert-Check ($summary.total -eq $delta.total -and $summary.changes.Count -eq 0) 'Summary mismatch'
            Record-Check "PASS cached diff: rename=$($rename[0].matchedBy) added=$($delta.counts.added) changed=$($delta.counts.changed) removed=$($delta.counts.removed)"
            $c=Read-Counts
            Assert-Check ($c.activations -eq $start.activations -and $c.clicks -eq 1 -and $c.value) 'Unexpected activation or changed input'
            Record-Check "PASS delayed AX control, samples=$polls change=$($added[0].kind) clicks=$($c.clicks) extraActivations=$($c.activations-$start.activations)"
        }
        if($interruptTest){
            # An executor loss requires a fresh binding, including for the fixture close below.
            . (Join-Path $PSScriptRoot 'Test-Interruption.ps1')
        }
        if($Mode -eq 'Thumbnails'){
            & (Join-Path $PSScriptRoot 'Test-Thumbnail.ps1')
        }
        if($Mode -eq 'Coordinates'){
            Assert-Check $start.clientEdges 'Native client-area edges differ from the fixture'
            Record-Check 'PASS client-area edges and exclusion of native border/title bar'
            $crop=@($($start.x+15),$($start.y+40),220,80)
            $image=& $cu shot -Region $crop -MaxDimension 110
            Assert-Check ($image.frameActionable -and $image.frame.width -eq 110 -and $image.frame.height -eq 40) 'Frame dimensions or eligibility'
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
            $null=& $cu moveWindow -X $start.edgeX -Y $start.edgeY
            Start-Sleep -Milliseconds 400
            $state=& $cu info
            try { $null=& $cu click -Frame $auto.frame.id -X 32 -Y 20;throw 'Old frame survived move' }
            catch { if ($_.Exception.Message -ne 'STALE_FRAME') {throw} }
            $screen=& $cu shot -Save
            $r=$screen.frame.window
            Record-Check "secondary=$($start.secondary) origin=$($r.x),$($r.y) window=$($r.width)x$($r.height) bitmap=$($screen.frame.width)x$($screen.frame.height) dpi=$($binding.details.dpi)->$($state.details.dpi)"
            $area=$screen.frame.imageBounds
            Record-Check "Image relative to physical window origin=$($area.x),$($area.y)"
            Assert-Check ((!$area -and $screen.frame.width -eq $r.width -and $screen.frame.height -eq $r.height) -or
                ($area.width -eq $screen.frame.width -and $area.height -eq $screen.frame.height)) 'Unknown frame geometry'
            $origin=Read-Counts
            $null=& $cu click -Space screen -X ($r.x+$origin.x+104) -Y ($r.y+$origin.y+70) -Frame $screen.frame.id
            $c=Read-Counts
            Assert-Check ($c.clicks -eq 2 -and $c.activations -eq $start.activations) 'Screen coordinate delivery'
            $frame=(& $cu shot).frame
            $null=& $cu doubleClick -Space window -Frame $frame.id -X 148 -Y 276
            $e=Read-Counts
            Record-Check "mouse panel actual=$($e.hitX),$($e.hitY) input=148,276"
            Assert-Check ($e.hitX -eq 148 -and $e.hitY -eq 276) 'Offset in physical window coordinates'
            $cut=& $cu shot -Region 60,195,200,100 -MaxDimension 100
            $null=& $cu doubleClick -Frame $cut.frame.id -X 40 -Y 40
            $e=Read-Counts
            Assert-Check ($e.hitX -eq (141+$area.x) -and $e.hitY -eq (276+$area.y)) 'Offset from cropped pixel center'
            Record-Check "PASS cropped pixel center actual=$($e.hitX),$($e.hitY) expected=$((141+$area.x)),$((276+$area.y))"
            $null=& $cu waitWindow -Session $binding.session -Visible -TimeoutMs 2500
            $null=& $cu click -Space client -X 104 -Y 70
            $null=& $cu click -Space client -X 104 -Y 70
            $got=Read-Counts
            Assert-Check ($got.clicks -eq 4 -and $got.activations -eq $start.activations) 'Client-area click without frame'
            $null=& $cu doubleClick -Space window -X 148 -Y 276
            $got=Read-Counts
            Record-Check "Unframed actual=$($got.hitX),$($got.hitY) client=$($got.x),$($got.y)"
            Assert-Check ($got.hitX -eq 148 -and $got.hitY -eq 276) 'Unframed absolute window coordinate mismatch'
            $null=& $cu doubleClick -Space screen -X ($r.x+152) -Y ($r.y+279)
            $got=Read-Counts
            Assert-Check ($got.hitX -eq 152 -and $got.hitY -eq 279) 'Unframed screen coordinate mismatch'
            $null=& $cu doubleClick -Space normalized -X (155/($r.width-1)) -Y (278/($r.height-1))
            $got=Read-Counts
            Assert-Check ($got.hitX -eq 155 -and $got.hitY -eq 278) 'Unframed normalized coordinate mismatch'
            $null=& $cu doubleClick -Space client -X (160-$got.x) -Y (277-$got.y)
            $got=Read-Counts
            Assert-Check ($got.hitX -eq 160 -and $got.hitY -eq 277) 'Unframed client coordinate mismatch'
            Record-Check 'PASS unframed client, window, screen, normalized and no unexpected activation'
            $folder=Join-Path $test 'Multiple'
            $batch=@(@{action='capture';maxDimension=160},@{action='click';space='client';x=104;y=70;frame='latest'},
                @{action='capture';format='jpeg';maxDimension=180})
            $multi=& $cu run -Steps $batch -Save -Directory $folder -BaseName Sample -StartIndex 8 -PassThru
            Assert-Check ($multi.captures.Count -eq 2 -and !$multi.captures[0].actionable -and $multi.captures[1].actionable -and
                $multi.captures[1].step -eq 2 -and $multi.captures[1].base64 -and (Test-Path -LiteralPath (Join-Path $folder Sample-008.png)) -and
                (Test-Path -LiteralPath (Join-Path $folder Sample-009.jpg))) 'Multiple images or latest reference'
            $queued=& $cu run -Steps $batch -Queue
            $deadline=[datetime]::UtcNow.AddSeconds(10)
            do {Start-Sleep -Milliseconds 120; $out=& $cu task -Id $queued.taskId -Save -Directory $folder -BaseName Sample}
            until ($out.captures -or [datetime]::UtcNow -gt $deadline)
            $copy=& $cu task -Id $queued.taskId -Save -Directory $folder -BaseName Sample
            Assert-Check ($out.captures[0].number -eq 10 -and $copy.captures[1].number -eq 13 -and
                (Read-Counts).clicks -eq 6) 'Queued retrieval should not replay clicks'
            $again=& $cu task -Id $queued.taskId -Save -Directory $folder -BaseName Sample -StartIndex 9 -Digits 4
            Assert-Check ($again.captures[0].number -eq 14 -and $again.captures[1].number -eq 15 -and
                (Read-Counts).clicks -eq 6) 'Existing ordinal reused across formats or padding'
            Record-Check 'PASS batch mixed image formats, latest, numbered saves and repeat retrieval'
            $secondTag=[guid]::NewGuid().ToString('N')
            $other=Start-Process -FilePath $exe -ArgumentList @('--fixture',$secondTag) -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
            try {
                $new=& $cu waitWindow -ProcessId $other.Id -Title "CuaMux-Check-$secondTag" -TimeoutMs 8000
                $bound=& $cu rebind -Session $binding.session -WindowId $new.id -ProcessId $other.Id -ConfirmAction -ProbeMode off
                Assert-Check ($bound.session -ne $binding.session -and $bound.details.pid -eq $other.Id) 'Rebind identity'
                try { $null=& $cu info -Session $binding.session;throw 'Reused previous session' }
                catch { if ($_.Exception.Message -ne 'SESSION_EXPIRED') {throw} }
                $null=& $cu rebind -Session $bound.session -WindowId $binding.target -ProcessId $fixture.Id -ConfirmAction -ProbeMode off
                Record-Check 'PASS screen coordinate click, invalidated old frame and rebound between exact PIDs'
            } finally {
                if (!$other.HasExited -and $other.MainModule.FileName -eq $exe) {
                    [void]$other.CloseMainWindow()
                    Assert-Check ($other.WaitForExit(4000)) 'Second fixture still running'
                }
            }
        }
        if($Mode -eq 'MouseFront'){
            Record-Check "READY CuaMux-Check-$tag requires focus"
            $null=& $cu waitFocus -TimeoutMs 60000
            $first=& $cu shot
            $x=$start.x+120
            $y=$start.y+245
            $move=& $cu movePointer -Frame $first.frame.id -X ($first.frame.window.x+$x) -Y ($first.frame.window.y+$y) -Space screen -Foreground
            Start-Sleep -Milliseconds 650
            $c=Read-Counts
            Assert-Check ($move.steps[0].effect -eq 'verified' -and $c.Hover -gt 0) 'Move or hover not verified'
            $f=& $cu shot -Cursor
            $null=& $cu doubleClick -Frame $f.frame.id -X $x -Y $y -Foreground
            $double=Read-Counts
            Record-Check "Foreground screenshot point requested=$x,$y received=$($double.hitX),$($double.hitY) offset=$($f.frame.imageBounds.x),$($f.frame.imageBounds.y)"
            Assert-Check ($double.hitX -eq ($x+$f.frame.imageBounds.x) -and $double.hitY -eq ($y+$f.frame.imageBounds.y)) 'Double-click origin'
            Assert-Check ($double.Doubles -eq $c.Doubles+1 -and $double.press -eq $c.press+2 -and $double.release -eq $c.release+2) 'Missing double event'
            $f=& $cu shot
            $null=& $cu click -Modifiers ctrl -Foreground -Frame $f.frame.id -Space window -X ($x+212) -Y $y
            $end=Read-Counts
            Record-Check "Foreground window point requested=$($x+212),$y received=$($end.hitX),$($end.hitY)"
            Assert-Check ($end.hitX -eq ($x+212) -and $end.hitY -eq $y) 'Ctrl click origin'
            Assert-Check ($end.CtrlFlag -eq $double.CtrlFlag+1 -and $end.CtrlKey -eq $double.CtrlKey+1 -and $end.press -eq $double.press+1) 'Ctrl not received'
            Record-Check 'PASS real pointer and hover, one double click, Ctrl held and MK_CONTROL on click'
        }
        if($Mode -eq 'Mouse'){
            $first=& $cu shot -Preset small
            $point=@{Frame=$first.frame.id;Space='window';X=($start.x+120);Y=($start.y+238)}
            foreach ($invalid in @({& $cu movePointer @point},{& $cu doubleClick @point -Modifiers ctrl},{& $cu click @point -Modifiers ctrl})) {
                try { $null=& $invalid; throw 'Invalid fallback' }
                catch { if ($_.Exception.Message -ne 'UNSUPPORTED') {throw} }
            }
            $observed=& $cu doubleClick @point -AfterShot -Format jpeg -Quality 80
            $events=Read-Counts
            Assert-Check ($events.press -eq 2 -and $events.release -eq 2 -and $events.Doubles -eq 1 -and
                $observed.steps.Count -eq 2 -and $observed.base64.Length -gt 100) 'Double click or post-image missing'
            Record-Check 'PASS one background double click, two downs, two ups, one double event, JPEG and no fallback'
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
            Report-Step 'moveWindow' { & $cu moveWindow -X ($rect.x-15) -Y ($rect.y-15) }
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
        try { $null=& $cu close -WindowId $binding.target -ProcessId $fixture.Id; throw 'Expected close approval' }
        catch {
            if ($_.Exception.Message -ne 'APPROVAL_REQUIRED') {throw}
            $approval=$_.Exception.Data['detail']
        }
        Assert-Check ($approval.next -eq 'askUserThenConfirm' -and $approval.operation -eq 'Close') 'Unexpected close policy'
        # Only the fresh counter fixture owned by this script may be closed here.
        Assert-Check (!$fixture.HasExited -and $fixture.MainModule.FileName -eq $exe) 'Fixture identity changed'
        $null=& $cu confirm -Id $approval.requestId
        Report-Step 'requestClose' { & $cu close -WindowId $binding.target -ProcessId $fixture.Id -Approval $approval.requestId }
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
