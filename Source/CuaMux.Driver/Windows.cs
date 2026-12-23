using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using Microsoft.Win32.SafeHandles;

namespace CuaMux.Driver;

internal sealed record Identity(nint Handle, int Pid, uint Thread, long Started, string Class, long Revision);
internal sealed record Target(Identity Key, WindowInfo Info);

internal static class Windows
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out int pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint h,out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint h,out Rect rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint h,ref Point point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd,ref Point origin);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Rect rect,uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint h);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint h);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint h,StringBuilder text,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,StringBuilder text,int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int access,bool inherit,int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(SafeProcessHandle p,out long started,out long end,out long kernel,out long user);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle p,int access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle h,int info,out int value,int len,out int n);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint h,int mode);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PostMessage(nint h,uint msg,nint w,nint l);

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process,uint flags,StringBuilder value,ref int size);

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint h, uint mode);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    internal static bool Hit(nint h,Point p) => GetAncestor(WindowFromPoint(p),2)==h;
    internal static bool MovePointer(Point p) => SetCursorPos(p.X,p.Y);
    internal static bool At(Point expected) => GetCursorPos(out var p) && p==expected;

    // A pointer guard concerns the unobscured client area. Hit alone includes window chrome.
    internal static bool PointerInside(nint h) => GetCursorPos(out var p) && Hit(h,p) && InClientArea(h,p);
    internal static bool InClientArea(nint h,Point screen) =>
        !IsIconic(h) && ScreenToClient(h,ref screen) && GetClientRect(h,out var rect) &&
        screen.X>=rect.Left && screen.Y>=rect.Top && screen.X<rect.Right && screen.Y<rect.Bottom;
    internal static bool Focused(nint h) => GetForegroundWindow()==h;
    internal static Target? Inspect(nint hwnd,int pid,string app,string id,long revision)
    {
        uint thread=GetWindowThreadProcessId(hwnd,out int actual);
        if (actual!=pid || thread==0 || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd,out var rect)) return null;
        var cls=new StringBuilder(256);
        if(GetClassName(hwnd,cls,256)==0) return null;
        var title=new StringBuilder(1025);
        GetWindowText(hwnd,title,title.Capacity);
        using var process=OpenProcess(0x1000,false,pid);
        // Exclude trusted UI and its owned dialogs at discovery AND revalidation, including
        // panels belonging to another installation. The title is never a security boundary.
        if(!process.IsInvalid)
        {
            var image=new StringBuilder(1024);
            int length=image.Capacity;
            if(QueryFullProcessImageNameW(process,0,image,ref length) &&
                string.Equals(Path.GetFileName(image.ToString()),"CuaMux.Panel.exe",StringComparison.OrdinalIgnoreCase))
                return null;
        }
        long started=0;
        var privilege=Privilege.Unknown;
        if(!process.IsInvalid && GetProcessTimes(process,out started,out _,out _,out _) &&
            OpenProcessToken(process,8,out var token))
        {
            using(token)
                if(GetTokenInformation(token,20,out var elevated,4,out _))
                {
                    privilege=elevated==0 ? Privilege.Standard : Privilege.Elevated;
                    if (elevated!=0)
                    {
                        using var user=System.Security.Principal.WindowsIdentity.GetCurrent();
                        using var other=new System.Security.Principal.WindowsIdentity(token.DangerousGetHandle());
                        if (other.User!=user.User) privilege=Privilege.Unknown;
                    }
                }
        }
        var bounds=new Bounds(rect.Left,rect.Top,rect.Right-rect.Left,rect.Bottom-rect.Top);
        var state=IsIconic(hwnd)?"minimized":IsZoomed(hwnd)?"maximized":"normal";
        var key=new Identity(hwnd,pid,thread,started,cls.ToString(),revision);
        var origin=Point.Empty;
        Bounds? client=state!="minimized" && GetClientRect(hwnd,out var area) && ClientToScreen(hwnd,ref origin)
            ? new(origin.X-rect.Left,origin.Y-rect.Top,area.Right,area.Bottom) : null;
        bool onScreen=state!="minimized" && bounds.Width>0 && bounds.Height>0 && MonitorFromRect(ref rect,0)!=0;
        return new(key,new(id,title.ToString(),pid,app,privilege,bounds,(int)GetDpiForWindow(hwnd),state,
            GetForegroundWindow()==hwnd,PointerInside(hwnd),client,onScreen));
    }

    internal static bool WindowCommand(ActionKind kind) => kind is ActionKind.Activate or ActionKind.Minimize or
        ActionKind.Restore or ActionKind.Maximize or ActionKind.Move or ActionKind.Resize or ActionKind.Close;
    internal static bool Post(nint h,ClientStep step) => step.Action switch
    {
        ActionKind.Activate => SetForegroundWindow(h),
        ActionKind.Minimize => ShowWindowAsync(h,7),
        ActionKind.Maximize => ShowWindowAsync(h,3),
        ActionKind.Restore => ShowWindowAsync(h,9),
        ActionKind.Move => SetWindowPos(h,0,(int)step.X!.Value,(int)step.Y!.Value,0,0,0x4015),
        ActionKind.Resize => SetWindowPos(h,0,0,0,step.Width!.Value,step.Height!.Value,0x4016),
        ActionKind.Close => PostMessage(h,0x10,0,0),
        _ => false
    };
    internal static bool Changed(ClientStep step,WindowInfo? actual) => step.Action switch
    {
        ActionKind.Activate => actual?.Focused == true,
        ActionKind.Minimize => actual?.State == "minimized",
        ActionKind.Maximize => actual?.State == "maximized",
        ActionKind.Restore => actual?.State == "normal",
        ActionKind.Move => actual?.Bounds.X == step.X && actual?.Bounds.Y == step.Y,
        ActionKind.Resize => actual?.Bounds.Width == step.Width && actual?.Bounds.Height == step.Height,
        ActionKind.Close => actual == null,
        _ => false
    };
}
