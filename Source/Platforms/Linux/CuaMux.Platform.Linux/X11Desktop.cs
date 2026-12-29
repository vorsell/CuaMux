using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using CuaMux.Contracts;

namespace CuaMux.Platform.Linux;

// Only available on a private Xvfb. The native side checks SO_PEERCRED too.
internal sealed class XDisplay : SafeHandleZeroOrMinusOneIsInvalid
{
    private const string Lib="cuamux_x11";
    private XDisplay():base(true) {}
    [StructLayout(LayoutKind.Sequential)]
    internal struct Geometry
    {
        public int Pid,X,Y,Width,Height,Focused,Inside,Hidden,Maximized;
    }
    [DllImport(Lib)] private static extern XDisplay cm_open();
    [DllImport(Lib)] private static extern void cm_close(nint display);
    [DllImport(Lib)] internal static extern int cm_alive(XDisplay display);
    [DllImport(Lib)] internal static extern int cm_foreground(XDisplay display);
    [DllImport(Lib)] internal static extern int cm_read(XDisplay display,uint window,out Geometry info,[Out] byte[] name,int length);
    [DllImport(Lib)] internal static extern uint cm_destroyed(XDisplay display);
    [DllImport(Lib)] internal static extern int cm_post(XDisplay display,uint window,int operation);
    [DllImport(Lib)] internal static extern int cm_hit(XDisplay display,uint window,int x,int y);
    [DllImport(Lib)] internal static extern int cm_pointer(XDisplay display,int move,int x,int y);
    [DllImport(Lib)] internal static extern int cm_grab(XDisplay display);
    [DllImport(Lib)] internal static extern int cm_poll(XDisplay display);
    protected override bool ReleaseHandle() { cm_close(handle);return true; }
    internal static XDisplay Open()
    {
        X11Desktop.RequireLab();
        var x=cm_open();
        Protocol.Require(!x.IsInvalid,"X11_PRIVATE_DISPLAY_REQUIRED");
        return x;
    }
}

public sealed class X11Desktop : IDesktopState, IDisposable
{
    public const string Chord="Ctrl+Shift+F10";
    public static void RequireLab()
    {
        LinuxPeer.RequireStandardUser();
        string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        string? display=Env("DISPLAY");
        Protocol.Require(Env("CUAMUX_X11_LAB")=="1" && Env("XDG_SESSION_TYPE")=="x11" &&
            string.IsNullOrEmpty(Env("WAYLAND_DISPLAY")) && display is {Length:>=2 and <=6} &&
            display[0]==':' && display[1..].All(char.IsAsciiDigit) &&
            File.Exists(Env("XAUTHORITY")) && File.Exists(Path.Combine(AppContext.BaseDirectory,"libcuamux_x11.so")),
            "X11_PRIVATE_DISPLAY_REQUIRED");
    }

    private readonly XDisplay display=XDisplay.Open();
    private readonly bool manager;
    private volatile bool armed;
    public X11Desktop(bool manager) => this.manager=manager;
    public bool InputAccessible()=>(!manager || armed) && XDisplay.cm_alive(display)!=0;
    public int ForegroundPid()=>XDisplay.cm_foreground(display);
    public Privilege ForegroundPrivilege()=>Owned(ForegroundPid())?Privilege.Standard:Privilege.Unknown;
    internal static bool Owned(int pid)
    {
        if(pid<=1) return false;
        try
        {
            var uid=LinuxPeer.User.ToString();
            return File.ReadLines($"/proc/{pid}/status").FirstOrDefault(x=>x.StartsWith("Uid:",StringComparison.Ordinal))?
                .Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries) is [_,var a,var b,var c,var d] &&
                a==uid && b==uid && c==uid && d==uid;
        }
        catch(IOException) { return false; }
        catch(UnauthorizedAccessException) { return false; }
    }
    // A user may already be holding a modifier. Reserve the trigger even on its own.
    public void ValidateStep(ClientStep step)
    {
        if(step.Writes && manager) Protocol.Require(InputAccessible(),"DESKTOP_UNAVAILABLE");
        Protocol.Require(step.Action!=ActionKind.ScrollControl,"UNSUPPORTED");
        if(step.Action==ActionKind.Press)
        {
            string key=step.Key!.Replace("_","").ToUpperInvariant();
            Protocol.Require(!(key.StartsWith('F') && int.TryParse(key.AsSpan(1),out int n) && n==10),
                "EMERGENCY_KEY_RESERVED");
        }
        Protocol.Require(step.Cursor!=true,"UNSUPPORTED");
    }
    public static void ValidateStop(EmergencyStopSettings settings)
        =>Protocol.Require(settings.Enabled && settings.Consume && settings.RequireManualResume &&
            StopKey.Parse(settings.Hotkey)==StopKey.Parse(Chord),"X11_HOTKEY_REQUIRED");
    public IStopListener Listen(EmergencyStopSettings settings,Action<StopPress> notify)
    {
        ValidateStop(settings);
        return new Listener(this,notify);
    }
    public void Dispose()=>display.Dispose();

    private sealed class Listener:IStopListener
    {
        private readonly XDisplay input=XDisplay.Open();
        private readonly Thread thread;
        private volatile bool quit;
        private volatile string? error;
        public bool Ready=>error==null && !quit && thread.IsAlive;
        public string? Error=>error;
        public Task<bool> WaitForReleaseAsync(EmergencyStopSettings previous,EmergencyStopSettings next)
        {
            ValidateStop(next);
            return Task.FromResult(true);
        }
        internal Listener(X11Desktop desktop,Action<StopPress> notify)
        {
            if(XDisplay.cm_grab(input)!=1)
            {
                input.Dispose();
                throw new ProtocolException("HOTKEY_CONFLICT");
            }
            thread=new Thread(()=>
            {
                try
                {
                    while(!quit)
                    {
                        int state=XDisplay.cm_poll(input);
                        if(state<0) { error="HOOK_EXIT";break; }
                        if(state==1) notify(new(Environment.TickCount64,desktop.ForegroundPid()));
                        else Thread.Sleep(8);
                    }
                }
                catch(Exception) { error="HOOK_FAILED"; }
                finally {desktop.armed=false;input.Dispose();}
            }) { Name="CuaMux X11 stop", IsBackground=true };
            desktop.armed=true;
            thread.Start();
        }
        public void Dispose() { quit=true;if(thread!=Thread.CurrentThread) thread.Join(); }
    }
}
