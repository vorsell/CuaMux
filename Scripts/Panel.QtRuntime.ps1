# Helpers are scoped to the fresh simulated installation in Test-PanelQtLive.ps1.
function Get-QtAudit {
    Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -Filter '*.jsonl' -Recurse -File | Get-Content |
        ConvertFrom-Json | Where-Object { $_.Action -like 'Panel*' -and $_.Outcome -eq 'OK' } |
        ForEach-Object Action
}

function Test-QtNotice {
    $baseline=& $cu status -Owner lab
    Assert-Panel ($baseline.simulated -and !$baseline.gui.running -and $baseline.gui.mode -eq 'off') 'Panel already resident'
    $request=& $cu request -Kind management -Owner second
    Assert-Panel ($request.requestId -and $request.state -eq 'pending') 'Expected a simulated pending review'
    $shown=Wait-Panel {$args[0].gui.tray -and $args[0].gui.pending -eq 1 -and (Get-QtAudit) -contains 'PanelDelivered'} 30
    $child=Get-QtPanel $shown.gui.pid
    if ($WithdrawNotice) {
        Assert-Panel (!$shown.gui.visible -and $shown.gui.mode -eq 'off') 'Reminder took focus'
        $null=& $cu withdraw -Owner second -Id $request.requestId -Version $request.version
        $null=Wait-Panel {!$args[0].gui.running -and !$args[0].gui.pending}
        Assert-Panel ($child.WaitForExit(5000) -and 'PanelNotification' -notin (Get-QtAudit)) 'Stale reminder'
        Write-Check 'PASS withdrawal after delivery removes the temporary panel without activation'
        return
    }
    Write-Check "READY click the Windows CuaMux notification once, no approval required. PID=$($child.Id)"
    $opened=Wait-Panel {$args[0].gui.visible -and $args[0].gui.page -eq 'permissions'} 140
    $log=@(Get-QtAudit)
    Assert-Panel ($opened.gui.pid -eq $child.Id -and $opened.gui.pending -eq 1 -and $opened.gui.mode -eq 'window' -and
        $opened.instance -eq $baseline.instance -and @($log -eq 'PanelNotification').Count -eq 1 -and
        @($log -eq 'PanelDelivered').Count -eq 1 -and 'PanelShow' -notin $log -and 'PanelApprove' -notin $log) 'Missing or duplicate user click'
    $null=Find-QtControl $child.Id RequestList
    $null=& $cu withdraw -Owner second -Id $request.requestId -Version $request.version
    $null=Wait-Panel {!$args[0].gui.pending}
    Write-Check 'PASS Windows click from nonresident mode opens pending reviews exactly once, same child, no approval'
}

function Initialize-QtShellCheck {
    if ('QtShellCheck' -as [type]) {return}
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class QtShellCheck {
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    public static bool Maximized(int pid) { return IsZoomed(Window(pid)); }
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    static IntPtr Window(int pid,bool tray=false) {
        IntPtr h=IntPtr.Zero;
        while((h=FindWindowEx(IntPtr.Zero,h,null,tray?"CuaMux.Tray":"CuaMux · Qt"))!=IntPtr.Zero) {
            GetWindowThreadProcessId(h,out int owner);
            if(owner==pid) return h;
        }
        throw new InvalidOperationException("Missing staged window");
    }
    static void Send(int pid,IntPtr h,uint msg,int key=0,int data=0) {
        GetWindowThreadProcessId(h,out int owner);
        if(owner!=pid || !PostMessage(h,msg,(IntPtr)key,(IntPtr)data)) throw new InvalidOperationException("Target lost");
    }
    public static bool Minimized(int pid) {
        var main=Window(pid);
        return IsIconic(main) && IsWindowVisible(main);
    }
    [StructLayout(LayoutKind.Sequential)] struct Point {public int x,y;}
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd,ref Point p);
    public static void Pick(int pid,int x,int y) {
        var point=new Point{x=x,y=y};
        IntPtr h=WindowFromPoint(point);
        GetWindowThreadProcessId(h,out var owner);
        if (owner!=pid || h==Window(pid) || !IsWindowVisible(h) || !ScreenToClient(h,ref point))
            throw new InvalidOperationException("Qt popup is obscured or not open");
        // Only the staged combo popup is eligible. No cursor movement or desktop injection.
        int data=(point.y<<16)|(point.x&0xffff);
        Send(pid,h,0x200,0,data);
        Send(pid,h,0x201,1,data);
        Send(pid,h,0x202,0,data);
    }
    public static void Action(int pid,string name) {
        switch(name) {
            case "recreate":Send(pid,Window(pid,true),RegisterWindowMessage("TaskbarCreated"));break;
            case "open":Send(pid,Window(pid,true),0x8000+181,1,0x203);break;
            case "maximize":Send(pid,Window(pid),0x112,0xf030);break;
            case "restore":Send(pid,Window(pid),0x112,0xf120);break;
            case "minimize":Send(pid,Window(pid),0x112,0xf020);break;
            case "close":Send(pid,Window(pid),0x10);break;
            case "escape":
                const int key=0x1b;
                var h=Window(pid);
                Send(pid,h,0x100,key,1);
                Send(pid,h,0x101,key,unchecked((int)0xc0000001));
                break;
            default:throw new ArgumentException();
        }
    }
}
'@
}

function Invoke-QtShell([ValidateSet('open','recreate','maximize','restore','minimize','close','escape')][string]$Name) {
    $null=Get-QtPanel $ProcessId
    [QtShellCheck]::Action($ProcessId,$Name)
    Start-Sleep -Milliseconds 250
}
function Invoke-RuntimeControl([ValidateSet('Nav.runtime','Nav.sessions','Nav.settings','ToggleRail','Shutdown','RestartManager',
    'Standby','Wake','CancelPlan','Release','ConfirmAction','CancelAction')][string]$Key) {
    $button=Find-QtControl $ProcessId $Key
    if ($Key -eq 'ConfirmAction') {
        Assert-Panel ($ready.simulated -and $button.Current.Name -ceq '释放会话') 'Only allow simulated binding release'
    }
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 140
}

function Test-QtRuntime([int]$ProcessId) {
    Assert-Panel ($ready.simulated -and !$ready.brokerOnline -and !$ready.emergencyStop.hookReady -and
        $ready.instance -eq $initial.instance -and $ready.sessions -eq 2) 'Expected a private test instance'
    Initialize-QtShellCheck
    Invoke-QtShell maximize
    Assert-Panel ([QtShellCheck]::Maximized($ProcessId)) 'Maximize was ignored'
    Invoke-QtShell restore
    Assert-Panel (![QtShellCheck]::Maximized($ProcessId) -and ![QtShellCheck]::Minimized($ProcessId)) 'Did not restore'
    $expanded=(Find-QtControl $ProcessId Nav.sessions).Current.BoundingRectangle.Width
    Invoke-RuntimeControl ToggleRail
    $slim=(Find-QtControl $ProcessId Nav.sessions).Current.BoundingRectangle.Width
    Invoke-RuntimeControl ToggleRail
    Assert-Panel ($slim -gt 0 -and $slim -lt $expanded -and (Find-QtControl $ProcessId Nav.sessions).Current.BoundingRectangle.Width -eq $expanded) 'Navigation did not collapse and restore'
    Write-Check 'PASS native maximize and restore, navigation collapses and restores'
    Invoke-QtShell minimize
    $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'window'}
    Assert-Panel ([QtShellCheck]::Minimized($ProcessId)) 'Minimize hid the main window'
    $null=& $cu gui show -Owner lab
    $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -eq $ProcessId}
    Invoke-QtShell close
    $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'tray'}
    Invoke-QtShell recreate
    $null=Wait-Panel {$args[0].gui.tray -and $args[0].gui.pid -eq $ProcessId}
    Invoke-QtShell open
    $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -eq $ProcessId}
    Invoke-QtShell escape
    $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'tray'}
    Invoke-QtShell open
    $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
    Write-Check 'PASS native taskbar minimize, explicit restore, close, targeted TaskbarCreated, tray callback and Esc'
    $null=Find-QtControl $ProcessId StopHotkey
    Invoke-RuntimeControl Nav.runtime
    $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
    $field=Find-QtControl $ProcessId PlanSeconds
    $box=$field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    Assert-Panel ($box.Current.Value -eq '0' -and !$field.Current.IsOffscreen) 'Unexpected shutdown field'
    $box.SetValue('420')
    Invoke-RuntimeControl Shutdown
    $null=Wait-Panel {$args[0].shutdownAt}
    Invoke-RuntimeControl CancelPlan
    $null=Wait-Panel {!$args[0].shutdownAt}
    $tab=Get-QtElements $ProcessId | Where-Object {$_.Current.Name -ceq '连续空闲'} | Select-Object -First 1
    $pattern=$null
    if ($tab.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)) { $pattern.Invoke() }
    else { $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
    Start-Sleep -Milliseconds 180
    Invoke-RuntimeControl Shutdown
    $null=Wait-Panel {$args[0].idlePlan -eq 420}
    Invoke-RuntimeControl CancelPlan
    $null=Wait-Panel {!$args[0].idlePlan}
    $box.SetValue('0')
    Invoke-RuntimeControl Shutdown
    Invoke-RuntimeControl CancelAction
    $box.SetValue('420')
    Invoke-RuntimeControl RestartManager
    Invoke-RuntimeControl CancelAction
    $check=& $cu status -Owner lab
    Assert-Panel ($check.instance -eq $ready.instance -and $check.sessions -eq 2 -and !$check.shutdownAt -and !$check.idlePlan) 'Cancel mutated runtime'
    Write-Check 'PASS 420s countdown, idle and both cancellations, shutdown and restart confirmations cancelled'
    Invoke-RuntimeControl Nav.sessions
    foreach ($name in 'notes','main') {
        $cell=Find-QtControl $ProcessId SessionList $name
        $cell.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Invoke-RuntimeControl Release
        if ($name -eq 'notes') {
            Invoke-RuntimeControl CancelAction
            Assert-Panel ((& $cu status -Owner lab).sessions -eq 2) 'Cancelled release went through'
            Invoke-RuntimeControl Release
        }
        Invoke-RuntimeControl ConfirmAction
        $remaining=[int]($name -eq 'notes')
        $null=Wait-Panel {$args[0].sessions -eq $remaining}
    }
    Invoke-RuntimeControl Nav.runtime
    if (!(& $cu status -Owner lab).executorReady) {
        Invoke-RuntimeControl Wake
        $null=Wait-Panel {$args[0].executorReady}
    }
    Invoke-RuntimeControl Standby
    $null=Wait-Panel {!$args[0].executorReady}
    Invoke-RuntimeControl Wake
    $null=Wait-Panel {$args[0].executorReady}
    $field=Find-QtControl $ProcessId PlanSeconds
    Assert-Panel (!$field.Current.HasKeyboardFocus) 'Service action focused shutdown field'
    Write-Check 'PASS cancelled release, two stable binding removals, standby and wake without focusing input'
    $preferences=Join-Path $test 'Config/Manager.local.json'
    $before=[IO.File]::ReadAllText($preferences)
    foreach ($key in 'Theme','Language') {
        $target=if ($key -eq 'Theme') {'深色'} else {'English'}
        $field=Find-QtControl $ProcessId $key
        $select=$null
        if ($field.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$select)) { $select.Expand() }
        else { $field.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        Start-Sleep -Milliseconds 320
        $item=Get-QtElements $ProcessId | Where-Object {$_.Current.Name -ceq $target -and !$_.Current.IsOffscreen} | Select-Object -First 1
        if (!$item -or $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) {throw "Missing $target in $key"}
        $rect=$item.Current.BoundingRectangle
        [QtShellCheck]::Pick($ProcessId,($rect.Left+$rect.Width/2),($rect.Top+$rect.Height/2))
        Start-Sleep -Milliseconds 400
        $prefs=(& $cu status -Owner lab).gui
        Write-Check "Preference $key, Manager reports $($prefs.theme)/$($prefs.language)"
    }
    $null=Wait-Panel {$args[0].gui.language -eq 'en' -and $args[0].gui.theme -eq 'dark'}
    Assert-Panel ($before -ceq [IO.File]::ReadAllText($preferences)) 'Runtime preferences persisted'
    $log=@(Get-QtAudit)
    foreach ($action in 'Show','Hide','Release','Standby','Wake','Plan','Idle','CancelPlan','Preferences') {
        Assert-Panel ($log -contains "Panel$action") "Missing $action audit"
    }
    Assert-Panel (@($log -eq 'PanelRelease').Count -eq 2 -and @($log -eq 'PanelCancelPlan').Count -eq 2 -and
        !$log.Contains('PanelRestartManager') -and !$log.Contains('PanelShutdown')) 'Unexpected management actions'
    Write-Check 'PASS temporary language and theme, Manager state and action audit'
}
