# Exercise the PowerShell boundary without sharing the user's instance or module.
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
$copy = Join-Path $root ('Results/ManagerTests/' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $copy 'Scripts'))
Copy-Item -LiteralPath @((Join-Path $PSScriptRoot 'Cu.psm1'),(Join-Path $PSScriptRoot 'Cu.Output.ps1'),(Join-Path $PSScriptRoot 'Cu.Windows.ps1')) -Destination (Join-Path $copy 'Scripts')
foreach ($program in 'CuaMux.Client','CuaMux.MockExecutor') {
    $path = "Results/bin/$program/release"
    $dest = Join-Path $copy $path
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $path) -File | Where-Object Extension -in '.dll','.exe','.json' |
        Copy-Item -Destination $dest
}
[void][IO.Directory]::CreateDirectory((Join-Path $copy 'Config'))
[IO.File]::WriteAllText((Join-Path $copy 'Config/Manager.local.json'),'{"sounds":{"enabled":false}}')
$module = Import-Module (Join-Path $copy 'Scripts/Cu.psm1') -PassThru -Scope Local
$entry = $module.ExportedFunctions['cu']
$online = $false
try {
    # A pre-existing alias keeps its meaning. The dedicated entry must remain usable.
    Set-Alias -Name cu -Value Get-Date -Scope Local
    $commands=Get-Command cu -All
    if ($commands[0].CommandType -ne 'Alias' -or (Invoke-CuaMux status).online) {throw 'Alias collision'}
    $testConfig=Join-Path $copy 'Config/Manager.local.json'
    $configText=[IO.File]::ReadAllText($testConfig)
    try {
        $missing=Join-Path $copy 'Absent.dll'
        [IO.File]::WriteAllText($testConfig,(@{desktop=@{library=$missing}}|ConvertTo-Json))
        $offlineDoctor=Invoke-CuaMux doctor
        if($offlineDoctor.online -or $offlineDoctor.simulated -or $offlineDoctor.diagnostic.problem -ne 'DRIVER_MISSING') {
            throw 'Missing offline Driver diagnosis'
        }
    } finally { [IO.File]::WriteAllText($testConfig,$configText) }
    'PASS separate module entry under alias collision and missing Driver diagnosis'
    if ((& $entry status).online) { throw 'Unexpected running manager' }
    $who=& $entry owner -Owner 'local-read-only' -Context offline
    if ($who.ownerDigest.Length -ne 12 -or $who.source -ne 'parameter' -or $who.context -ne 'offline' -or
        ($who | ConvertTo-Json).Contains('local-read-only')) {throw 'Offline owner mismatch'}
    if ((& $entry gui status).running) { throw 'GUI status started a manager' }
    # Simulate the handoff with the same startup gate and the same fixed client image.
    # No panel is installed in this copy, so a GUI or human decision cannot be triggered.
    $client = Join-Path $copy 'Results/bin/CuaMux.Client/release'
    $checks = Join-Path $root 'Results/bin/CuaMux.PanelTests/release'
    foreach ($name in 'CuaMux.PanelTests.dll','CuaMux.PanelTests.runtimeconfig.json','CuaMux.PanelTests.deps.json','CuaMux.Panel.dll','CuaMux.Panel.Core.dll') {
        Copy-Item -LiteralPath (Join-Path $checks $name) -Destination $client
    }
    dotnet (Join-Path $client 'CuaMux.PanelTests.dll') --test-handoff
    $code = $LASTEXITCODE
    $reopened = & $entry status -Owner observer
    $online = $reopened.online
    if ($online) { $started = & $entry start -Owner a -Gui off }
    if ($code -or !$online -or !$reopened.simulated -or !$reopened.pinned -or $reopened.gui.mode -ne 'window' -or
        $reopened.gui.page -ne 'runtime' -or $reopened.sessions -or $reopened.brokerOnline -or $reopened.executorReady) {
        throw 'Manager handoff did not start an empty instance on the runtime page'
    }
    if ($started.instance -ne $reopened.instance) { throw 'Client start replaced the restarted Manager' }
    'PASS PowerShell Manager endpoint handoff, fresh runtime view and client reconnect'
    if (!$started.simulated -or $started.executorReady) { throw 'Startup was not lazy' }
    try { $null=& $entry start -Owner a -Elevated; throw 'Unexpected live Broker in simulation' }
    catch { if ($_.Exception.Message -ne 'ELEVATION_UNAVAILABLE') {throw} }
    $null=& $entry gui show -Owner a
    for ($n=0;$n -lt 10;$n++) {
        $view=& $entry gui status -Owner a
        if ($view.exhausted) {break}
        Start-Sleep -Milliseconds 100
    }
    if ($view.error -ne 'PANEL_MISSING' -or $view.running) {throw 'Missing panel did not degrade safely'}
    $null=& $entry gui exit -Owner a
    $review=& $entry request -Owner b -Kind reviewer
    if ($review.next -ne 'openPanel') {throw 'Expected panel-only review delegation'}
    $null=& $entry withdraw -Owner b -Id $review.requestId -Version $review.version
    if (!$module.ExportedFunctions['Invoke-CuaMux']) { throw 'Missing unambiguous module entry' }
    $resumeTest=Join-Path $PSScriptRoot 'Test-Session.ps1'
    $clientPwsh=Join-Path $PSHOME 'pwsh.exe'
    foreach ($stage in 'Acquire','Continue','Release') {
        & $clientPwsh -NoProfile -NonInteractive -File $resumeTest -Root $copy -Phase $stage
        if($LASTEXITCODE) {throw "PowerShell process handoff failed in $stage"}
    }
    'PASS separate PowerShell sessions, protected export, resume, isolation and release'
    $key = & $entry identity -Owner a
    $binding = & $entry acquire Editor -Owner a -Name '测试' -Context primary
    $session = & $entry heartbeat -Owner a -Context primary -LeaseSeconds 120 -Identity $key
    if ($session.session -ne $binding.session -or $session.name -ne '测试') { throw 'Identity mismatch' }
    foreach($invalid in @(
        {& $entry move -X 1 -Y 2},
        {& $entry tree -Snapshot old},
        {& $entry run -Owner a -Context primary -Steps @(@{action='click'},@{action='move';x=1;y=1})},
        {& $entry find -Name 'save'}, {& $entry type 'positional'}, {& $entry click -Id wrong}
    )) {
        try { $null=& $invalid; throw 'Unexpected action' }
        catch { if ($_.Exception.Message -notmatch '^(AMBIGUOUS_MOVE|INVALID_PARAMETER_FOR_ACTION|USE_EXACTNAME|USE_ELEMENT)'){throw} }
    }
    if ((& $entry history -Owner a -Context primary).total) {throw 'Invalid input reached backend'}
    if ((& $entry waitWindow -Owner a -Title 'Editor' -TimeoutMs 3000).id -ne 'window') {throw 'Exact wait failed'}
    $steps = @(@{action='click'}, @{action='wait';delayMs=10})
    $batch = & $entry run -Steps $steps -Owner a -Context primary
    if ($batch.steps.Count -ne 2 -or $batch.steps[0].dispatch -ne 'sent') { throw 'Mock batch failed' }
    try { $null=& $entry click -Owner a -Context primary -WaitForFocus; throw 'Mock must not ignore input guard' }
    catch { if ($_.Exception.Message -ne 'UNSUPPORTED') {throw} }
    $receipt=& $entry history -Owner a -Context primary -Id $batch.taskId
    if ($receipt.lastCompleted -ne 1 -or $receipt.dispatch -ne 'sent') {throw 'Receipt missing'}
    if ((& $entry doctor -Owner a -Context primary).diagnostic.mode -ne 'simulation') {throw 'Mock diagnostics missing'}
    'PASS ambiguous command rejection, exact title wait and task history'
    $props=([xml](Get-Content -LiteralPath (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup
    $expected=$props.VersionPrefix + $(if ($props.VersionSuffix) { '-' + $props.VersionSuffix })
    if (!(& $entry help).Contains('movePointer') -or ((& $entry version) -split '\+')[0] -cne $expected) {throw 'Local help/version'}
    # Change only the simulated instance. A rejected or replayed action must never reach the worker.
    $beforeRules=[IO.File]::ReadAllText($testConfig)
    try {
        $configured=$beforeRules | ConvertFrom-Json -AsHashtable
        $configured.operationRules=@{click='twoStep'}
        [IO.File]::WriteAllText($testConfig,($configured | ConvertTo-Json -Depth 12))
        $null=& $entry reload -Owner a
        try { $null=& $entry click -Owner a -Context primary; throw 'Missing click approval' }
        catch {
            if ($_.Exception.Message -ne 'APPROVAL_REQUIRED') {throw}
            $ask=$_.Exception.Data['detail']
            if (!$ask.requestId -or $ask.next -ne 'askUserThenConfirm') {throw 'Missing approval routing detail'}
        }
        $null=& $entry confirm -Owner a -Context primary -Id $ask.requestId
        $receipt=& $entry click -Owner a -Context primary -Approval $ask.requestId
        if (!$receipt.taskId) {throw 'Approved click missing'}
        try { $null=& $entry click -Owner a -Context primary -Approval $ask.requestId; throw 'Ticket reused' }
        catch { if ($_.Exception.Message -ne 'APPROVAL_INVALID') {throw} }
    } finally {
        [IO.File]::WriteAllText($testConfig,$beforeRules)
        $null=& $entry reload -Owner a
    }
    'PASS simulated approval details, command resubmission and single-use protection'
    $self=& $entry reserve -Owner a -Context reserve
    $exact=& $entry bind -Owner a -Context reserve -Session $self.session -WindowId 'window'
    if ($exact.session -ne $self.session -or !(& $entry owner -Owner a -Context reserve).owners) {throw 'Bind identity'}
    $null=& $entry release -Owner a -Context reserve
    if (!(& $entry doctor -Owner a -Live).live -or !(& $entry config -Owner a)) {throw 'Live diagnostics'}
    $null=& $entry pause -Owner a -Pending hold -InFlight step
    $queued=& $entry click -Owner a -Context primary -Queue
    if ((& $entry tasks -Owner a -Context primary).items[0].taskId -ne $queued.taskId) {throw 'Missing task'}
    $null=& $entry pause -Owner a -Pending cancel
    $null=& $entry resume -Owner a
    $null=& $entry stop -Owner a -WhenNoSessions -IncludeSelf
    if (!(& $entry status -Owner a).whenNoSessions) {throw 'Exit plan not armed'}
    $null=& $entry stop -Owner a -Cancel
    'PASS CLI reserve, bind, owner, live diagnosis, tasks, pause and deferred exit'
    $shot = & $entry shot -Owner a -Context primary
    if ($shot.base64.Length -lt 1000 -or ($shot | Out-String).Length -gt 4096) { throw 'Capture display leaked data' }
    # An incomplete hand edit on disk must not break normal calls to the live instance.
    $local=Join-Path $copy 'Config/Manager.local.json'
    $initialText=[IO.File]::ReadAllText($local)
    try {
        [IO.File]::WriteAllText($local,'{')
        $page = & $entry windows -Owner a -Paged
    } finally { [IO.File]::WriteAllText($local,$initialText) }
    $hits = & $entry result -Id $page.resultId -Owner a -Search 'Editor'
    if ($hits.matches.Count -ne 1) { throw 'Search failed' }
    $more=& $entry windows -Owner a -Paged -Full
    if ($more.resultId -eq $page.resultId -or @(& $entry results -Owner a).Count -lt 2) {throw 'Expected distinct pages'}
    $null=& $entry dropResult -Owner a -Id $more.resultId
    $null=& $entry clearResults -Owner a
    if (@(& $entry results -Owner a).Count -ne 0) {throw 'Unexpected retained pages'}
    $halt = & $entry emergency -Owner a
    try { & $entry shot -Owner a -Context primary; throw 'Stop missed' } catch { if ($_.Exception.Message -ne 'STOPPED') { throw } }
    $null = & $entry resume -Owner a -Epoch $halt.epoch
    $null = & $entry release -Owner a -Context primary
    [IO.File]::WriteAllText($local,'{"sounds":{"enabled":false},"executorIdleSeconds":1,"idleSeconds":90}')
    $null=& $entry reload -Owner a
    $deadline=[datetime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 200
        $idle=& $entry status -Owner a
    } while ($idle.executorReady -and [datetime]::UtcNow -lt $deadline)
    if (!$idle.online -or $idle.executorReady -or $idle.executorIdleSeconds -ne 1 -or $idle.idleSeconds -ne 90) {
        throw 'Idle executor did not retire independently'
    }
    if (!(Test-Path -LiteralPath (Join-Path $copy 'Logs') -PathType Container)) {throw 'Missing log directory'}
    'PASS existing connection during file edits, independent idle retirement and log root'
    'PASS PowerShell cu lifecycle, identity, Unicode name, batch, results and stop'
    $before=& $entry status -Owner a
    $handoff=& $entry restart -Owner a -Epoch $before.epoch -ConfirmAction
    if (!$handoff.restarting) {throw 'No restart receipt'}
    $until=[Environment]::TickCount64+18000
    do {
        Start-Sleep -Milliseconds 300
        try { $next=& $entry status -Owner probe } catch { $next=$null }
    } until (($next.online -and $next.instance -ne $before.instance) -or [Environment]::TickCount64 -gt $until)
    if (!$next.online -or $next.instance -eq $before.instance -or $next.sessions -or $next.gui.mode -ne 'off') {
        throw 'Expected new empty headless manager'
    }
    $null=& $entry start -Owner a -Reset -Gui off
    $null=& $entry reserve -Owner a
    $null=& $entry stop -Owner a -WhenNoSessions -IncludeSelf
    $null=& $entry release -Owner a
    for($i=0;$i -lt 25;$i++) {
        Start-Sleep -Milliseconds 160
        if (!(& $entry status -Owner probe).online) { $online=$false; break }
    }
    if ($online) {throw 'Session-free exit timed out'}
    'PASS CLI restart, fresh headless identity and shutdown after release'
} finally {
    try {
        if ($online -and (& $entry status -Owner probe).online) {
            $null = & $entry stop -Owner a
            for ($i=0; $i -lt 20; $i++) {
                Start-Sleep -Milliseconds 100
                if (!(& $entry status -Owner a).online) { break }
            }
        }
    } finally { Remove-Module -ModuleInfo $module }
}
