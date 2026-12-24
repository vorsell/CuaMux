# Run after a Release build. Never attach to the user's existing window.
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$results=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../Results'))
$exe=(Resolve-Path -LiteralPath (Join-Path $results 'bin/CuaMux.PanelTests/release/CuaMux.PanelTests.exe')).Path
function Get-ProbeElement([System.Windows.Automation.AutomationElement]$Root,[string]$Id) {
    $condition=[System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $found=$Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
    if (!$found -or $found.Current.ProcessId -ne $probe.Id) {throw "Missing element $Id"}
    $found
}
$probe=Start-Process -FilePath $exe -WorkingDirectory (Split-Path -Parent $exe) -ArgumentList '--ime' -WindowStyle Normal -PassThru
try {
    $window=$null
    for ($i=0; $i -lt 70; $i++) {
        Start-Sleep -Milliseconds 100
        $probe.Refresh()
        if ($probe.HasExited) {throw 'Probe exited'}
        if ($probe.MainWindowHandle -and $probe.MainWindowTitle -like '输入法诊断*') {
            $window=[System.Windows.Automation.AutomationElement]::FromHandle($probe.MainWindowHandle)
            if ($window.Current.ProcessId -eq $probe.Id) {break}
        }
    }
    if (!$window -or $window.Current.ProcessId -ne $probe.Id) {throw 'Probe window missing'}
    Start-Sleep -Milliseconds 300
    $dir=Get-ChildItem -LiteralPath (Join-Path $results 'DesktopTests/Ime') -Directory -Filter "*-$($probe.Id)-Manual" |
        Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName
    $events=Join-Path $dir 'Events.jsonl'
    $sample=Get-ProbeElement $window 'Sample'
    $report=foreach ($id in 'A','B','C','D','F','G','H') {
        $sample.SetFocus()
        Start-Sleep -Milliseconds 170
        # Use GetFocus from the owning UI thread as in the mouse-message cases.
        $before=Get-Content -LiteralPath $events -Encoding UTF8 -Tail 1 | ConvertFrom-Json
        if ($before.Current.Focus -ne '输入框') {throw "Input not focused before $id"}
        $control=Get-ProbeElement $window $id
        $invoke=$control.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        Start-Sleep -Milliseconds 420
        $rows=Get-Content -LiteralPath $events -Encoding UTF8 | ForEach-Object {ConvertFrom-Json -InputObject $_}
        $click=@($rows | Where-Object {$_.Event -eq 'Click' -and $_.Target -eq $id})
        if ($click.Count -ne 1) {throw "Click not observed exactly once on $id"}
        if ($id -in 'C','D','H' -and !($rows | Where-Object {$_.Event -eq '重建后' -and $_.Target -eq $id})) {
            throw "Rebuild missing on $id"
        }
        $state=$rows[-1].Current
        "PASS $id   click=$($click[0].Current.Focus)   after=$($state.Focus)   layout=$($state.Layout)   IME=$($state.Ime.Open) $($state.Ime.Conversion)"
    }
    $dir
    $report | Tee-Object -FilePath (Join-Path $dir 'Invoke.txt')
}
finally {
    if (!$probe.HasExited) {
        [void]$probe.CloseMainWindow()
        if (!$probe.WaitForExit(3000)) {Write-Warning "Close the test window for PID $($probe.Id)"}
    }
    $probe.Dispose()
}
