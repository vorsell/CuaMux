function Assert-CuaMuxBuildIdle([string]$Root,[switch]$AllowIsolatedTests) {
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
