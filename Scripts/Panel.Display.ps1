# Compare only fixed background points belonging to the isolated panel. A PrintWindow
# capture would repaint the controls before we could inspect a stale screen region.
if (!$CheckDisplay -or $Library) { throw 'Use Test-Panel.ps1 -CheckDisplay or -CheckStartup or -CheckRail' }
function Initialize-PanelColors {
    Add-Type -AssemblyName System.Windows.Forms
    if (![bool]('PanelColors' -as [type])) {
        Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class PanelColors {
    [StructLayout(LayoutKind.Sequential)] struct Point {public int X,Y;}
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr window,IntPtr dc);
    [DllImport("gdi32")] static extern uint GetPixel(IntPtr dc,int x,int y);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr hwnd,uint flag);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr window,ref Point p);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr window,[Out]int[] rect);
    [DllImport("user32")] static extern bool RedrawWindow(IntPtr window,IntPtr rect,IntPtr region,uint flags);
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
    public static void RaiseTestWindow(IntPtr window) {
        if(!SetWindowPos(window,new IntPtr(-1),0,0,0,0,0x13)) throw new InvalidOperationException("Cannot raise test panel");
    }
    // Only sample the inner area of the raised fixture. Never retain desktop pixels.
    public static void WaitForFrame(IntPtr window,int left,int top,int width,int height) {
        if(DwmFlush()!=0) throw new InvalidOperationException("DWM unavailable");
        for(int j=0;j<3;j++) for(int i=0;i<3;i++) {
            Point p=new Point{X=left+(width-1)*i/2,Y=top+(height-1)*j/2};
            if(GetAncestor(WindowFromPoint(p),2)!=window)
                throw new InvalidOperationException("Test panel covered or off screen");
        }
    }
    public static int[] CountInk(IntPtr src,int stride,int height,byte[] pixels) {
        Marshal.Copy(src,pixels,0,checked(stride*height));
        int ink=0,card=0;
        for(int i=0;i<pixels.Length;i+=4) {
            if(pixels[i]<165 && pixels[i+1]<165 && pixels[i+2]<165) ink++;
            if(pixels[i]>250 && pixels[i+1]>250 && pixels[i+2]>250) card++;
        }
        return new[]{ink,card};
    }
    public static uint[] Sample(IntPtr window,int dpi,bool refresh) {
        if(refresh && !RedrawWindow(window,IntPtr.Zero,IntPtr.Zero,0x185))
            throw new InvalidOperationException("Redraw failed");
        DwmFlush();
        int[] r=new int[4];
        var p=new Point();
        if(!GetClientRect(window,r) || !ClientToScreen(window,ref p)) throw new InvalidOperationException();
        int U(int v)=>(int)Math.Round((double)v*dpi/96);
        var colors=new uint[18];
        var dc=GetDC(IntPtr.Zero);
        try {
            if(dc==IntPtr.Zero) throw new InvalidOperationException();
            int at=0;
            void Read(int x,int y) {
                Point s=new Point{X=p.X+x,Y=p.Y+y};
                if(GetAncestor(WindowFromPoint(s),2)!=window) throw new InvalidOperationException("Covered or off-screen sample "+at+" ("+s.X+","+s.Y+")");
                uint color=GetPixel(dc,s.X,s.Y);
                if(color==uint.MaxValue) throw new InvalidOperationException("Missing screen color");
                colors[at++]=color;
            }
            foreach(int x in new[]{40,151,341,550,725,919}) Read(U(x),U(75));
            foreach(int y in new[]{175,282,391,503}) {
                Read(U(167),U(y));
                Read(U(181),U(y));
                Read(r[2]-U(29),U(y));
            }
            return colors;
        } finally { if(dc!=IntPtr.Zero) ReleaseDC(IntPtr.Zero,dc); }
    }
}
"@
    }
}

function Test-LabDisplay {
    Assert-Panel ($initial.simulated -and !$Library) 'Simulation required'
    if ($CheckRail) {Test-PanelRail;return}
    function Test-Background([string]$Stage) {
        $p=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
        try {
            [PanelFixture]::Check($handle,$panelPid)
            $dpi=[PanelFixture]::Dpi($handle,$panelPid)
            $rc=[int[]]::new(4)
            Assert-Panel ([PanelFixture]::GetWindowRect($handle,$rc)) 'Missing panel bounds'
            $first=[PanelColors]::Sample($handle,$dpi,$false)
            if ($CheckStartup) { Start-Sleep -Milliseconds 1000 }
            else { Start-Sleep -Milliseconds 220 }
            $later=[PanelColors]::Sample($handle,$dpi,$false)
            $fresh=[PanelColors]::Sample($handle,$dpi,$true)
            $early=0; $late=0
            for($j=0;$j -lt $fresh.Length;$j++) {
                if($first[$j] -ne $fresh[$j]) {$early++}
                if($later[$j] -ne $fresh[$j]) {$late++}
            }
            $palette=($fresh|Sort-Object -Unique|ForEach-Object {$_.ToString('X6')}) -join '/'
            Write-Check "DISPLAY $Stage dpi=$dpi rect=$($rc -join ',') BGR=$palette changed=$early late=$late of $($fresh.Length)"
            if ($late) {$failures.Add($Stage)}
        } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($p)}
    }
    $failures=[Collections.Generic.List[string]]::new()
    if ($CheckStartup) {
        Assert-Panel (![Windows.Forms.SystemInformation]::HighContrast) 'Cold start uses the test light theme'
        $image=Join-Path $test 'Results/bin/CuaMux.Panel/release/CuaMux.Panel.exe'
        $valid=0
        for($trial=1;$trial -le 4;$trial++) {
            if($trial -gt 1) {
                $before=$session.instance
                $oldParent=$app.Parent
                Assert-Panel ($oldParent.Path -eq (Join-Path $test 'Results/bin/CuaMux.Client/release/CuaMux.Client.exe')) 'Wrong parent'
                $null=$oldParent.Handle
                $null=& $cu stop -Owner lab -Now
                Assert-Panel ($oldParent.WaitForExit(12000)) 'Old test instance not closed'
                $session=& $cu start -Owner lab -Reset -Gui window -Name 'Panel test'
                Assert-Panel ($session.simulated -and $session.instance -ne $before) 'Cold launch failed'
            } else { $session=$initial }
            $limit=[Environment]::TickCount64+14000
            do {
                $app=Get-Process -Name CuaMux.Panel -ErrorAction SilentlyContinue | Where-Object {$_.Path -eq $image} | Select-Object -First 1
                if ($app -and $app.MainWindowHandle -ne [IntPtr]::Zero) {break}
                Start-Sleep -Milliseconds 20
            } while ([Environment]::TickCount64 -lt $limit)
            Assert-Panel ($app -and $app.MainWindowHandle -ne [IntPtr]::Zero) 'No visible test panel'
            $handle=$app.MainWindowHandle
            $panelPid=$app.Id
            try {
                # No UIA navigation, changes in z-order or PrintWindow before sampling.
                Test-Background "cold-$trial"
                $valid++
            } catch {
                if ($_.Exception.Message -notlike '*Covered or off-screen sample*') { throw }
                Write-Check "SKIP cold-$trial sample not visible, no attempt to activate or repaint the panel"
            }
            $status=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -eq $panelPid}
            Assert-Panel ($status.instance -eq $session.instance -and $status.sessions -eq 0) 'Unexpected lab state'
            Start-Sleep -Milliseconds 800
        }
        Assert-Panel (!$failures.Count) "Paint mismatch on cold start: $($failures -join ', ')"
        Assert-Panel ($valid -gt 0) 'No unobstructed sample. Please clear the desktop over the launch area'
        Write-Check "PASS cold samples=$valid/4, no forced activation, resize or move"
        return
    }
    $p=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
    try {
        $primaryArea=[Windows.Forms.Screen]::PrimaryScreen.WorkingArea
        $screen=[Windows.Forms.Screen]::AllScreens | Where-Object {!$_.Primary} | Select-Object -First 1
        Assert-Panel ($null -ne $screen -and ![Windows.Forms.SystemInformation]::HighContrast) 'Two screens in normal contrast are required'
        $away=$screen.WorkingArea
    } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($p)}
    $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
    $panelPid=$ready.gui.pid
    $handle=Get-TestMain $panelPid
    [PanelFixture]::Check($handle,$panelPid)
    [PanelColors]::RaiseTestWindow($handle)
    Start-Sleep -Milliseconds 250
    Test-Background 'first-show'
    for($i=1;$i -le 3;$i++) {
        [PanelFixture]::MovePanel($handle,$panelPid,($away.Left+18),$away.Top)
        Start-Sleep -Milliseconds 250
        $scale=[PanelFixture]::Dpi($handle,$panelPid)/96.0
        $width=[Math]::Min(1160,[int][Math]::Floor(($away.Width-36)/$scale))
        $height=[Math]::Min(780,[int][Math]::Floor($away.Height/$scale))
        Assert-Panel ($width -ge 940 -and $height -ge 690) 'Not enough room for the test window'
        [PanelFixture]::Size($handle,$panelPid,$width,$height)
        Start-Sleep -Milliseconds 180
        Test-Background "secondary-$i"
        $toX=$primaryArea.Left+[int](($primaryArea.Width-$width)/2)
        $toY=$primaryArea.Top+[int](($primaryArea.Height-$height)/2)
        $steps=if($i -eq 1) {1} else {18}
        for($k=1;$k -le $steps;$k++){
            $x=$away.Left+18+[int](($toX-$away.Left-18)*$k/$steps)
            $y=$away.Top+[int](($toY-$away.Top)*$k/$steps)
            [PanelFixture]::MovePanel($handle,$panelPid,$x,$y)
            if ($k -lt $steps){Start-Sleep -Milliseconds 18}
        }
        Start-Sleep -Milliseconds 75
        Test-Background "primary-$i"
        if($i -eq 1){
            Invoke-TestControl $panelPid hide
            $null=Wait-Panel {!$args[0].gui.visible}
            $null=& $cu gui show -Owner lab
            $null=Wait-Panel {$args[0].gui.visible}
            Test-Background 'reshow'
        }
        if($i -eq 2){
            $null=& $cu gui restart -Owner lab
            $again=Wait-Panel {$args[0].gui.pid -ne $panelPid -and $args[0].gui.visible -and $args[0].gui.tray}
            $panelPid=$again.gui.pid
            $handle=Get-TestMain $panelPid
            [PanelFixture]::Check($handle,$panelPid)
            [PanelColors]::RaiseTestWindow($handle)
            Start-Sleep -Milliseconds 250
            Test-Background 'new-panel'
        }
    }
    Assert-Panel (!$failures.Count) "Persistent paint mismatch: $($failures -join ', ')"
    Write-Check 'PASS 18 visible background points stable after settling, initial display, reshow, new panel and three returns to primary'
}

# Probe transient paint during the Runtime page rail switch. No PrintWindow or global input.
function Test-PanelRail {
    $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
    $processId=$ready.gui.pid
    $main=Get-TestMain $processId
    Assert-Panel ($initial.simulated -and !$Library -and ![Windows.Forms.SystemInformation]::HighContrast) 'Expected the light simulated fixture'
    Invoke-TestControl $processId runtime
    $null=Get-TestControl $processId Services
    $old=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
    try {
        $work=[Windows.Forms.Screen]::FromHandle($main).WorkingArea
        $dpi=[PanelFixture]::Dpi($main,$processId)
        $scale=$dpi/96.0
        Assert-Panel ($work.Width -ge 1110*$scale -and $work.Height -ge 748*$scale) 'Need room for rail test'
        [PanelFixture]::MovePanel($main,$processId,($work.Left+4),($work.Top+4))
        [PanelFixture]::Size($main,$processId,1100,740)
        [PanelColors]::RaiseTestWindow($main)
        Start-Sleep -Milliseconds 450
        $r=[int[]]::new(4)
        Assert-Panel ([PanelFixture]::GetWindowRect($main,$r)) 'No panel bounds'
        $x=$r[0]+[int](182*$scale); $y=$r[1]+[int](90*$scale)
        $w=$r[2]-$x-[int](40*$scale); $h=$r[3]-$y-[int](56*$scale)
        $format=[Drawing.Imaging.PixelFormat]::Format32bppRgb
        $bitmap=[Drawing.Bitmap]::new($w,$h,$format)
        $rect=[Drawing.Rectangle]::new(0,0,$w,$h)
        $data=[byte[]]::new($w*$h*4)
        $log=[Collections.Generic.List[object]]::new()
        $path=Join-Path $test Rail.csv
        $weak=0
        try {
            for($step=1;$step -le 8;$step++) {
                $fold=$step%2 -eq 1
                $from=if($fold){'foldRail'}else{'expandRail'}
                $to=if($fold){'expandRail'}else{'foldRail'}
                $button=(Get-TestControl $processId $from).Current.NativeWindowHandle
                $watch=[Diagnostics.Stopwatch]::StartNew()
                for($frame=0;$frame -le 14;$frame++) {
                    [PanelColors]::WaitForFrame($main,$x,$y,$w,$h)
                    $g=[Drawing.Graphics]::FromImage($bitmap)
                    try {$g.CopyFromScreen($x,$y,0,0,$rect.Size)} finally {$g.Dispose()}
                    $bits=$bitmap.LockBits($rect,[Drawing.Imaging.ImageLockMode]::ReadOnly,$format)
                    try {$v=[PanelColors]::CountInk($bits.Scan0,$bits.Stride,$h,$data)} finally {$bitmap.UnlockBits($bits)}
                    $log.Add([pscustomobject]@{step=$step;action=$from;frame=$frame;ms=$watch.ElapsedMilliseconds;dark=$v[0];white=$v[1]})
                    if ($frame -eq 0) {
                        Assert-Panel ($v[0] -gt 500 -and $v[1] -gt $w*$h/3) 'Baseline too sparse'
                        [PanelFixture]::OpenQuestion($button,$processId)
                    }
                }
                $null=Get-TestControl $processId $to
                $slice=$log.GetRange($log.Count-15,15)
                $minInk=($slice | Measure-Object -Property dark -Minimum).Minimum
                $minWhite=($slice | Measure-Object -Property white -Minimum).Minimum
                $low=$minInk -lt 0.5*[Math]::Min($slice[0].dark,$slice[14].dark) -or $minWhite -lt 0.5*[Math]::Min($slice[0].white,$slice[14].white)
                if ($low){$weak++}
                Write-Check "RAIL $step $from ms=$($watch.ElapsedMilliseconds) ink(first/min/last)=$($slice[0].dark)/$minInk/$($slice[14].dark) white=$($slice[0].white)/$minWhite/$($slice[14].white) dip=$low"
                Assert-Panel ($slice[14].dark -gt 500 -and $slice[14].white -gt $w*$h/3) 'Sparse settled sample'
            }
        } finally {
            $bitmap.Dispose()
            $log | Export-Csv -LiteralPath $path
        }
        Write-Check "OBSERVED Runtime rail dpi=$dpi switches=8 samples=$($log.Count) under_half=$weak. Sampled frames only."
    } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($old)}
}
