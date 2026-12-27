# The only UI automation target is the exact staged native process in Test-PanelQtLive.
function Test-QtParent([string]$Image) {
    $start=[Diagnostics.ProcessStartInfo]::new($Image,'--panel')
    $start.UseShellExecute=$false
    $start.RedirectStandardInput=$true
    $start.CreateNoWindow=$true
    $start.WindowStyle='Hidden'
    $start.WorkingDirectory=[IO.Path]::GetDirectoryName($Image)
    # A missing pipe would also cause exit 3. Check that the child never opens it.
    $channel="CuaMux-$([guid]::NewGuid().ToString('N'))"
    $decoy=[IO.Pipes.NamedPipeServerStream]::new($channel+'-Data',[IO.Pipes.PipeDirection]::InOut,1,
        [IO.Pipes.PipeTransmissionMode]::Byte,([IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly))
    $wrong=$null
    try {
        $attempt=$decoy.WaitForConnectionAsync()
        $wrong=[Diagnostics.Process]::Start($start)
        $wrong.StandardInput.WriteLine("$channel $PID $([guid]::NewGuid().ToString('N')) $([guid]::NewGuid().ToString('N'))")
        $wrong.StandardInput.Close()
        Assert-Panel ($wrong.WaitForExit(6000) -and $wrong.ExitCode -eq 3) 'Wrong parent was not rejected'
        Assert-Panel (!$attempt.IsCompleted) 'Child attempted to use a pipe owned by an unrelated program'
    } finally {
        $decoy.Dispose()
        if ($wrong) { $wrong.Dispose() }
    }
}

function Get-QtPanel([int]$ProcessId) {
    $process=Get-Process -Id $ProcessId -ErrorAction Stop
    Assert-Panel ($process.Path -eq $panel -and $process.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId) 'Unexpected target'
    return $process
}

function Get-QtElements([int]$ProcessId) {
    $null=Get-QtPanel $ProcessId
    $filter=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$ProcessId)
    $windows=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$filter)
    foreach ($w in $windows) {
        $w.FindAll([System.Windows.Automation.TreeScope]::Descendants,$filter)
    }
}

function Find-QtControl([int]$ProcessId,[string]$Key,[string]$Name) {
    $until=[datetime]::UtcNow.AddSeconds(6)
    do {
        try {
            $tree=@(Get-QtElements $ProcessId)
            foreach ($n in $tree) {
                $id=$n.Current.AutomationId
                if (($id -ceq $Key -or $id.EndsWith('.'+$Key)) -and $n.Current.IsEnabled -and
                    (!$Name -or $n.Current.Name -ceq $Name)) { return $n }
            }
        } catch [System.Windows.Automation.ElementNotAvailableException] {}
        Start-Sleep -Milliseconds 100
    } while ([datetime]::UtcNow -lt $until)
    $ids=@($tree | ForEach-Object { $_.Current.AutomationId+'='+$_.Current.Name })
    throw "No available $Key ($Name) in isolated PID $ProcessId, controls $ids"
}

function Invoke-QtButton([int]$ProcessId,[ValidateSet('Nav.runtime','Nav.sessions','PauseAll','Emergency','Hide','RestartPanel','ExitPanel','CancelRecovery','SessionPause','SessionResume')][string]$Key) {
    $button=Find-QtControl $ProcessId $Key
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
