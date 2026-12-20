# Exercise the PowerShell boundary without sharing the user's instance or module.
$ErrorActionPreference='Stop'
$root = Split-Path -Parent $PSScriptRoot
$copy = Join-Path $root ('Results/ManagerTests/' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory((Join-Path $copy 'Scripts'))
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Cu.psm1') -Destination (Join-Path $copy 'Scripts')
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
    if ((& $entry status).online) { throw 'Unexpected running manager' }
    if ((& $entry gui status).running) { throw 'GUI status started a manager' }
    # Simulate the handoff with the same startup gate and the same fixed client image.
    # No panel is installed in this copy, so a GUI or human decision cannot be triggered.
    $client = Join-Path $copy 'Results/bin/CuaMux.Client/release'
    $checks = Join-Path $root 'Results/bin/CuaMux.PanelTests/release'
    foreach ($name in 'CuaMux.PanelTests.dll','CuaMux.PanelTests.runtimeconfig.json','CuaMux.PanelTests.deps.json','CuaMux.Panel.dll') {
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
    $key = & $entry identity -Owner a
    $binding = & $entry acquire Editor -Owner a -Name '测试' -Context primary
    $session = & $entry heartbeat -Owner a -Context primary -LeaseSeconds 120 -Identity $key
    if ($session.session -ne $binding.session -or $session.name -ne '测试') { throw 'Identity mismatch' }
    $steps = @(@{action='click'}, @{action='wait';delayMs=10})
    $batch = & $entry run -Steps $steps -Owner a -Context primary
    if ($batch.steps.Count -ne 2 -or $batch.steps[0].dispatch -ne 'sent') { throw 'Mock batch failed' }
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
} finally {
    try {
        if ($online) {
            $null = & $entry stop -Owner a
            for ($i=0; $i -lt 20; $i++) {
                Start-Sleep -Milliseconds 100
                if (!(& $entry status -Owner a).online) { break }
            }
        }
    } finally { Remove-Module -ModuleInfo $module }
}
