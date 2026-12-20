# Run explicitly from an ordinary Windows PowerShell 7 session.
# Default: real panel + shell with synthetic sessions. -Library: physical stop/recovery test.
[CmdletBinding()]
param([string]$Library,[switch]$Save,[switch]$CheckBroker,[switch]$Notice,[switch]$Preview)
$ErrorActionPreference='Stop'
if ($Preview -and ($Library -or $Notice -or $CheckBroker)) { throw 'Preview only accepts synthetic sessions without notifications' }
if ($CheckBroker -and !$Library) { throw 'Supply the verified Driver for an interactive Broker check' }
if ($Library -and ($Notice -or $Save)) { throw 'Images and test reminders are restricted to synthetic data' }
$root=Split-Path -Parent $PSScriptRoot
$test=Join-Path $root ('Results/DesktopTests/'+[guid]::NewGuid().ToString('N'))
foreach ($dir in 'Config','Scripts') {[void][IO.Directory]::CreateDirectory((Join-Path $test $dir))}
$report=Join-Path $test Report.txt
function Write-Check([string]$msg) {
    Add-Content -LiteralPath $report -Value $msg
    Write-Host $msg
}
function Assert-Panel([bool]$ok,[string]$reason) {if (!$ok) {throw $reason}}
$apps=@('CuaMux.Client','CuaMux.Panel')
if ($Library) {
    $apps+='CuaMux.Executor','CuaMux.Broker'
    if (!(Test-Path -LiteralPath $Library -PathType Leaf)) { throw 'Driver missing' }
} else { $apps+='CuaMux.MockExecutor' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Cu.psm1') -Destination (Join-Path $test 'Scripts')
foreach ($app in $apps) {
    $sub="Results/bin/$app/release"
    $dest=Join-Path $test $sub
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.dll','.json','.exe' |
        Copy-Item -Destination $dest
}
$settings=@{gui=@{startup='off';theme='light'};idleSeconds=300;requests=@{management='dialog'}
    sounds=@{enabled=$false}
    approvalNotification=@{sound=$false;windows=$Notice.IsPresent}
    emergencyStop=@{enabled=[bool]$Library;hotkey='Ctrl+F10';consume=$true;followElevation=$true}}
if ($Library) {$settings.desktop=@{library=$Library;probeMode='off'}}
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 6))
$module=Import-Module (Join-Path $test 'Scripts/Cu.psm1') -PassThru -Scope Local
$cu=$module.ExportedFunctions['cu']
function Wait-Panel([scriptblock]$Ready,[int]$Seconds=16) {
    $end=[datetime]::UtcNow.AddSeconds($Seconds)
    do {
        $state=& $cu status -Owner lab
        $g=$state.gui
        if ($g.exhausted) { throw "Unrecoverable panel failure $($g.error)" }
        if (& $Ready $state) { return $state }
        Start-Sleep -Milliseconds 160
    } while ([datetime]::UtcNow -lt $end)
    throw "Timeout waiting for $Ready, mode=$($g.mode) running=$($g.running) visible=$($g.visible) page=$($g.page) tray=$($g.tray)"
}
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
function Test-PanelSettings([int]$ProcessId) {
    Assert-Panel (!$Library -and !$Preview -and !$Notice) 'Settings tests need the synthetic fixture'
    $local=Join-Path $test 'Config/Manager.local.json'
    $original=Get-Content -LiteralPath $local -Raw
    Invoke-TestControl $ProcessId settings
    $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
    Save-TestFrame $ProcessId Settings
    $manager=Get-Editor $ProcessId idleSeconds
    Assert-Panel ($manager.Current.Value -eq '300') 'The initially saved value was lost'
    $editorHwnd=(Get-TestControl $ProcessId setting.idleSeconds).Current.NativeWindowHandle
    $manager.SetValue('330')
    Invoke-TestControl $ProcessId group.general
    $first=(Get-TestControl $ProcessId setting.gui.language).Current.NativeWindowHandle
    Assert-Panel ([PanelFixture]::IsWindowVisible($first) -and [PanelFixture]::IsWindowVisible($editorHwnd)) 'Multiple groups not visible'
    Invoke-TestControl $ProcessId group.general
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($first)}
    Invoke-TestControl $ProcessId group.general
    Assert-Panel ((Get-TestControl $ProcessId setting.gui.language).Current.NativeWindowHandle -eq $first) 'Recreated group on expansion'
    Invoke-TestControl $ProcessId group.general
    Assert-Panel ((Get-TestControl $ProcessId setting.idleSeconds).Current.NativeWindowHandle -eq $editorHwnd -and
        $manager.Current.Value -eq '330') 'Adjacent editor or draft replaced'
    Write-Check 'PASS independent groups, stable editor handles and draft on disclosure'
    $manager.SetValue('0')
    Assert-Panel (!(Get-TestControl $ProcessId applySettings).Current.IsEnabled) 'Invalid lifetime accepted'
    $manager.SetValue('405')
    Invoke-TestControl $ProcessId applySettings
    $null=Wait-Panel {$args[0].idleSeconds -eq 405}
    Assert-Panel ((Get-Content -LiteralPath $local -Raw) -ceq $original) 'Apply touched the file'
    (Get-Editor $ProcessId idleSeconds).SetValue('345')
    Invoke-TestControl $ProcessId saveSettings
    $saved=Wait-Panel {(Get-Content -LiteralPath $local -Raw|ConvertFrom-Json).idleSeconds -eq 345}
    Assert-Panel ($saved.idleSeconds -eq 405) 'Save changed this run'
    Invoke-TestControl $ProcessId moreSettings
    $help=(Get-TestControl $ProcessId SettingsHelp).Current.NativeWindowHandle
    Save-TestFrame $ProcessId SettingsHelp
    [PanelFixture]::ClickLabel($help,$ProcessId)
    $null=Wait-Panel {$args[0].gui.visible}
    Assert-Panel ([PanelFixture]::IsWindowVisible($help)) 'Inside click closed help'
    [PanelFixture]::ClickLabel((Get-TestControl $ProcessId SettingsSummary).Current.NativeWindowHandle,$ProcessId)
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($help)}
    Invoke-TestControl $ProcessId moreSettings
    $null=Wait-Panel {[PanelFixture]::IsWindowVisible($help)}
    Invoke-TestControl $ProcessId moreSettings
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($help)}
    Invoke-TestControl $ProcessId moreSettings
    $null=Wait-Panel {[PanelFixture]::IsWindowVisible($help)}
    $frame=Get-TestMain $ProcessId
    [PanelFixture]::Dismiss($frame,$ProcessId,$true)
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($help) -and $args[0].gui.visible}
    Invoke-TestControl $ProcessId moreSettings
    $null=Wait-Panel {[PanelFixture]::IsWindowVisible($help)}
    [PanelFixture]::Minimize($frame,$ProcessId,$true)
    $null=Wait-Panel {[PanelFixture]::IsIconic($frame)}
    $null=& $cu gui show -Owner lab
    $null=Wait-Panel {$args[0].gui.visible -and ![PanelFixture]::IsIconic($frame)}
    Assert-Panel (![PanelFixture]::IsWindowVisible($help)) 'Help stayed open on deactivation'
    Write-Check 'PASS help inside and outside clicks, second info click, Escape, minimize and reactivate'
    Invoke-TestControl $ProcessId 'reset.services'
    Assert-Panel ((Get-Editor $ProcessId idleSeconds).Current.Value -eq '60') 'Reset did not restore default'
    Invoke-TestControl $ProcessId saveSettings
    $null=Wait-Panel {$null -eq (Get-Content -LiteralPath $local -Raw|ConvertFrom-Json).idleSeconds}
    Invoke-TestControl $ProcessId applySettings
    $null=Wait-Panel {$args[0].idleSeconds -eq 60}
    (Get-Editor $ProcessId idleSeconds).SetValue('300')
    Invoke-TestControl $ProcessId applySettings
    $null=Wait-Panel {$args[0].idleSeconds -eq 300}
    Invoke-TestControl $ProcessId saveSettings
    $null=Wait-Panel {(Get-Content -LiteralPath $local -Raw|ConvertFrom-Json).idleSeconds -eq 300}
    Write-Check 'PASS runtime apply, sparse save, reset and help on isolated settings'
    Invoke-TestControl $ProcessId 'group.stop'
    Save-TestFrame $ProcessId Hotkey
    Assert-Panel ((Get-TestControl $ProcessId ActiveHotkey).Current.Name -match 'Ctrl\+F10') 'Current shortcut missing'
    $keyFile=Get-Content -LiteralPath $local -Raw
    $key=Get-Editor $ProcessId 'emergencyStop.hotkey'
    $key.SetValue('F12')
    Assert-Panel (!(Get-TestControl $ProcessId saveSettings).Current.IsEnabled) 'Reserved key accepted'
    $button=Get-TestControl $ProcessId recordHotkey
    # UIA Invoke doesn't transfer focus like a physical click. Establish it explicitly
    # before entering the focus-only sampler, even after the minimize/restore check.
    $button.SetFocus()
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null=Wait-Panel {!(Get-TestControl $ProcessId 'setting.emergencyStop.hotkey').Current.IsEnabled}
    [PanelFixture]::SampleF8($button.Current.NativeWindowHandle,$ProcessId)
    $null=Wait-Panel {$key.Current.Value -eq 'F8'}
    Assert-Panel ((Get-TestControl $ProcessId saveSettings).Current.IsEnabled -and
        (Get-TestControl $ProcessId applySettings).Current.IsEnabled) 'Hotkey must be live'
    Assert-Panel ((Get-TestControl $ProcessId ActiveHotkey).Current.Name -eq 'Ctrl+F10') 'Recording changed the active key'
    Invoke-TestControl $ProcessId applySettings
    $null=Wait-Panel {(Get-TestControl $ProcessId ActiveHotkey).Current.Name -eq 'F8'}
    Assert-Panel ((Get-Content -LiteralPath $local -Raw) -ceq $keyFile) 'Apply wrote the key to disk'
    $null=Wait-Panel {(Get-TestControl $ProcessId 'setting.emergencyStop.hotkey').Current.IsEnabled -and (Get-Editor $ProcessId 'emergencyStop.hotkey').Current.Value -eq 'F8'}
    (Get-Editor $ProcessId 'emergencyStop.hotkey').SetValue('Ctrl+F10')
    Invoke-TestControl $ProcessId applySettings
    $null=Wait-Panel {(Get-TestControl $ProcessId ActiveHotkey).Current.Name -eq 'Ctrl+F10'}
    Invoke-TestControl $ProcessId refreshSettings
    $null=Wait-Panel {(Get-Editor $ProcessId 'emergencyStop.hotkey').Current.Value -eq 'Ctrl+F10'}
    Write-Check 'PASS shortcut header, typed validation, focused F8 capture and reload'
    foreach ($group in 'management','sessions','general','tree','results','feedback','advanced','elevation','storage') {
        Invoke-TestControl $ProcessId "group.$group"
        if ($group -eq 'feedback') {
            $row=@('notification','emergencyStop','resume','warning') | ForEach-Object {
                (Get-TestControl $ProcessId "preview.$_").Current.BoundingRectangle
            }
            Assert-Panel (($row.Top | Select-Object -Unique).Count -eq 1 -and $row[3].Left -gt $row[2].Right) 'Missing single preview row'
            Save-TestFrame $ProcessId SoundPreviews
        }
        if ($group -in 'elevation','storage') {Save-TestFrame $ProcessId $group}
    }
    $storage=(Get-TestControl $ProcessId group.storage).Current
    $bounds=(Get-TestControl $ProcessId SettingsGroups).Current.BoundingRectangle
    Assert-Panel ($storage.BoundingRectangle.Top -ge $bounds.Top -and $storage.BoundingRectangle.Bottom -le $bounds.Bottom) 'Storage did not scroll into view'
    Assert-Panel (!(Get-TestControl $ProcessId setting.logsDirectory).Current.IsOffscreen) 'Storage editor is inaccessible'
    # Check discovery from the root with every group expanded, including siblings after the settings page.
    $form=[System.Windows.Automation.AutomationElement]::FromHandle((Get-TestMain $ProcessId))
    $all=$form.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
    $ids=@($all | ForEach-Object {$_.Current.AutomationId})
    $groups=@($ids -like 'group.*').Count
    $fields=@($ids -like 'title.*').Count
    Write-Check "UIA nodes=$($all.Count) groups=$groups fields=$fields"
    Assert-Panel ($groups -eq 11 -and $fields -eq 77 -and $ids -contains 'ActiveHotkey' -and $ids -contains 'saveSettings') 'Incomplete settings tree'
    Write-Check 'PASS all settings sections open together, storage in view and header still reachable'
}
function Save-TestFrame([int]$ProcessId,[string]$Label,[IntPtr]$Window=0) {
    if (!$Save) {return}
    Start-Sleep -Milliseconds 400
    $rect=[int[]]::new(4)
    $handle=if ($Window -ne [IntPtr]::Zero) {$null=Get-TestPanel $ProcessId; $Window} else {Get-TestMain $ProcessId}
    [PanelFixture]::Check($handle,$ProcessId)
    $previous=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
    try {
        Assert-Panel ([PanelFixture]::GetWindowRect($handle,$rect)) 'No panel bounds'
        $image=[Drawing.Bitmap]::new($rect[2]-$rect[0],$rect[3]-$rect[1])
        try {
            $graphics=[Drawing.Graphics]::FromImage($image)
            try {
                $dc=$graphics.GetHdc()
                try {Assert-Panel ([PanelFixture]::PrintWindow($handle,$dc,2)) 'No panel frame'}
                finally {$graphics.ReleaseHdc($dc)}
            } finally {$graphics.Dispose()}
            $image.Save((Join-Path $test "$Label.png"),[Drawing.Imaging.ImageFormat]::Png)
        } finally {$image.Dispose()}
    } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($previous)}
}
function Initialize-PanelFixture {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing.Common
    if ('PanelFixture' -as [type]) {return}
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PanelFixture {
    [DllImport("user32")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr kind);
    [DllImport("user32")] public static extern bool GetWindowRect(IntPtr hwnd,[Out]int[] rect);
    [DllImport("user32")] public static extern bool PrintWindow(IntPtr hwnd,IntPtr hdc,int flags);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32")] static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32")] static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p,IntPtr next,string cls,string title);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int RegisterWindowMessage(string text);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
    [DllImport("user32")] static extern IntPtr SendMessageTimeout(IntPtr h,int msg,IntPtr wp,IntPtr lp,int flags,int ms,out IntPtr result);
    [DllImport("user32")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32")] public static extern bool IsZoomed(IntPtr h);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int width,int height,int flags);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
    public static void Size(IntPtr h,int pid,int width,int height) {
        Check(h,pid);
        var previous=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            int dpi=(int)GetDpiForWindow(h);
            if(dpi<=0 || !SetWindowPos(h,IntPtr.Zero,0,0,width*dpi/96,height*dpi/96,0x16))
                throw new InvalidOperationException("Cannot resize test frame");
        } finally { SetThreadDpiAwarenessContext(previous); }
    }
    [DllImport("user32")] static extern bool ScreenToClient(IntPtr h,ref Point pt);
    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X,Y; public IntPtr Packed => (IntPtr)((X&65535)|(Y<<16)); }
    static Point Center(IntPtr item,int pid) {
        Check(item,pid);
        var rect=new int[4];
        if(!GetWindowRect(item,rect)) throw new InvalidOperationException("Missing caption target");
        return new Point{X=(rect[0]+rect[2])/2,Y=(rect[1]+rect[3])/2};
    }
    public static int Hit(IntPtr frame,IntPtr item,int pid) {
        Check(frame,pid);
        IntPtr previous=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            var point=Center(item,pid);
            if(SendMessageTimeout(frame,0x84,IntPtr.Zero,point.Packed,2,2000,out var result)==IntPtr.Zero)
                throw new TimeoutException();
            return (int)result;
        } finally { SetThreadDpiAwarenessContext(previous); }
    }
    // UIA Invoke bypasses WM_NCLBUTTONDOWN. Only address this fixture's own frame.
    public static void PressMax(IntPtr frame,IntPtr item,int pid,bool releaseOutside) {
        if(Hit(frame,item,pid)!=9) throw new InvalidOperationException("No HTMAXBUTTON");
        IntPtr previous=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            var point=Center(item,pid);
            var client=point;
            if(!ScreenToClient(frame,ref client)) throw new InvalidOperationException("No client origin");
            if(releaseOutside) client.X=10;
            Send(frame,pid,0xa0,(IntPtr)9,point.Packed);
            Send(frame,pid,0xa1,(IntPtr)9,point.Packed);
            Send(frame,pid,0x200,(IntPtr)1,client.Packed);
            Send(frame,pid,0x202,IntPtr.Zero,client.Packed);
            Send(frame,pid,0x2a2,IntPtr.Zero,IntPtr.Zero);
        } finally { SetThreadDpiAwarenessContext(previous); }
    }
    public static void ClickLabel(IntPtr h,int pid) {
        Check(h,pid);
        if(!PostMessage(h,0x201,(IntPtr)1,(IntPtr)0x50005) || !PostMessage(h,0x202,IntPtr.Zero,(IntPtr)0x50005))
            throw new InvalidOperationException("Failed to post label click");
    }
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("user32")] static extern bool GetComboBoxInfo(IntPtr h,ref ComboInfo info);
    [StructLayout(LayoutKind.Sequential)]
    struct ComboInfo {
        public int size;
        public int itemLeft,itemTop,itemRight,itemBottom,buttonLeft,buttonTop,buttonRight,buttonBottom;
        public int state;
        public IntPtr combo,edit,list;
    }
    public static void Check(IntPtr h,int pid) {
        if (h==IntPtr.Zero || GetWindowThreadProcessId(h,out int owner)==0 || owner!=pid)
            throw new InvalidOperationException("Unexpected panel handle");
    }
    static void Send(IntPtr h,int pid,int msg,IntPtr w,IntPtr l) {
        Check(h,pid);
        if (SendMessageTimeout(h,msg,w,l,2,2000,out _)==IntPtr.Zero) throw new TimeoutException();
    }
    public static void Minimize(IntPtr h,int pid,bool minimize) {
        Send(h,pid,0x112,(IntPtr)(minimize?0xf020:0xf120),IntPtr.Zero);
    }
    public static IntPtr DropDown(IntPtr h,int pid,bool show) {
        Send(h,pid,0x14f,show?(IntPtr)1:IntPtr.Zero,IntPtr.Zero);
        if (!show) return IntPtr.Zero;
        var info=new ComboInfo{size=Marshal.SizeOf<ComboInfo>()};
        if(!GetComboBoxInfo(h,ref info)) throw new InvalidOperationException("No list");
        Check(info.list,pid);
        return info.list;
    }
    public static void Hover(IntPtr list,int row,int pid) {
        Check(list,pid);
        if(SendMessageTimeout(list,0x1a1,IntPtr.Zero,IntPtr.Zero,2,2000,out var height)==IntPtr.Zero || height.ToInt32()<1)
            throw new InvalidOperationException("Cannot measure list item");
        int y=height.ToInt32()*(2*row+1)/2;
        Send(list,pid,0x200,IntPtr.Zero,(IntPtr)((y<<16)|10)); // WM_MOUSEMOVE, test list only
    }
    public static void OpenQuestion(IntPtr button,int pid) {
        Check(button,pid);
        if(!PostMessage(button,0xf5,IntPtr.Zero,IntPtr.Zero)) throw new InvalidOperationException();
    }
    public static void Dismiss(IntPtr window,int pid,bool escape) {
        Check(window,pid);
        // The caption X sends SC_CLOSE. A bare WM_CLOSE represents external shutdown in WinForms.
        if(!PostMessage(window,escape?0x100:0x112,escape?(IntPtr)27:(IntPtr)0xf060,IntPtr.Zero))
            throw new InvalidOperationException();
    }
    public static void SampleF8(IntPtr h,int pid) {
        Check(h,pid);
        // Only the fixture's focused button. Never inject a global key.
        if(!PostMessage(h,0x100,(IntPtr)0x77,(IntPtr)1) ||
           !PostMessage(h,0x101,(IntPtr)0x77,IntPtr.Zero)) throw new InvalidOperationException();
    }
    public static void Select(IntPtr h,int i,int pid) {
        Send(h,pid,0x14e,(IntPtr)i,IntPtr.Zero);
        Send(GetParent(h),pid,0x111,(IntPtr)((9<<16)|(GetDlgCtrlID(h)&65535)),h);
    }
    // MainWindowHandle can temporarily point to a tool tip instead of the form.
    public static IntPtr MainFrame(int pid) {
        IntPtr h=IntPtr.Zero;
        while((h=FindWindowEx(IntPtr.Zero,h,null,"CuaMux"))!=IntPtr.Zero) {
            GetWindowThreadProcessId(h,out int owner);
            if(owner==pid && IsWindowVisible(h)) return h;
        }
        throw new InvalidOperationException("Visible test panel missing");
    }
    public static void Tray(int pid,string action) {
        IntPtr h=IntPtr.Zero;
        while((h=FindWindowEx(IntPtr.Zero,h,null,"CuaMux.Tray"))!=IntPtr.Zero) {
            GetWindowThreadProcessId(h,out int owner);
            if(owner!=pid) continue;
            Check(h,pid);
            if(action=="recreate") Send(h,pid,RegisterWindowMessage("TaskbarCreated"),IntPtr.Zero,IntPtr.Zero);
            else if(action=="open") Send(h,pid,0x8000+181,(IntPtr)1,(IntPtr)0x203);
            else if(action=="end" && !PostMessage(h,0x12,IntPtr.Zero,IntPtr.Zero)) throw new InvalidOperationException();
            return;
        }
        throw new InvalidOperationException("Tray receiver missing");
    }
}
'@
}

function Test-List([int]$ProcessId,[string]$Id,[string]$Label) {
    $handle=(Get-TestControl $ProcessId $Id).Current.NativeWindowHandle
    $list=[PanelFixture]::DropDown($handle,$ProcessId,$true)
    try {
        Assert-Panel ([PanelFixture]::IsWindowVisible($list)) 'Drop-down did not open'
        Save-TestFrame $ProcessId $Label $list
        [PanelFixture]::Hover($list,1,$ProcessId)
        Save-TestFrame $ProcessId (${Label}+'Hover') $list
        [PanelFixture]::Hover($list,0,$ProcessId)
        Save-TestFrame $ProcessId (${Label}+'Moved') $list
        [PanelFixture]::Dismiss($handle,$ProcessId,$true)
        $null=Wait-Panel {![PanelFixture]::IsWindowVisible($list) -and $args[0].gui.visible}
    } finally {[void][PanelFixture]::DropDown($handle,$ProcessId,$false)}
}
function Test-CancelQuestion([int]$ProcessId,[string]$Id,[string]$Dialog,[bool]$Escape) {
    $main=Get-TestMain $ProcessId
    $button=(Get-TestControl $ProcessId $Id).Current.NativeWindowHandle
    [PanelFixture]::OpenQuestion($button,$ProcessId)
    $null=Wait-Panel {[PanelFixture]::GetLastActivePopup($main) -ne $main}
    $window=[PanelFixture]::GetLastActivePopup($main)
    [PanelFixture]::Check($window,$ProcessId)
    $form=[System.Windows.Automation.AutomationElement]::FromHandle($window)
    Assert-Panel ($form.Current.AutomationId -eq $Dialog) "Expected $Dialog"
    $label=if ($Dialog -eq "restartManagerDialog" -and !$Escape) {'EnglishRestart'} else {$Dialog}
    Save-TestFrame $ProcessId $label $window
    [PanelFixture]::Dismiss($window,$ProcessId,$Escape)
    $null=Wait-Panel {![PanelFixture]::IsWindowVisible($window) -and $args[0].gui.visible}
}
$online=$false
try {
    Write-Check "Report=$report"
    if (!$Library) {Initialize-PanelFixture}
    $mode=if ($Library -or $Preview) {'window'} elseif ($Notice) {'off'} else {'tray'}
    $initial=& $cu start -Gui $mode -Owner lab -Name 'Panel test'
    $online=$true
    if ($Library) {
        Assert-Panel (!$initial.simulated -and $initial.emergencyStop.hookReady) 'No local hook'
        $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
        try {
            $null=& $cu acquire -Owner lab -ProcessId $ready.gui.pid -ProbeMode off
            throw 'Trusted panel accepted a client binding'
        } catch { if ($_.Exception.Message -ne 'WINDOW_NOT_FOUND') {throw} }
        Write-Check 'PASS local Driver and Manager exclude the trusted panel'
        if ($CheckBroker) {
            Write-Check 'READY user can start Broker from permissions and accept Windows UAC'
            $ready=Wait-Panel {$args[0].brokerOnline -and $args[0].elevatedListenerReady} 150
            Assert-Panel (!$ready.elevatedExecutorReady) 'Unexpected privileged work'
            Write-Check 'PASS broker started by user, elevated listener only'
        }
        Write-Check "READY panel=$($ready.gui.pid) source=$($ready.emergencyStop.source) press physical Ctrl+F10 once"
        $halt=Wait-Panel {$args[0].stopped -and $args[0].stop.stopConfirmed} 160
        Write-Check "STOP origin=$($halt.stop.origin) epoch=$($halt.epoch) foreground=$($halt.stop.capture.foregroundPid) userResume=$($halt.stop.userResume)"
        Assert-Panel ($halt.epoch -eq $ready.epoch+1 -and $halt.stop.userResume -and
            $halt.stop.origin -eq $ready.emergencyStop.source -and $halt.stop.capture.foregroundPid -eq $ready.gui.pid) 'Unexpected stop'
        try {$null=& $cu resume -Owner lab -Epoch $halt.epoch;throw 'Client resumed physical stop'}
        catch { if ($_.Exception.Message -ne 'USER_RESUME_REQUIRED') {throw} }
        Write-Check 'READY use the recovery button and confirm'
        $running=Wait-Panel {!$args[0].stopped} 160
        Assert-Panel ($running.instance -eq $ready.instance -and $running.gui.pid -eq $ready.gui.pid) 'Manager or panel restarted'
        Write-Check 'PASS physical stop, client rejected, user recovery in the same instance'
        if ($CheckBroker) {
            $null=& $cu brokerStop -Owner lab
            $null=Wait-Panel {!$args[0].brokerOnline -and $args[0].emergencyStop.source -eq 'local'}
            Write-Check 'PASS listener returned to local'
        }
    } else {
        Assert-Panel $initial.simulated 'Mock required for synthetic sessions'
        $null=& $cu acquire Editor -Owner lab -Context main
        $null=& $cu acquire Notes -Owner second -Name '第二个对话' -Context notes
        if ($Preview) {
            # Leave only this explicitly requested, silent simulation under the user's control.
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            Invoke-TestControl $ready.gui.pid settings
            $shown=Wait-Panel {$args[0].gui.page -eq 'settings' -and $args[0].gui.visible}
            Save-TestFrame $shown.gui.pid Preview
            Write-Check "PREVIEW simulated=$($shown.simulated) pid=$($shown.gui.pid) page=$($shown.gui.page) sessions=$($shown.sessions)"
            $online=$false
            return
        }
        $request=& $cu request -Kind management -Owner second
        $tray=Wait-Panel {$args[0].gui.tray -and ($Notice -or !$args[0].gui.visible)}
        Assert-Panel ($tray.gui.pending -eq 1) 'Expected one pending manual review'
        $id=$tray.gui.pid
        $proc=Get-TestPanel $id
        Assert-Panel ($tray.gui.mode -eq $mode -or ($Notice -and $tray.gui.visible)) 'Unexpected panel startup'
        Write-Check "PASS tray id=$id pending=1"
        if ($Notice) {
            Write-Check 'READY click the test notification to show pending requests'
            $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.page -eq 'permissions'} 45
            $log=Get-ChildItem -LiteralPath (Join-Path $test 'Logs') -Recurse -File -Filter '*.jsonl'
            $clicked=@($log | Get-Content | ConvertFrom-Json | Where-Object { $_.Action -eq 'PanelNotification' -and $_.Outcome -eq 'OK' })
            Assert-Panel ($clicked.Count -eq 1) 'No verified notification click. Manual navigation is not a click.'
            Write-Check 'PASS user notification click reached live requests exactly once'
            $null=& $cu gui show -Owner lab
            Invoke-TestControl $id sessions
        } else {
            [PanelFixture]::Tray($id,'recreate')
            $null=Wait-Panel {$args[0].gui.tray -and $args[0].gui.pid -eq $id}
            Write-Check 'PASS targeted TaskbarCreated (no shell restart)'
            [PanelFixture]::Tray($id,'open')
            $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.page -eq 'permissions'}
            Write-Check 'PASS tray open reached pending requests with banners and sound disabled'
            Invoke-TestControl $id sessions
        }
        $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.page -eq 'sessions'}
        $null=& $cu gui show -Owner lab
        $second=& $cu gui status -Owner lab
        Assert-Panel ($second.pid -eq $id) 'Duplicate panel'
        Save-TestFrame $id Sessions
        $main=Get-TestMain $id
        Add-Type -AssemblyName System.Windows.Forms
        if (![System.Windows.Forms.SystemInformation]::HighContrast -and [Environment]::OSVersion.Version.Major -ge 10) {
            $heading=(Get-TestControl $id Heading).Current.NativeWindowHandle
            $maximize=(Get-TestControl $id maximize).Current.NativeWindowHandle
            Assert-Panel ([PanelFixture]::Hit($main,$heading,$id) -eq 2) 'Missing draggable caption'
            Assert-Panel ([PanelFixture]::Hit($main,$maximize,$id) -eq 9) 'Missing maximize target'
            $button=(Get-TestControl $id emergency).Current.NativeWindowHandle
            Assert-Panel ([PanelFixture]::Hit($main,$button,$id) -eq 1) 'Emergency button overlapped by caption'
            Invoke-TestControl $id maximize
            $null=Wait-Panel {[PanelFixture]::IsZoomed($main)}
            Invoke-TestControl $id maximize
            $null=Wait-Panel {![PanelFixture]::IsZoomed($main)}
            Write-Check 'PASS caption hit tests, UIA maximize and restore'
            [PanelFixture]::PressMax($main,$maximize,$id,$true)
            $null=Wait-Panel {![PanelFixture]::IsZoomed($main)}
            [PanelFixture]::PressMax($main,$maximize,$id,$false)
            $null=Wait-Panel {[PanelFixture]::IsZoomed($main)}
            Save-TestFrame $id Maximized
            [PanelFixture]::PressMax($main,$maximize,$id,$false)
            $null=Wait-Panel {![PanelFixture]::IsZoomed($main)}
            Write-Check 'PASS nonclient mouse maximize and restore, cancel on release outside'
            Invoke-TestControl $id minimize
        } else { [PanelFixture]::Minimize($main,$id,$true) }
        $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'window'}
        Assert-Panel ([PanelFixture]::IsIconic($main) -and [PanelFixture]::IsWindowVisible($main)) 'Minimize hid the window'
        [PanelFixture]::Minimize($main,$id,$false)
        $null=Wait-Panel {$args[0].gui.visible -and ![PanelFixture]::IsIconic($main)}
        [PanelFixture]::Minimize($main,$id,$true)
        $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'window'}
        $null=& $cu gui show -Owner lab
        $null=Wait-Panel {$args[0].gui.visible -and ![PanelFixture]::IsIconic($main)}
        Write-Check 'PASS native minimize, taskbar restore and explicit show preserve window mode'
        Test-PanelSettings $id
        Invoke-TestControl $id runtime
        $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
        Assert-Panel (!(Get-TestControl $id scheduleMode).Current.IsOffscreen) 'Missing visible schedule controls'
        Save-TestFrame $id Runtime
        $inputBox=(Get-TestControl $id seconds).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        Assert-Panel ($inputBox.Current.Value -eq '0') 'Default action is not immediate'
        $inputBox.SetValue('2592001')
        Assert-Panel (!(Get-TestControl $id quit).Current.IsEnabled) 'Out-of-range delay accepted'
        $inputBox.SetValue('420')
        Assert-Panel ((Get-TestControl $id quit).Current.IsEnabled) 'Valid delay rejected'
        Invoke-TestControl $id quit
        $null=Wait-Panel {$args[0].shutdownAt}
        Invoke-TestControl $id clearPlan
        $null=Wait-Panel {!$args[0].shutdownAt}
        Invoke-TestControl $id scheduleMode 1
        Invoke-TestControl $id quit
        $null=Wait-Panel {$args[0].idlePlan -eq 420}
        Save-TestFrame $id IdlePlan
        Invoke-TestControl $id clearPlan
        $null=Wait-Panel {!$args[0].idlePlan}
        $inputBox.SetValue('0')
        Test-CancelQuestion $id quit quitDialog $true
        $inputBox.SetValue('420')
        Test-CancelQuestion $id restartManager restartManagerDialog $true
        $current=& $cu status -Owner lab
        Assert-Panel ($current.instance -eq $initial.instance -and $current.sessions -eq 2) 'Escape restarted Manager'
        Write-Check 'PASS restart confirmation dismissed without affecting sessions'
        Invoke-TestControl $id appearance
        Test-List $id language LightMenu
        $settingsBottom=(Get-TestControl $id theme).Current.BoundingRectangle.Bottom
        Assert-Panel ($settingsBottom -lt (Get-TestControl $id ManagerState).Current.BoundingRectangle.Top) 'Status should appear below settings'
        Write-Check 'PASS plain seconds input, timer validation, schedule, cancel, Esc in confirmation and light menu'
        Invoke-TestControl $id pause
        $null=Wait-Panel {$args[0].paused}
        $null=& $cu stop -Owner lab -AfterSeconds 300
        $null=& $cu gui requests -Owner lab -Id $request.requestId
        $shown=Wait-Panel {$args[0].gui.page -eq 'permissions' -and $args[0].shutdownAt}
        Save-TestFrame $id Permissions
        Write-Check 'PASS UIA pages, pause, scheduled shutdown and request navigation'
        Invoke-TestControl $id theme 2
        $null=Wait-Panel {$args[0].gui.theme -eq 'dark'}
        Test-List $id theme DarkMenu
        $prefs=(& $cu status -Owner lab).gui
        Assert-Panel ($prefs.language -eq 'zh' -and $prefs.theme -eq 'dark') 'Hover committed a selection'
        Write-Check 'PASS targeted list movement, dismissal and settings above status'
        Invoke-TestControl $id language 1
        $null=Wait-Panel {$args[0].gui.language -eq 'en'}
        Save-TestFrame $id English
        Invoke-TestControl $id settings
        $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
        Save-TestFrame $id EnglishSettings
        Invoke-TestControl $id runtime
        $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
        Save-TestFrame $id EnglishRuntime
        Test-CancelQuestion $id restartManager restartManagerDialog $false
        if ($Save) {
            [PanelFixture]::Size($main,$id,940,690)
            Save-TestFrame $id Compact
            Invoke-TestControl $id settings
            $null=Wait-Panel {$args[0].gui.page -eq 'settings'}
            Save-TestFrame $id CompactSettings
            $stopBounds=(Get-TestControl $id emergency).Current.BoundingRectangle
            $labelBounds=(Get-TestControl $id HotkeyStatus).Current.BoundingRectangle
            Assert-Panel ($stopBounds.Left -eq $labelBounds.Left -and $labelBounds.Top -ge $stopBounds.Bottom) 'Compact key alignment'
            Invoke-TestControl $id runtime
            $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
            foreach ($key in 'exit','restartPanel','quit','restartManager') {
                Assert-Panel (!(Get-TestControl $id $key).Current.IsOffscreen) "Action hidden at minimum size $key"
            }
            Assert-Panel (!(Get-TestControl $id scheduleMode).Current.IsOffscreen) 'Timer is hidden at minimum size'
        }
        Assert-Panel ((Get-TestControl $id seconds).GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -eq '420') 'Changed timer on rebuild'
        Write-Check 'PASS dark menu and preserved seconds after theme and language change'
        Invoke-TestControl $id restartPanel
        $panelRestart=Wait-Panel {$args[0].gui.visible -and $args[0].gui.pid -ne $id}
        Assert-Panel ($panelRestart.instance -eq $initial.instance -and $panelRestart.gui.page -eq 'runtime' -and
            $panelRestart.paused -and $panelRestart.sessions -eq 2 -and $panelRestart.gui.pending -eq 1 -and
            $panelRestart.gui.theme -eq 'dark' -and $panelRestart.gui.language -eq 'en' -and
            $panelRestart.shutdownAt -eq $shown.shutdownAt) 'Panel button lost state'
        $id=$panelRestart.gui.pid
        $main=Get-TestMain $id
        Write-Check 'PASS panel restart button preserves runtime, sessions, pending request, theme, language and timer'
        Invoke-TestControl $id hide
        $null=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.tray}
        $null=& $cu gui show -Owner lab
        $null=Wait-Panel {$args[0].gui.visible}
        [PanelFixture]::Dismiss($main,$id,$false)
        $hidden=Wait-Panel {!$args[0].gui.visible -and $args[0].gui.mode -eq 'tray' -and $args[0].gui.tray}
        Assert-Panel ($hidden.gui.pid -eq $id) 'Closing replaced the panel'
        Write-Check 'PASS dark theme, English, hide button and close to tray'
        $null=& $cu gui restart -Owner lab
        $new=Wait-Panel {$args[0].gui.tray -and $args[0].gui.pid -ne $id}
        Assert-Panel ($new.instance -eq $initial.instance -and $new.paused -and $new.sessions -eq 2 -and
            $new.shutdownAt -eq $shown.shutdownAt -and $new.gui.language -eq 'en') 'Lost manager state'
        $null=Get-TestPanel $new.gui.pid
        [PanelFixture]::Tray($new.gui.pid,'end')
        $again=Wait-Panel {$args[0].gui.tray -and $args[0].gui.pid -ne $new.gui.pid}
        Assert-Panel ($again.gui.restarts -eq 1 -and $again.paused) 'Unexpected supervision'
        $null=& $cu gui requests -Owner lab -Id $request.requestId
        $null=Wait-Panel {$args[0].gui.visible -and $args[0].gui.page -eq 'permissions'}
        $null=& $cu withdraw -Owner second -Id $request.requestId -Version $request.version
        Write-Check 'PASS requested restart and unexpected UI exit, state preserved, pending request still revocable'
        Invoke-TestControl $again.gui.pid runtime
        $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
        Invoke-TestControl $again.gui.pid exit
        $null=Wait-Panel {!$args[0].gui.running -and $args[0].online}
        $null=& $cu resume -Owner lab
        $null=& $cu stop -Cancel -Owner lab
        $null=& $cu gui show -Owner lab
        $final=Wait-Panel {$args[0].gui.visible}
        Assert-Panel (!$final.paused -and !$final.shutdownAt) 'Failed to cancel plan'
        Write-Check 'PASS independent panel exit and reopen'
        # Only exercise cancellation in the isolated, silent simulation. Never confirm recovery.
        $testPanel=$final.gui.pid
        Invoke-TestControl $testPanel appearance
        Invoke-TestControl $testPanel language 0
        $null=Wait-Panel {$args[0].gui.language -eq 'zh'}
        Invoke-TestControl $testPanel runtime
        $null=Wait-Panel {$args[0].gui.page -eq 'runtime'}
        $null=& $cu release -Owner lab -Context main
        $null=& $cu release -Owner second -Context notes
        foreach($action in 'standby','wake') {
            $null=Wait-Panel {(Get-TestControl $testPanel $action).Current.IsEnabled}
            $service=Get-TestControl $testPanel $action
            $service.SetFocus()
            Invoke-TestControl $testPanel $action
            $null=Wait-Panel {!(Get-TestControl $testPanel $action).Current.IsEnabled}
            Assert-Panel (!(Get-TestControl $testPanel seconds).Current.HasKeyboardFocus) 'Service focus moved to timer'
        }
        Write-Check 'PASS wake and standby do not move focus to the timer'
        Invoke-TestControl $testPanel emergency
        $stop=Wait-Panel {$args[0].stopped -and $args[0].stop.stopConfirmed}
        $null=Wait-Panel {(Get-TestControl $testPanel emergency).Current.IsEnabled}
        Save-TestFrame $testPanel Stopped
        Assert-Panel (!(Get-TestControl $testPanel restartManager).Current.IsEnabled) 'Restart allowed during emergency'
        Test-CancelQuestion $testPanel emergency recoverDialog $false
        $still=& $cu status -Owner lab
        Assert-Panel ($still.stopped -and $still.epoch -eq $stop.epoch) 'Dismissing recovery changed the stop'
        Write-Check 'PASS closing custom recovery keeps the same simulated stop active'
    }
} finally {
    try {
        if ($online) {
            $null=& $cu stop -Owner lab
            for($n=0;$n -lt 25;$n++) {
                Start-Sleep -Milliseconds 200
                if (!(& $cu status -Owner lab).online) {break}
            }
            Start-Sleep -Milliseconds 700
            $left=@(Get-Process -Name 'CuaMux.*' -ErrorAction SilentlyContinue | Where-Object {$_.Path -and $_.Path.StartsWith($test+'\')})
            Assert-Panel (!$left.Count -and !(& $cu status -Owner lab).online) 'Test instance remains running'
            Write-Check 'PASS isolated instance stopped'
        }
    } finally {Remove-Module -ModuleInfo $module}
}
