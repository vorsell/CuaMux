# Windows UI Automation locators for the WinForms test installation.
function Get-TestPanel([int]$ProcessId) {
    $proc=Get-Process -Id $ProcessId
    $expected=Join-Path $test 'Results/bin/CuaMux.Panel/release/CuaMux.Panel.exe'
    Assert-Panel ($proc.Path -eq $expected) 'Unrelated process'
    return $proc
}
function Get-TestMain([int]$ProcessId) {
    $null=Get-TestPanel $ProcessId
    $handle=[PanelFixture]::MainFrame($ProcessId)
    $form=[System.Windows.Automation.AutomationElement]::FromHandle($handle)
    Assert-Panel ($form.Current.AutomationId -eq 'CuaMuxPanel') 'Unexpected automation root'
    return $handle
}
function Get-TestControl([int]$ProcessId,[string]$Id) {
    # The Manager acknowledges appearance before WinForms has rebuilt the controls.
    # Retry lookup only. Never repeat an invocation or accept a replacement process.
    $filter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id)
    $limit=[datetime]::UtcNow.AddSeconds(5)
    do {
        try {
            $form=[System.Windows.Automation.AutomationElement]::FromHandle((Get-TestMain $ProcessId))
            $node=$form.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$filter)
            if ($node -and $node.Current.ProcessId -eq $ProcessId) {return $node}
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 100
    } while ([datetime]::UtcNow -lt $limit)
    throw "Missing control $Id"
}
function Invoke-TestControl([int]$ProcessId,[string]$Id,[int]$Index=-1) {
    $node=Get-TestControl $ProcessId $Id
    if ($Index -ge 0) {
        [PanelFixture]::Select($node.Current.NativeWindowHandle,$Index,$ProcessId)
    } else {
        $node.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
}
function Get-Editor([int]$ProcessId,[string]$Id) {
    (Get-TestControl $ProcessId "setting.$Id").GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
}
