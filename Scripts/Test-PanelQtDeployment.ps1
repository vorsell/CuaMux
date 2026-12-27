# Stage a panel-free install first, then the native tray in another fresh root.
# This tests deployment isolation on this host, not the presence of runtimes on a new PC.
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
if (!$IsWindows -or [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Use an ordinary Windows desktop'}
$root=Split-Path -Parent $PSScriptRoot
. (Join-Path $PSScriptRoot 'Panel.Install.ps1')
$run=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($run)
$report=Join-Path $run 'Report.txt'
function Write-Check([string]$Text) { Add-Content -LiteralPath $report -Value $Text; Write-Host $Text }
function Assert-Panel([bool]$Ok,[string]$Reason) {if (!$Ok) {throw $Reason}}
Write-Check "Report=$report"
$saved=@{}
foreach($key in @('PATH')+@(Get-ChildItem Env: | Where-Object Name -match '^(QT_|QT6_|QML|QTDIR$)' | ForEach-Object Name)){
    $saved[$key]=[Environment]::GetEnvironmentVariable($key)
}
try {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$null) }
    $env:PATH="$env:SystemRoot\System32;$env:SystemRoot"
    foreach ($mode in 'off','tray') {
        $test=Join-Path $run $mode
        foreach ($dir in 'Config','Scripts') { [void][IO.Directory]::CreateDirectory((Join-Path $test $dir)) }
        Copy-PanelHostFiles -Root $root -Test $test
        $stage=Join-Path $test 'Results/bin/CuaMux.Panel/release'
        $config=@{gui=@{startup='off';language='zh';theme='dark'};idleSeconds=90
            sounds=@{enabled=$false};approvalNotification=@{windows=$false;sound=$false};emergencyStop=@{enabled=$false}}
        [IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($config|ConvertTo-Json -Depth 6))
        if ($mode -eq 'tray') {
            # Exercise the real build's default with no edition argument.
            Copy-PanelEdition -Root $root -Destination $stage
            $items=foreach ($file in Get-ChildItem -LiteralPath $stage -Recurse -File) {
                $name=[IO.Path]::GetRelativePath($stage,$file.FullName)
                if ($name -match '^Languages\\.*\.json$|^Assets\\Icons\\.*\.ico$') {
                    $source=Join-Path $root "Source/CuaMux.Panel/$name"
                    Assert-Panel ((Get-FileHash -LiteralPath $file.FullName).Hash -eq (Get-FileHash -LiteralPath $source).Hash) "Stale resource $name"
                } elseif ($name -notin 'qt.conf','CuaMux.Panel.exe','Qt6Core.dll','Qt6Gui.dll','Qt6Widgets.dll','platforms\qwindows.dll','imageformats\qico.dll') {
                    throw "Review new panel dependency $name"
                }
                [pscustomobject]@{name=$name;version=$file.VersionInfo.FileVersion;bytes=$file.Length;sha256=(Get-FileHash -LiteralPath $file.FullName).Hash}
            }
            $items | Sort-Object name | Export-Csv -LiteralPath (Join-Path $run 'NativeInventory.csv')
            Write-Check "PASS $($items.Count) staged panel files, icons and language files match source"
        } else {Assert-Panel (!(Test-Path -LiteralPath $stage)) 'Unexpected panel installation'}
        $module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
        $cu=$module.ExportedFunctions['cu']
        Push-Location -LiteralPath $test
        try {
            $s=& $cu start -Gui $mode -Owner lab
            $watch=[Diagnostics.Stopwatch]::StartNew()
            do {
                Start-Sleep -Milliseconds 200
                $s=& $cu status -Owner lab
            } until ($mode -eq 'off' -or $s.gui.tray -or $s.gui.exhausted -or $watch.Elapsed.TotalSeconds -gt 20)
            Assert-Panel ($s.online -and $s.simulated -and !$s.brokerOnline -and !$s.emergencyStop.hookReady -and
                $s.auditHealthy -and !$s.gui.visible -and !$s.gui.exhausted -and !$s.gui.restarts) "Unexpected startup $mode"
            if ($mode -eq 'off') {
                Assert-Panel (!$s.gui.running -and !$s.gui.pid -and !$s.gui.tray) 'Headless started a panel'
                $binding=& $cu acquire Editor -Owner lab -Context main -ProbeMode off
                Assert-Panel ($binding.session -and (& $cu status -Owner lab).sessions -eq 1) 'Headless session unavailable'
                $null=& $cu release -Owner lab -Context main
                Write-Check 'PASS no panel files and no tray, synthetic headless bind and release'
            } else {
                Assert-Panel ($s.gui.tray -and $s.gui.pid -and $s.gui.language -eq 'zh' -and $s.gui.theme -eq 'dark') 'Missing private tray'
                $p=Get-Process -Id $s.gui.pid
                Assert-Panel ($p.Path -eq (Join-Path $stage 'CuaMux.Panel.exe') -and
                    $p.Parent.Path -eq (Join-Path $test 'Results/bin/CuaMux.Client/release/CuaMux.Client.exe')) 'Unexpected target'
                $dlls=@($p.Modules)
                foreach ($name in 'Qt6Core.dll','Qt6Gui.dll','Qt6Widgets.dll','platforms\qwindows.dll','imageformats\qico.dll') {
                    Assert-Panel ((Join-Path $stage $name) -in $dlls.FileName) "Missing local module $name"
                }
                $runtimes=@($dlls | Where-Object ModuleName -match '^(msvcp|vcruntime)\d+.*\.dll$' | ForEach-Object ModuleName)
                Write-Check "PASS private tray, local Qt modules, qwindows and qico, system-only PATH. Host runtime names: $($runtimes -join ', ')"
            }
        } finally {
            try { if ((& $cu status -Owner lab).online) {$null=& $cu stop -Owner lab -Now} }
            finally {Pop-Location; Remove-Module -ModuleInfo $module}
        }
        $limit=[DateTime]::UtcNow.AddSeconds(10)
        do {
            Start-Sleep -Milliseconds 200
            $remaining=@(Get-Process 'CuaMux.*' -ErrorAction SilentlyContinue | Where-Object {$_.Path -and $_.Path.StartsWith($test+'\',[StringComparison]::OrdinalIgnoreCase)})
        } until (!$remaining.Count -or [DateTime]::UtcNow -ge $limit)
        Assert-Panel (!$remaining.Count) "Live processes after $mode"
        Write-Check "PASS $mode retired"
    }
} catch {
    Write-Check "FAIL $($_.Exception.Message) line=$($_.InvocationInfo.ScriptLineNumber)"
    throw
} finally {
    foreach ($key in $saved.Keys) { [Environment]::SetEnvironmentVariable($key,$saved[$key]) }
}
