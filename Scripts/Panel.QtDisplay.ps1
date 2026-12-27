# Inspect only the isolated panel and its own dialogs. Move only for -Editors Display.
function Initialize-QtObserver {
    if ('QtTestObserver' -as [type]) {return}
    Add-Type @'
using System;
using System.Runtime.InteropServices;

public static class QtTestObserver {
    [StructLayout(LayoutKind.Sequential)] struct Gui {
        public int size, flags;
        public IntPtr active,focus,capture,menu,move,caret;
        public int x,y,right,bottom;
    }
    [StructLayout(LayoutKind.Sequential)] struct Contrast { public int size,flags; public IntPtr scheme; }
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint id, ref Gui state);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h,int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr h,[In,Out]int[] data);
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint id,int size,ref Contrast state,int flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd,int type,[Out]int[] data,int size);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
    static string Geometry(IntPtr window) {
        int[] rect=new int[4],work=new int[10]; work[0]=40;
        if (DwmGetWindowAttribute(window,9,rect,16)!=0 || !GetMonitorInfoW(MonitorFromWindow(window,2),work))
            return "unavailable";
        bool inside=rect[0]>=work[5] && rect[1]>=work[6] && rect[2]<=work[7] && rect[3]<=work[8];
        return $"dpi={GetDpiForWindow(window)} bounds={rect[2]-rect[0]}x{rect[3]-rect[1]} work={work[7]-work[5]}x{work[8]-work[6]} inside={inside}";
    }
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int width,int height,int flags);
    public static void MoveDialog(IntPtr dialog,int pid,int x,int y) {
        if (GetWindowThreadProcessId(dialog,out int owner)==0 || owner!=pid) throw new InvalidOperationException("Stale test dialog");
        var old=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            if(old==IntPtr.Zero || !SetWindowPos(dialog,IntPtr.Zero,x,y,0,0,0x15))
                throw new InvalidOperationException("Cannot move test dialog");
        } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
    public static string Read(IntPtr main,int pid,out bool ownsFocus) {
        uint thread=GetWindowThreadProcessId(main,out int p);
        if(thread==0 || p!=pid) throw new InvalidOperationException("Stale panel");
        var g=new Gui{size=Marshal.SizeOf<Gui>()};
        ownsFocus=GetGUIThreadInfo(thread,ref g) && g.focus!=IntPtr.Zero &&
            GetWindowThreadProcessId(g.focus,out int target)!=0 && target==pid;
        var c=new Contrast{size=Marshal.SizeOf<Contrast>()};
        var old=SetThreadDpiAwarenessContext((IntPtr)(-4));
        try {
            if (old==IntPtr.Zero || !SystemParametersInfoW(66,c.size,ref c,0)) throw new InvalidOperationException("No display context");
            var summary=Geometry(main)+" contrast="+(c.flags&1);
            if (ownsFocus && g.active!=IntPtr.Zero && g.active!=main && GetWindowThreadProcessId(g.active,out int active)!=0 && active==pid)
                summary+=" dialog="+Geometry(g.active);
            return summary;
        } finally { if(old!=IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
    }
}
'@
}

function Get-QtFocusTag([int]$ProcessId) {
    $element=[Windows.Automation.AutomationElement]::FocusedElement
    if (!$element -or $element.Current.ProcessId -ne $ProcessId) {return 'unobserved'}
    $tag=$element.Current.AutomationId -replace '^.*\.(?=[A-Za-z])',''
    if ($tag -notmatch '^[A-Za-z][A-Za-z0-9]{0,45}$') {$tag='-'}
    $kind=$element.Current.ControlType.ProgrammaticName.Split('.')[-1]
    $cell=$null
    if ($element.TryGetCurrentPattern([Windows.Automation.GridItemPattern]::Pattern,[ref]$cell)) {
        $tag+=" row=$($cell.Current.Row) col=$($cell.Current.Column)"
    }
    $toggle=$null
    if ($element.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$toggle)) {
        $tag+=" toggle=$($toggle.Current.ToggleState)"
    }
    "$kind $tag"
}

function Test-QtDialogDisplay([int]$ProcessId,[IntPtr]$Handle,[int]$Row) {
    Initialize-QtObserver
    Add-Type -AssemblyName System.Windows.Forms
    $context=[QtTestObserver]::SetThreadDpiAwarenessContext(-4)
    try {
        $primary=[Windows.Forms.Screen]::PrimaryScreen.WorkingArea
        $other=[Windows.Forms.Screen]::AllScreens | Where-Object {!$_.Primary} | Select-Object -First 1
        Assert-Panel ($null -ne $other) 'Display check requires two monitors'
        $areas=@($primary)+@($other.WorkingArea,$primary)*3
    } finally { [void][QtTestObserver]::SetThreadDpiAwarenessContext($context) }
    $dpis=@()
    $bounds=@()
    foreach ($area in $areas) {
        $null=Get-QtPanel $ProcessId
        [QtTestObserver]::MoveDialog($Handle,$ProcessId,($area.Left+16),($area.Top+16))
        Start-Sleep -Milliseconds 480
        $owns=$false
        $geometry=[QtTestObserver]::Read($Handle,$ProcessId,[ref]$owns)
        $cell=Get-QtFocusTag $ProcessId
        Write-Check "OBS grant dialog $geometry focus=$cell"
        Assert-Panel ($owns -and $geometry -match '^dpi=(\d+) bounds=(\d+x\d+) .*inside=True') 'Dialog outside work area or missing focus'
        $dpis+=$Matches[1]
        $bounds+=$Matches[2]
        Assert-Panel ($cell -match "GrantTable row=$Row col=3$") 'Changed current item across displays'
    }
    Assert-Panel (@($dpis[0,2,4,6] | Sort-Object -Unique).Count -eq 1 -and
        @($dpis[1,3,5] | Sort-Object -Unique).Count -eq 1) 'DPI changed at the same location'
    # The first style recalculation may change the dialog minimum. Detect cumulative growth.
    Assert-Panel ($bounds[4] -eq $bounds[6] -and $bounds[3] -eq $bounds[5]) 'Dialog size did not stabilize after mixed-DPI transitions'
    Write-Check "PASS synthetic grant dialog across displays and back, DPI=$($dpis -join '/'), focus and bounds. No Narrator assertion."
}
