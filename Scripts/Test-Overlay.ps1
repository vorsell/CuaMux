# Included only by Test-Desktop.ps1, with two private input fixtures.
function Start-OverlayTarget {
    $program=Join-Path $bin 'CuaMux.ExecutorTests/release/CuaMux.ExecutorTests.exe'
    $spec=[Diagnostics.ProcessStartInfo]::new($program,'--input-fixture')
    $spec.UseShellExecute=$false
    $spec.CreateNoWindow=$true
    $spec.RedirectStandardInput=$true
    $spec.RedirectStandardOutput=$true
    $spec.WorkingDirectory=Split-Path $program
    $child=[Diagnostics.Process]::Start($spec)
    $targets.Add($child)
    $hwnd=Read-OverlayReply $child
    Assert-Check ($hwnd -gt 0 -and !$child.HasExited -and $child.MainModule.FileName -eq $program) 'Not the test target'
    return $child
}
function Read-OverlayReply($Child) {
    $read=$Child.StandardOutput.ReadLineAsync()
    Assert-Check ($read.Wait(4500) -and $null -ne $read.Result) 'Missing reply'
    [long]$read.Result
}
function Send-OverlayStep($Child,[string]$Command) {
    Assert-Check (!$Child.HasExited) 'Fixture exited'
    $Child.StandardInput.WriteLine($Command)
    Read-OverlayReply $Child
}
function Get-VisibleInk($Child) {
    # Wait for composition only. Never repeat the click or re-aim a lost marker.
    for ($i=0;$i -lt 12;$i++){
        $sample=Send-OverlayStep $Child 'ink'
        if ($sample -ge 0) { return $sample }
        Start-Sleep -Milliseconds 100
    }
    return $sample
}
function Connect-OverlayTarget($Child,[string]$ContextName) {
    $wins=@(& $cu windows -ProcessId $Child.Id)
    Assert-Check ($wins.Count -eq 1 -and $wins[0].details.pid -eq $Child.Id -and
        $wins[0].details.privilege -eq 'standard' -and !$Child.HasExited) 'Wrong process'
    $b=& $cu acquire $wins[0].id -Context $ContextName -ProcessId $Child.Id -ProbeMode off
    $contexts.Add($ContextName)
    $watch=Send-OverlayStep $Child 'observe'
    for($i=0;$i -lt 20;$i++){
        $initial=Send-OverlayStep $Child 'ink'
        if($initial -ge 0){break}
        Start-Sleep -Milliseconds 130
    }
    Assert-Check ($watch -eq 1 -and $initial -eq 0 -and $b.session) "$ContextName unavailable watch=$watch ink=$initial session=$([bool]$b.session)"
    return $b.session
}
function Test-OverlayClick($Child,[string]$ContextName,[int]$Count,[int]$Ink) {
    Assert-Check (!$Child.HasExited) 'Target closed'
    if($Mode -eq 'Overlay'){ $null=& $cu shot -Context $ContextName -Region 125,45,95,75 -MaxDimension 96 }
    try { $r=& $cu click -Context $ContextName -Space client -X 160 -Y 60 }
    catch {
        Start-Sleep -Milliseconds 330
        $actual=Send-OverlayStep $Child 'hits'
        Record-Check "$ContextName failure=$($_.Exception.Message) observedClicks=$actual"
        throw
    }
    Start-Sleep -Milliseconds 330
    $actual=Send-OverlayStep $Child 'hits'
    $shown=Get-VisibleInk $Child
    Record-Check "$ContextName dispatch=$($r.steps[-1].dispatch) clicks=$actual marker=$shown"
    Assert-Check ($actual -eq $Count -and $shown -eq $Ink) 'Target receipt or marker changed'
}

$targets=[Collections.Generic.List[Diagnostics.Process]]::new()
$contexts=[Collections.Generic.List[string]]::new()
try {
    $one=Start-OverlayTarget
    Assert-Check ((Send-OverlayStep $one 'left') -eq 1) 'No room on primary'
    $two=Start-OverlayTarget
    Assert-Check ((Send-OverlayStep $two 'right') -eq 1) 'No room on primary'
    Start-Sleep -Milliseconds 450
    $sidA=Connect-OverlayTarget $one 'overlay-a'
    $sidB=Connect-OverlayTarget $two 'overlay-b'
    Assert-Check ($sidA -ne $sidB) 'Expected different sessions'
    Test-OverlayClick $one 'overlay-a' 1 1
    Assert-Check ((Send-OverlayStep $two 'hits') -eq 0 -and (Send-OverlayStep $two 'ink') -eq 0) 'Wrong session'
    Test-OverlayClick $two 'overlay-b' 1 1
    $primaryDpi=Send-OverlayStep $two 'dpi'
    if((Send-OverlayStep $two 'away') -eq 1){
        Start-Sleep -Milliseconds 530
        $away=Send-OverlayStep $two 'dpi'
        $mark=Get-VisibleInk $two
        Record-Check "secondary dpi=$primaryDpi->$away marker=$mark"
        Assert-Check ($mark -eq 1) 'Did not follow to second display'
        Test-OverlayClick $two 'overlay-b' 2 1
        Assert-Check ((Send-OverlayStep $two 'home') -eq 1) 'Could not return'
        Start-Sleep -Milliseconds 530
        $back=Send-OverlayStep $two 'dpi'
        $mark=Get-VisibleInk $two
        Record-Check "primary dpi=$away->$back marker=$mark"
        Assert-Check ($back -eq $primaryDpi -and $mark -eq 1) 'Did not follow back'
    } else { Record-Check 'SKIP second display not available' }
    Assert-Check ((Send-OverlayStep $one 'off') -eq 0) 'Disable'
    Test-OverlayClick $one 'overlay-a' 2 0
    $null=& $cu release -Context overlay-a
    [void]$contexts.Remove('overlay-a')
    $one.StandardInput.Close()
    Assert-Check ($one.WaitForExit(5000) -and $one.ExitCode -eq 0 -and (Send-OverlayStep $two 'ink') -eq 1) 'Cross-target cleanup'
    $next=(Send-OverlayStep $two 'hits')+1
    Test-OverlayClick $two 'overlay-b' $next 1
    Record-Check 'PASS two real session routes with separate receiver-side test markers'
} finally {
    foreach($ctx in $contexts){try { $null=& $cu release -Context $ctx } catch {Write-Warning $_.Exception.Message}}
    $left=0
    foreach($child in $targets){
        if(!$child.HasExited){$child.StandardInput.Close()}
        if(!$child.WaitForExit(5000) -or $child.ExitCode -ne 0){$left++}
        $child.Dispose()
    }
    Assert-Check (!$left) 'Failed to exit or unexpected foreground activation'
}
