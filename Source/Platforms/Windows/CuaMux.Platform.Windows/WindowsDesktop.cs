using System.Runtime.InteropServices;
using System.Text;
using CuaMux.Contracts;
using Microsoft.Win32.SafeHandles;

namespace CuaMux.Platform.Windows;

// A desktop change is a local process event, never a command accepted from a client.
public sealed class WindowsDesktop : IDesktopState
{
    public static WindowsDesktop Instance { get; } = new();
    private WindowsDesktop() { }

    [DllImport("user32.dll")] private static extern nint OpenInputDesktop(uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern nint GetThreadDesktop(uint id);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetUserObjectInformation(
        nint handle,int index,StringBuilder data,int length,out int needed);

    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(int flags,bool inherit,int pid);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process,int access,out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token,int info,out int value,int size,out int count);

    public int ForegroundPid()
    {
        var h=GetForegroundWindow();
        return h!=0 && GetWindowThreadProcessId(h,out int pid)!=0 ? pid : 0;
    }

    // Unknown cannot be used as evidence that an ordinary activation is safe.
    public Privilege ForegroundPrivilege()
    {
        var h=GetForegroundWindow();
        if (h==0 || GetWindowThreadProcessId(h,out int pid)==0) return Privilege.Unknown;
        using var process=OpenProcess(0x1000,false,pid);
        if (process.IsInvalid || !OpenProcessToken(process,8,out var token)) return Privilege.Unknown;
        using(token)
            return GetTokenInformation(token,20,out var level,4,out _) && h==GetForegroundWindow()
                ? level==0?Privilege.Standard:Privilege.Elevated : Privilege.Unknown;
    }

    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    private static extern bool WTSQuerySessionInformationW(nint server,int session,int kind,out nint data,out uint size);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(nint data);

    // WTSINFOEXW has a DWORD level and an 8-byte aligned union. Only read the
    // fixed level-1 prefix (session ID, connection state, lock flags), never names.
    internal static bool ActiveUnlockedSession(nint data,uint size)
    {
        const int level1=8, active=0, unlocked=1;
        return data!=0 && size>=level1+12 && Marshal.ReadInt32(data)==1 &&
            Marshal.ReadInt32(data,level1+4)==active && Marshal.ReadInt32(data,level1+8)==unlocked;
    }

    private static bool SessionUnlocked()
    {
        const int currentSession=-1, sessionInfoEx=25;
        if(!WTSQuerySessionInformationW(0,currentSession,sessionInfoEx,out var data,out uint size)) return false;
        try { return ActiveUnlockedSession(data,size); }
        finally { if(data!=0) WTSFreeMemory(data); }
    }

    public bool InputAccessible()
    {
        // The default input desktop can reappear while the workstation is still locked.
        // Conversely an unlocked session may have switched to a secure desktop for UAC.
        if(!SessionUnlocked()) return false;
        nint desktop = OpenInputDesktop(0,false,1);
        if (desktop==0) return false;
        try
        {
            var current=new StringBuilder(256);
            var active=new StringBuilder(256);
            return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()),2,current,512,out _) &&
                GetUserObjectInformation(desktop,2,active,512,out _) && current.ToString()==active.ToString();
        }
        finally { CloseDesktop(desktop); }
    }
}
