# Run explicitly from an ordinary Windows PowerShell 7 session.
# Default: real panel + shell with synthetic sessions. -Library: physical stop/recovery test.
[CmdletBinding()]
param([string]$Library,[switch]$Save,[switch]$CheckBroker,[switch]$CheckRestart,[switch]$Notice,[switch]$Preview,[switch]$MixedDpi,[switch]$CheckKeyboard,[switch]$CheckControls,
      [switch]$CheckPermissions,[switch]$CheckShutdown,[switch]$CheckSounds,[switch]$CheckReading,[switch]$GuideReading,[switch]$CheckDisplay,[switch]$CheckStartup,[switch]$CheckRail,
      [ValidateSet('Languages','Settings','Grants','Groups','GrantReading','GrantKeyboard','BatchKeyboard','DialogDpi','Matrix','Timing','TimingBatch','TimingBatchPlain')][string]$Editors)
if ($GuideReading) { $CheckReading=$true }
if ($CheckStartup -or $CheckRail) { $CheckDisplay=$true }
if ($Editors -and @($PSBoundParameters.Keys | Where-Object {$_ -notin 'Editors','Save'}).Count) {
    throw 'Editors requires an isolated silent simulation. Only -Save can be combined.'
}
if (($CheckPermissions -or $CheckShutdown -or $CheckSounds -or $CheckReading -or $CheckDisplay) -and $PSBoundParameters.Count -ne 1) {throw 'Use a single isolated test switch'}
if ($CheckControls -and $CheckKeyboard) {throw 'Select physical or targeted keyboard tests'}
if (($CheckKeyboard -or $CheckControls) -and ($Library -or $Preview -or $MixedDpi -or $CheckBroker -or $Notice)) {throw 'CheckKeyboard requires an isolated, silent, synthetic session'}
if ($MixedDpi -and ($Library -or $Preview -or $CheckBroker -or $Notice)) {throw 'MixedDpi requires an isolated, silent, synthetic session'}
$ErrorActionPreference='Stop'
if ($Preview -and ($Library -or $Notice -or $CheckBroker)) { throw 'Preview only accepts synthetic sessions without notifications' }
if ($CheckRestart -and (!$Library -or $CheckBroker)) {throw 'Use CheckRestart with a local Driver and no Broker'}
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
Copy-Item -LiteralPath @((Join-Path $PSScriptRoot 'Cu.psm1'),(Join-Path $PSScriptRoot 'Cu.Output.ps1'),(Join-Path $PSScriptRoot 'Cu.Windows.ps1')) -Destination (Join-Path $test 'Scripts')
foreach ($app in $apps) {
    $sub="Results/bin/$app/release"
    $dest=Join-Path $test $sub
    [void][IO.Directory]::CreateDirectory($dest)
    Get-ChildItem -LiteralPath (Join-Path $root $sub) -File | Where-Object Extension -in '.dll','.json','.exe' |
        Copy-Item -Destination $dest
    if ($app -eq 'CuaMux.Panel') {
        Copy-Item -LiteralPath (Join-Path $root "$sub/Languages") -Destination $dest -Recurse
    }
}
$settings=@{gui=@{startup='off';theme='light'};idleSeconds=300;requests=@{management='dialog'}
    sounds=@{enabled=$false}
    approvalNotification=@{sound=$false;windows=$Notice.IsPresent}
    emergencyStop=@{enabled=[bool]$Library;hotkey='Ctrl+F10';consume=$true;followElevation=$true}}
if ($CheckReading) {
    $settings.autoAssign=$false
    $settings.idleAction='exit'
    $settings.idleSeconds=8
}
if ($Library) {$settings.desktop=@{library=$Library;probeMode='off'}}
[IO.File]::WriteAllText((Join-Path $test 'Config/Manager.local.json'),($settings|ConvertTo-Json -Depth 6))
if ($CheckPermissions -or $CheckShutdown -or $Editors -or $CheckReading) {
    . (Join-Path $PSScriptRoot 'Panel.Permissions.ps1')
    if ($CheckPermissions -or $CheckReading -or $Editors -in 'Grants','Groups','GrantReading','GrantKeyboard','BatchKeyboard','Timing','TimingBatch','TimingBatchPlain') {New-LabGroups}
    if ($Editors) {
        . (Join-Path $PSScriptRoot 'Panel.Editors.ps1')
        Initialize-EditorLab
    }
}
if ($CheckSounds) { . (Join-Path $PSScriptRoot 'Panel.Sounds.ps1') }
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
    Invoke-TestControl $ProcessId 'tab.alerts'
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
    $catalog=Get-Content -LiteralPath (Join-Path $root 'Source/CuaMux.Manager/SettingsCatalog.json') -Raw | ConvertFrom-Json
    $opened='stop','services'
    $seen=@()
    foreach ($tab in 'general','sessions','approvals','actions','alerts','groups','storage') {
        Invoke-TestControl $ProcessId "tab.$tab"
        if ($tab -eq 'groups') {
            $null=Get-TestControl $ProcessId ProfilesTab
            Invoke-TestControl $ProcessId GroupsTab
            $null=Get-TestControl $ProcessId GroupTable
            Invoke-TestControl $ProcessId GroupView
            $null=Get-TestControl $ProcessId GroupTable
            Save-TestFrame $ProcessId PermissionGroups
            continue
        }
        $fields=@($catalog | Where-Object tab -eq $tab)
        foreach ($group in ($fields.group | Select-Object -Unique)) {
            if ($group -notin $opened) {Invoke-TestControl $ProcessId "group.$group"}
            if ($group -eq 'review') {
                Test-CancelQuestion $ProcessId 'setting.operationRules' 'editRulesDialog' $true
                Write-Check 'PASS action rules modal opens and cancels without saving'
            }
            if ($group -eq 'feedback') {
                $row=@('notification','emergencyStop','resume','warning') | ForEach-Object {
                    (Get-TestControl $ProcessId "preview.$_").Current.BoundingRectangle
                }
                Assert-Panel (($row.Top | Select-Object -Unique).Count -eq 1 -and $row[3].Left -gt $row[2].Right) 'Missing single preview row'
                Save-TestFrame $ProcessId SoundPreviews
            }
            if ($group -in 'elevation','storage','input') {Save-TestFrame $ProcessId $group}
        }
        $form=[System.Windows.Automation.AutomationElement]::FromHandle((Get-TestMain $ProcessId))
        $all=$form.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
        $ids=@($all | ForEach-Object {$_.Current.AutomationId})
        foreach ($field in $fields) {
            Assert-Panel ($ids -contains "title.$($field.key)" -and $ids -contains "setting.$($field.key)") "Missing $($field.key)"
            $seen+=$field.key
        }
        Assert-Panel ($ids -contains 'ActiveHotkey' -and $ids -contains 'saveSettings') 'Missing common controls'
    }
    $storage=(Get-TestControl $ProcessId group.storage).Current
    $bounds=(Get-TestControl $ProcessId SettingsGroups).Current.BoundingRectangle
    Assert-Panel ($storage.BoundingRectangle.Top -ge $bounds.Top -and $storage.BoundingRectangle.Bottom -le $bounds.Bottom) 'Storage did not scroll into view'
    Assert-Panel (!(Get-TestControl $ProcessId setting.logsDirectory).Current.IsOffscreen) 'Storage editor is inaccessible'
    Assert-Panel ($seen.Count -eq $catalog.Count) 'Incomplete settings tree'
    Write-Check "PASS seven settings tabs, $($seen.Count) fields, two permission views and accessible storage"
    Invoke-TestControl $ProcessId foldRail
    Invoke-TestControl $ProcessId expandRail
    Write-Check 'PASS sidebar collapse and expand'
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
    [DllImport("user32")] static extern int GetWindowLongW(IntPtr h,int index);
    public static bool Composited(IntPtr h,int pid) {
        Check(h,pid);
        return (GetWindowLongW(h,-20)&0x02000000)!=0;
    }
    public static uint Dpi(IntPtr h,int pid) {
        Check(h,pid);
        return GetDpiForWindow(h);
    }
    public static void MovePanel(IntPtr h,int pid,int x,int y) {
        Check(h,pid);
        var previous=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            if(previous==IntPtr.Zero || !SetWindowPos(h,IntPtr.Zero,x,y,0,0,0x15))
                throw new InvalidOperationException("Cannot move test frame");
        } finally { if(previous!=IntPtr.Zero) SetThreadDpiAwarenessContext(previous); }
    }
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
    // The rectangle is from a UIA GridItem in the isolated test panel. Never move the real cursor.
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h,[Out]int[] rect);
    public static void ClickCell(IntPtr h,int pid,int x,int y) {
        Check(h,pid);
        var p=new Point{X=x,Y=y};
        var rect=new int[4];
        var prior=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            if(prior==IntPtr.Zero || !ScreenToClient(h,ref p) || !GetClientRect(h,rect) ||
               p.X<0 || p.Y<0 || p.X>=rect[2] || p.Y>=rect[3])
                throw new InvalidOperationException("Table cell unavailable");
            Send(h,pid,0x201,(IntPtr)1,p.Packed);
            Send(h,pid,0x202,IntPtr.Zero,p.Packed);
        } finally { if(prior!=IntPtr.Zero) SetThreadDpiAwarenessContext(prior); }
    }
    // Deliver a single wheel notch to the verified table, without moving the hardware cursor.
    public static void Wheel(IntPtr h,int pid,int delta) {
        Check(h,pid);
        if(delta!=120 && delta!=-120) throw new ArgumentOutOfRangeException(nameof(delta));
        int[] box=new int[4];
        if(!GetWindowRect(h,box)) throw new InvalidOperationException("No table bounds");
        var p=new Point { X=(box[0]+box[2])/2,Y=(box[1]+box[3])/2 };
        Send(h,pid,0x20a,(IntPtr)(delta<<16),p.Packed);
    }
    public static void ClickLabel(IntPtr h,int pid) {
        Check(h,pid);
        if(!PostMessage(h,0x201,(IntPtr)1,(IntPtr)0x50005) || !PostMessage(h,0x202,IntPtr.Zero,(IntPtr)0x50005))
            throw new InvalidOperationException("Failed to post label click");
    }
    [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] public static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32", CharSet=CharSet.Unicode)]
    static extern int GetClassName(IntPtr h,System.Text.StringBuilder name,int length);
    static bool IsTooltip(IntPtr h) {
        var name=new System.Text.StringBuilder(256);
        if(GetClassName(h,name,name.Capacity)==0) throw new InvalidOperationException("Panel popup no longer available");
        string value=name.ToString();
        return value.Equals("tooltips_class32",StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("WindowsForms10.tooltips_class32.",StringComparison.OrdinalIgnoreCase);
    }
    public static IntPtr OwnedModal(IntPtr main,int pid) {
        Check(main,pid);
        if(IsWindowEnabled(main)) return IntPtr.Zero;
        // GW_ENABLEDPOPUP also works when another application has the foreground.
        var dialog=GetWindow(main,6);
        // A help tooltip can temporarily sit above an unchanged modal dialog.
        // Fall back only for that class, never for a different dialog.
        if(dialog!=IntPtr.Zero && dialog!=main && IsTooltip(dialog)) {
            Check(dialog,pid);
            dialog=GetLastActivePopup(main);
            if(dialog==IntPtr.Zero || dialog==main || IsTooltip(dialog)) return IntPtr.Zero;
        }
        if(dialog==IntPtr.Zero || dialog==main || !IsWindowVisible(dialog) ||
           !IsWindowEnabled(dialog) || GetWindow(dialog,4)!=main) return IntPtr.Zero;
        Check(dialog,pid);
        return dialog;
    }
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
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo {
        public int size, flags;
        public IntPtr active,focus,capture,menu,move,caret;
        public int x,y,right,bottom;
    }
    [DllImport("user32")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo state);
    [DllImport("user32")] static extern bool IsChild(IntPtr parent,IntPtr child);
    public static bool FocusWithin(IntPtr control,int pid) {
        Check(control,pid);
        uint thread=GetWindowThreadProcessId(control,out _);
        var info=new GuiInfo{size=Marshal.SizeOf<GuiInfo>()};
        return thread!=0 && GetGUIThreadInfo(thread,ref info) &&
            (info.focus==control || IsChild(control,info.focus));
    }
    // Observe only the test panel thread. HKL does not describe the IME's internal conversion mode.
    [DllImport("user32")] static extern IntPtr GetKeyboardLayout(uint thread);
    public static string Layout(IntPtr control,int pid) {
        Check(control,pid);
        uint thread=GetWindowThreadProcessId(control,out int owner);
        if(thread==0 || owner!=pid) throw new InvalidOperationException("Unexpected input thread");
        return GetKeyboardLayout(thread).ToInt64().ToString("X");
    }
    public static IntPtr ActiveEditor(IntPtr control,int pid) {
        Check(control,pid);
        var info=new GuiInfo{size=Marshal.SizeOf<GuiInfo>()};
        if(!GetGUIThreadInfo(GetWindowThreadProcessId(control,out _),ref info) ||
            !IsChild(control,info.focus)) return IntPtr.Zero;
        Check(info.focus,pid);
        return info.focus;
    }
    public static void Navigation(IntPtr h,int pid,int key) {
        // Never use global SendKeys. The synthetic test only needs Tab, Space and Down.
        Check(h,pid);
        if ((key!=9 && key!=32 && key!=40) ||
            !PostMessage(h,0x100,(IntPtr)key,(IntPtr)1) || !PostMessage(h,0x101,(IntPtr)key,(IntPtr)unchecked((int)0xc0000001)))
            throw new InvalidOperationException("Failed to address test key");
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
    [DllImport("user32",EntryPoint="SendMessageTimeoutW",CharSet=CharSet.Unicode)]
    static extern IntPtr ReadText(IntPtr h,int msg,IntPtr size,System.Text.StringBuilder text,int flags,int timeout,out IntPtr length);
    public static string ControlText(IntPtr h,int pid) {
        Check(h,pid);
        var value=new System.Text.StringBuilder(512);
        if(ReadText(h,0xd,(IntPtr)value.Capacity,value,2,2000,out _)==IntPtr.Zero) throw new TimeoutException();
        return value.ToString();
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

# Observe only controls in the synthetic process. No global input or keyboard recording.
function Test-PanelKeyboard([int]$ProcessId) {
    $main=Get-TestMain $ProcessId
    function Wait-KeyboardState([scriptblock]$Condition,[string]$Step) {
        $budget=if ($CheckControls) {10000} else {140000}
        $deadline=[Environment]::TickCount64+$budget
        do {
            if (& $Condition) {return}
            Start-Sleep -Milliseconds 180
        } while ([Environment]::TickCount64 -lt $deadline)
        throw "Keyboard timeout: $Step"
    }
    $general=Get-TestControl $ProcessId 'tab.general'
    $sessions=Get-TestControl $ProcessId 'tab.sessions'
    $before=$general.Current.Name
    $unselected=$sessions.Current.Name
    Assert-Panel ($before -and $unselected -and $sessions.Current.IsKeyboardFocusable) 'Tabs not accessible'
    if ($CheckControls) {
        $general.SetFocus()
        Wait-KeyboardState {$general.Current.HasKeyboardFocus} 'initial focus'
        [PanelFixture]::Navigation($general.Current.NativeWindowHandle,$ProcessId,9)
        Wait-KeyboardState {$sessions.Current.HasKeyboardFocus} 'Tab advances focus'
        Assert-Panel ($general.Current.Name -eq $before) 'Focus alone switched the settings tab'
        [PanelFixture]::Navigation($sessions.Current.NativeWindowHandle,$ProcessId,32)
        Wait-KeyboardState {$sessions.Current.Name -ne $unselected} 'Space selects the tab'
        Write-Check 'PASS targeted Tab changed focus only; Space selected Sessions'
        Invoke-TestControl $ProcessId permissions
    } else {
        Write-Check 'READY press Ctrl+Tab from Settings / General'
        Wait-KeyboardState {$sessions.Current.HasKeyboardFocus -and $sessions.Current.Name -ne $unselected} 'next tab'
        Write-Check "PASS forward focus and changed label: $($sessions.Current.Name)"
        Write-Check 'READY press Ctrl+Shift+Tab to return to General'
        Wait-KeyboardState {$general.Current.HasKeyboardFocus -and $general.Current.Name -eq $before} 'previous tab'
        Write-Check "PASS reverse focus: $before"
        Write-Check 'READY press Alt+2 for Permissions'
    }
    $null=Wait-Panel {$args[0].gui.page -eq 'permissions' -and $args[0].gui.pid -eq $ProcessId} 140
    $grid=Get-TestControl $ProcessId ActorList
    $grant=Get-TestControl $ProcessId grant
    Assert-Panel ($grid.Current.IsKeyboardFocusable -and !$grid.Current.IsOffscreen) 'No accessible actor list'
    Write-Check "ActorList focusable=True label=$($grid.Current.Name)"
    Assert-Panel ($grid.Current.Name -and $grid.Current.Name -ne 'ActorList') 'Actor list has no translated accessible name'
    Save-TestFrame $ProcessId PermissionsKeyboard
    $grid.SetFocus()
    if ($CheckControls) {
        Wait-KeyboardState {[PanelFixture]::FocusWithin($grid.Current.NativeWindowHandle,$ProcessId)} 'actor list focus'
        [PanelFixture]::Navigation($grid.Current.NativeWindowHandle,$ProcessId,40)
        Wait-KeyboardState {$grant.Current.IsEnabled} 'actor selection'
        $grant.SetFocus()
        Wait-KeyboardState {$grant.Current.HasKeyboardFocus} 'grant focus'
        Write-Check 'PASS Down selects the second simulated actor; Grant available'
        [PanelFixture]::OpenQuestion($grant.Current.NativeWindowHandle,$ProcessId)
    } else {
        Write-Check 'READY choose unprivileged actor with arrow keys and open Grant, do not confirm'
    }
    Wait-KeyboardState {[PanelFixture]::GetLastActivePopup($main) -ne $main} 'grant dialog'
    $dialog=[PanelFixture]::GetLastActivePopup($main)
    [PanelFixture]::Check($dialog,$ProcessId)
    $form=[System.Windows.Automation.AutomationElement]::FromHandle($dialog)
    Assert-Panel ($form.Current.AutomationId -eq 'grantDialog') 'Unexpected dialog'
    $nodes=@{}
    foreach($key in 'Cancel','Confirm','profileChoice','GrantTable','chooseGroups') {
        $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$key)
        $item=$form.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        Assert-Panel ($item -and $item.Current.Name -and !$item.Current.IsOffscreen) "Unlabeled or hidden $key"
        $nodes[$key]=$item
    }
    Save-TestFrame $ProcessId GrantKeyboard $dialog
    Assert-Panel ($nodes['Cancel'].Current.HasKeyboardFocus) 'Cancel not initially focused'
    Write-Check 'PASS grant dialog opened, named controls, initial focus on Cancel'
    if ($CheckControls) {
        # Read actual cell values with the dialog open. Never toggle permission checkboxes.
        $table=$nodes['GrantTable']
        $matrix=$table.GetCurrentPattern([System.Windows.Automation.GridPattern]::Pattern)
        $rows=$matrix.Current.RowCount
        Assert-Panel ($rows -ge 1 -and $matrix.Current.ColumnCount -eq 5) 'Missing grant table rows or columns'
        $checkedRows=0
        for($i=0;$i -lt $rows;$i++) {
            $cell=$matrix.GetItem($i,0)
            $toggle=$cell.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if($toggle.Current.ToggleState -eq 'On') {$checkedRows++}
            foreach ($col in 1,2,3,4) {
                $entry=$matrix.GetItem($i,$col)
                $value=$entry.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
                Assert-Panel ($entry.Current.ProcessId -eq $ProcessId -and $entry.Current.Name -and
                    ![string]::IsNullOrWhiteSpace($value)) "Missing accessible value $i,$col"
            }
        }
        $table.SetFocus()
        Wait-KeyboardState {[PanelFixture]::FocusWithin($table.Current.NativeWindowHandle,$ProcessId)} 'grant table focus'
        $nodes['Cancel'].SetFocus()
        Wait-KeyboardState {$nodes['Cancel'].Current.HasKeyboardFocus} 'cancel after reading'
        Write-Check "PASS UIA GrantTable rows=$rows checked=$checkedRows, named values, scope, time, members, focus and return"
        [PanelFixture]::Dismiss($dialog,$ProcessId,$true)
    }
    else {Write-Check 'READY press Escape to dismiss'}
    Wait-KeyboardState {![PanelFixture]::IsWindowVisible($dialog)} 'dismiss'
    Start-Sleep -Milliseconds 300
    Assert-Panel ($grant.Current.HasKeyboardFocus -and $grant.Current.IsEnabled) 'Caller focus or grant state lost'
    Write-Check 'PASS Escape returned focus to Grant, no assignment'
}
function Test-PanelDpi([int]$ProcessId) {
    Add-Type -AssemblyName System.Windows.Forms
    $main=Get-TestMain $ProcessId
    $previous=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
    try {
        $sourceMonitor=[Windows.Forms.Screen]::FromHandle($main)
        $other=[Windows.Forms.Screen]::AllScreens | Where-Object DeviceName -ne $sourceMonitor.DeviceName | Select-Object -First 1
        Assert-Panel ($null -ne $other) 'Need a second monitor'
        $away=$other.WorkingArea
        $back=$sourceMonitor.WorkingArea
    } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($previous)}
    $dpi=[PanelFixture]::Dpi($main,$ProcessId)
    Invoke-TestControl $ProcessId 'tab.groups'
    $null=Get-TestControl $ProcessId 'GroupTable'
    $step=0
    foreach($area in $away,$back) {
        $step++
        [PanelFixture]::MovePanel($main,$ProcessId,($area.Left+24),($area.Top+24))
        Start-Sleep -Milliseconds 850
        $current=[PanelFixture]::Dpi($main,$ProcessId)
        Write-Check "DPI step=$step initial=$dpi current=$current"
        Assert-Panel ($current -gt 0 -and (($current -ne $dpi) -eq ($step -eq 1))) 'Expected a different scale and a return to the original scale'
        Save-TestFrame $ProcessId "Dpi$current"
        $previous=[PanelFixture]::SetThreadDpiAwarenessContext(-4)
        try {
            $rootNode=[System.Windows.Automation.AutomationElement]::FromHandle((Get-TestMain $ProcessId))
            $bounds=$rootNode.Current.BoundingRectangle
            $cache=[System.Windows.Automation.CacheRequest]::new()
            foreach ($property in 'AutomationIdProperty','NameProperty','IsOffscreenProperty','BoundingRectangleProperty','NativeWindowHandleProperty') {
                $cache.Add([System.Windows.Automation.AutomationElement]::$property)
            }
            $names=@{}
            $active=$cache.Activate()
            try {
                $all=$rootNode.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
                foreach ($node in $all) {
                    $key=$node.Cached.AutomationId
                    if ($key) { $names[$key]=$node.Cached }
                }
            } finally {$active.Dispose()}
            foreach($key in 'emergency','maximize','tab.general','tab.sessions','tab.actions','tab.approvals','tab.groups','tab.alerts','tab.storage','ProfilesTab','GroupsTab','GroupTable','saveSettings') {
                $item=$names[$key]
                Assert-Panel ($item -and $item.Name -and !$item.IsOffscreen -and
                    !$item.BoundingRectangle.IsEmpty -and $bounds.Contains($item.BoundingRectangle)) "Missing, clipped or unnamed $key"
            }
            $maxHandle=$names['maximize'].NativeWindowHandle
            Assert-Panel ([PanelFixture]::Hit($main,$maxHandle,$ProcessId) -eq 9) 'Wrong maximize hit after DPI change'
            $tab=$names['tab.general']
            $rect=[int[]]::new(4)
            [PanelFixture]::Check($tab.NativeWindowHandle,$ProcessId)
            Assert-Panel ([PanelFixture]::GetWindowRect($tab.NativeWindowHandle,$rect)) 'Missing physical tab bounds'
            $height=$rect[3]-$rect[1]
            Write-Check "Tab physical=$height UIA=$($tab.BoundingRectangle.Height) dpi=$current"
            Assert-Panel ([Math]::Abs($height-40*$current/96) -le 2) "Tabs not scaled: $height at $current"
        } finally {[void][PanelFixture]::SetThreadDpiAwarenessContext($previous)}
        Write-Check "PASS DPI=$current size=$($bounds.Width)x$($bounds.Height) tabHeight=$height settings tabs, groups, emergency and maximize hit"
    }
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
function Test-ManualRestart($Before) {
    # Keep the original process handles so a recycled PID cannot be mistaken for the same instance.
    $panel=Get-TestPanel $Before.gui.pid
    $client=Join-Path $test 'Results/bin/CuaMux.Client/release/CuaMux.Client.exe'
    $hostProcess=$panel.Parent
    Assert-Panel ($hostProcess -and $hostProcess.Path -eq $client) 'Unexpected test panel parent'
    $null=$hostProcess.Handle
    $null=$panel.Handle
    Write-Check "READY manager=$($hostProcess.Id) panel=$($panel.Id) restart Manager manually from Runtime and confirm"
    Assert-Panel ($panel.WaitForExit(210000) -and $hostProcess.WaitForExit(22000)) 'Old panel or Manager did not exit'
    $deadline=[Environment]::TickCount64+22000
    do {
        try { $next=& $cu status -Owner probe }
        catch {
            if ($_.Exception.Message -notin 'CONNECTION_FAILED','TIMEOUT','UNAVAILABLE') {throw}
            $next=$null
        }
        if($next.online -and $next.instance -ne $Before.instance -and $next.gui.visible -and $next.gui.tray) {break}
        Start-Sleep -Milliseconds 250
    } while([Environment]::TickCount64 -lt $deadline)
    Assert-Panel ($next.online -and $next.instance -and $next.instance -ne $Before.instance -and
        $next.gui.visible -and $next.gui.tray -and !$next.simulated) 'No replacement window'
    $newPanel=Get-TestPanel $next.gui.pid
    $newHost=$newPanel.Parent
    Assert-Panel ($newHost.Path -eq $client -and $newHost.Id -ne $hostProcess.Id -and $newPanel.Id -ne $panel.Id) 'Replacement process mismatch'
    $joined=& $cu start -Owner lab -Name 'Panel test' -Reset
    Assert-Panel ($joined.instance -eq $next.instance -and $joined.id -ne $Before.id -and
        $joined.gui.page -eq 'runtime' -and $joined.sessions -eq 0 -and $joined.queued -eq 0 -and
        $joined.emergencyStop.hookReady -and $joined.emergencyStop.source -eq 'local' -and
        !$joined.brokerOnline -and !$joined.stopped -and !$joined.shutdownAt) 'Invalid state after restart'
    Write-Check "PASS old processes exited; new Manager=$($newHost.Id) panel=$($joined.gui.pid) runtime page, tray, fresh identity, empty sessions and queue, local hook ready"
    return $joined
}
$online=$false
try {
    Write-Check "Report=$report"
    if (!$Library -and !$CheckShutdown) {Initialize-PanelFixture}
    if ($CheckDisplay) {
        . (Join-Path $PSScriptRoot 'Panel.Display.ps1')
        Initialize-PanelColors
    }
    $mode=if ($Library -or $Preview -or $MixedDpi -or $CheckKeyboard -or $CheckControls) {'window'} elseif ($Notice) {'off'} else {'tray'}
    if ($CheckShutdown) {$mode='off'} elseif ($CheckPermissions -or $CheckSounds -or $Editors -or $CheckReading -or $CheckDisplay) {$mode='window'}
    $firstName=if ($CheckReading) {'第二个对话'} else {'Panel test'}
    $initial=& $cu start -Gui $mode -Owner lab -Name $firstName
    $online=$true
    if ($Library) {
        Assert-Panel (!$initial.simulated -and $initial.emergencyStop.hookReady) 'No local hook'
        $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
        try {
            $null=& $cu acquire -Owner lab -ProcessId $ready.gui.pid -ProbeMode off
            throw 'Trusted panel accepted a client binding'
        } catch { if ($_.Exception.Message -ne 'WINDOW_NOT_FOUND') {throw} }
        Write-Check 'PASS local Driver and Manager exclude the trusted panel'
        if ($CheckRestart) { $ready=Test-ManualRestart $ready }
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
        if ($CheckDisplay) {
            Test-LabDisplay
            return
        }
        $null=& $cu acquire Editor -Owner lab -Context main -NoResume
        $null=& $cu acquire Notes -Owner second -Name '第二个对话' -Context notes -NoResume
        if ($CheckReading) {
            . (Join-Path $PSScriptRoot 'Panel.Reading.ps1')
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            Test-PanelReading $ready.gui.pid
            return
        }
        if ($CheckShutdown) {Test-ShutdownQueue;return}
        if ($CheckSounds) {
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            Test-LabSounds $ready.gui.pid
            return
        }
        if ($Editors) {
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            if ($Editors -in 'Timing','TimingBatch','TimingBatchPlain') {
                & (Join-Path $PSScriptRoot 'Panel.Timing.ps1') $ready.gui.pid
                return
            }
            Test-EditorLab $ready.gui.pid
            return
        }
        if ($CheckPermissions) {
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            Test-LabPermissions $ready.gui.pid
            return
        }
        if ($MixedDpi -or $CheckKeyboard -or $CheckControls) {
            $ready=Wait-Panel {$args[0].gui.visible -and $args[0].gui.tray}
            Invoke-TestControl $ready.gui.pid settings
            $shown=Wait-Panel {$args[0].gui.page -eq 'settings'}
            if ($MixedDpi) {Test-PanelDpi $shown.gui.pid} else {Test-PanelKeyboard $shown.gui.pid}
            return
        }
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
} catch {
    Write-Check "FAIL $($_.Exception.Message) $($_.ScriptStackTrace)"
    throw
} finally {
    try {
        if ($online) {
            if ($CheckReading) {
                # Neither caller has management rights. Releasing both bindings lets normal idle exit close the lab.
                foreach($who in @(@{Owner='lab';Context='main'},@{Owner='second';Context='notes'})) {
                    try {$null=& $cu release @who} catch { Write-Check "CHECK release: $($_.Exception.Message)" }
                }
            } elseif ($CheckShutdown -or $CheckPermissions -or $CheckSounds -or $Editors) {
                if ((& $cu status -Owner lab).online) { $null=& $cu stop -Owner lab -Now }
            } else { $null=& $cu stop -Owner lab }
            $attempts=if ($CheckReading) {60} else {25}
            for($n=0;$n -lt $attempts;$n++) {
                Start-Sleep -Milliseconds 200
                if (!(& $cu status -Owner lab).online) {break}
            }
            # The panel may still be disposing UIA providers after the Manager has closed its pipe.
            $exitDeadline=[datetime]::UtcNow.AddSeconds(10)
            do {
                Start-Sleep -Milliseconds 200
                $left=@(Get-Process -Name 'CuaMux.*' -ErrorAction SilentlyContinue | Where-Object {$_.Path -and $_.Path.StartsWith($test+'\')})
            } while ($left.Count -and [datetime]::UtcNow -lt $exitDeadline)
            Assert-Panel (!$left.Count -and !(& $cu status -Owner lab).online) "Test instance remains running: $(($left | ForEach-Object Id) -join ',')"
            Write-Check 'PASS isolated instance stopped'
        }
    } finally {Remove-Module -ModuleInfo $module}
}
