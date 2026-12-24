# Run with PowerShell 7. Test executables use synthetic targets and no physical audio output.
[CmdletBinding()]
param([switch]$AllowIsolatedTests)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
function Assert-CuaMuxBuildIdle {
    $running = Get-CimInstance Win32_Process -Filter "Name LIKE 'CuaMux%' OR Name = 'dotnet.exe'" -ErrorAction Stop |
        Where-Object { $_.Name -like 'CuaMux*' -or $_.CommandLine -match 'CuaMux\.(CoreTests|ProtocolTests|ManagerTests|ExecutorTests|PanelTests|Panel|Broker|Client|MockExecutor|Executor)' }
    if ($AllowIsolatedTests) {
        $prefix = [IO.Path]::GetFullPath((Join-Path $root 'Results/DesktopTests')) + '\'
        $running = $running | Where-Object {
            !$_.ExecutablePath -or !$_.ExecutablePath.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)
        }
    }
    if ($running) { throw "Active CuaMux processes: $($running.ProcessId -join ', ')" }
}
Push-Location -LiteralPath $root
$previous = @{}
try {
    Assert-CuaMuxBuildIdle
    $offline = Join-Path $root 'Results/OfflineFeed'
    [void][IO.Directory]::CreateDirectory($offline)
    if (Get-ChildItem -LiteralPath $offline -Force) { throw 'OfflineFeed must be empty' }
    $variables = @{DOTNET_CLI_HOME=(Join-Path $root 'Results/CliHome'); DOTNET_NOLOGO='1'; DOTNET_CLI_TELEMETRY_OPTOUT='1'; DOTNET_ADD_GLOBAL_TOOLS_TO_PATH='false'}
    foreach ($key in $variables.Keys) {
        $previous[$key]=[Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key,$variables[$key])
    }
    $dir = Join-Path $root 'Results/ManagerTests'
    [void][IO.Directory]::CreateDirectory($dir)
    $report = Join-Path $dir ("Offline-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '.txt')
    Write-Output "Report $report"
    dotnet build ./CuaMux.slnx -c Release -m:1 --disable-build-servers --source $offline -p:NuGetAudit=false -warnaserror | Tee-Object -FilePath $report
    if ($LASTEXITCODE) { throw 'Offline build failed' }
    foreach ($suite in 'CuaMux.CoreTests','CuaMux.ProtocolTests','CuaMux.ManagerTests','CuaMux.ExecutorTests','CuaMux.PanelTests') {
        dotnet "./Results/bin/$suite/release/$suite.dll" | Tee-Object -FilePath $report -Append
        if ($LASTEXITCODE) { throw "$suite failed" }
    }
    & (Join-Path $PSScriptRoot 'Test-Client.ps1') | Tee-Object -FilePath $report -Append
    Assert-CuaMuxBuildIdle
    'PASS build outputs are idle' | Tee-Object -FilePath $report -Append
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key]) }
    Pop-Location
}
