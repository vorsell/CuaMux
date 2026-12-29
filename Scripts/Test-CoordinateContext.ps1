# Included by Test-Desktop.ps1. Each first action gets a new process, window and session.
$exe=Join-Path $bin 'CuaMux.ExecutorTests/release/CuaMux.ExecutorTests.exe'
$misses=0
foreach($prepare in 'none','tree','shot'){
    foreach($operation in 'click','doubleClick','drag'){
        $id=[guid]::NewGuid().ToString('N')
        $evidence=Join-Path (Split-Path $exe) "$id.json"
        $fixture=Start-Process -FilePath $exe -ArgumentList @('--fixture',$id) -WorkingDirectory (Split-Path $exe) -WindowStyle Hidden -PassThru
        $bound=$false
        try {
            for($i=0;$i -lt 80 -and !(Test-Path -LiteralPath $evidence);$i++){Start-Sleep -Milliseconds 100}
            Assert-Check ((Test-Path -LiteralPath $evidence) -and !$fixture.HasExited -and $fixture.MainModule.FileName -eq $exe) 'Missing private fixture'
            $b=& $cu acquire "CuaMux-Check-$id" -ProcessId $fixture.Id -Context $id -ProbeMode off
            $bound=$true
            Assert-Check ($b.details.pid -eq $fixture.Id -and $b.details.privilege -eq 'standard' -and !$b.details.focused) 'Unexpected target'
            if($prepare -eq 'tree'){
                $tree=& $cu tree -Context $id
                Assert-Check ($tree.tree.total -gt 0) 'No tree'
            } elseif($prepare -eq 'shot'){
                $shot=& $cu shot -Context $id -Region 85,220,85,60 -MaxDimension 64
                Assert-Check ($shot.frame.id -and $shot.base64) 'No screenshot'
            }
            $before=Read-Counts
            Assert-Check (!$fixture.HasExited -and !$before.press -and !$before.release -and !$before.activations) 'Non-idle fixture'
            $point=@{Context=$id;Space='client';X=110;Y=245}
            if($operation -eq 'drag'){$point+=@{ToX=340;ToY=245;DurationMs=450}}
            $code=$reason=$null
            try { $dispatch=(& $cu $operation @point).steps[-1].dispatch }
            catch {
                $code=$_.Exception.Message
                $detail=$_.Exception.Data['detail']
                if(!$detail.steps){throw}
                $step=$detail.steps[-1]
                $dispatch=$step.dispatch
                $reason=$step.screenshotReason
            }
            $seen=Read-Counts
            Assert-Check (!$seen.activations -and $seen.press -eq $seen.release) 'Unexpected activation or missing release'
            $expected=if($operation -eq 'doubleClick'){2}else{1}
            $ok=$dispatch -eq 'sent' -and $seen.press -eq $expected -and
                $seen.hitX -eq ($seen.x+110) -and $seen.hitY -eq ($seen.y+245) -and
                ($operation -ne 'doubleClick' -or $seen.Doubles -eq 1) -and
                ($operation -ne 'drag' -or $seen.move -gt 0)
            # Keep the native-coordinate goal separate from testing the current SDK's refusal.
            if($Mode -eq 'CoordinateRefusal' -and $prepare -ne 'shot'){
                $expectedReason=if($prepare -eq 'none'){'windowNeverRead'}else{'noScreenshot'}
                $ok=$code -ceq 'ScreenshotContextMissing' -and $reason -ceq $expectedReason -and
                    $dispatch -ceq 'notSent' -and $step.status -ceq 'failed' -and $seen.press -eq 0 -and $seen.move -eq 0
            }
            Record-Check "before=$prepare operation=$operation code=$code reason=$reason dispatch=$dispatch down=$($seen.press) up=$($seen.release) doubles=$($seen.Doubles) moves=$($seen.move) matched=$ok"
            if(!$ok){$misses++}
        } finally {
            try { if($bound){ $null=& $cu release -Context $id } }
            finally {
                if(!$fixture.HasExited -and $fixture.MainModule.FileName -eq $exe){[void]$fixture.CloseMainWindow()}
                Assert-Check ($fixture.WaitForExit(5000)) 'Fixture still active'
                $fixture.Dispose()
                $fixture=$null
            }
        }
    }
}
Assert-Check (!$misses) "Unexpected first coordinate result in $misses of 9 independent cases"
