using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Platform.Windows;

// The thread owns both the message queue and the hook. No driver, RPC, logging or coordinator
// locks on this thread. Only a matched stop (time + foreground PID) leaves the callback.
public sealed class WindowsStopListener : IStopListener
{
    private readonly Thread thread;
    private readonly ManualResetEventSlim started=new();
    private readonly EmergencyStopSettings options;
    private readonly Action<StopPress> notify;
    private volatile bool ready;
    private volatile bool quit;
    private uint threadId;
    public bool Ready=>ready;
    public string? Error { get; private set; }

    public WindowsStopListener(EmergencyStopSettings options,Action<StopPress> notify)
    {
        this.options=options;
        this.notify=notify;
        thread=new Thread(Run){ IsBackground=true, Name="CuaMux emergency stop" };
        thread.Start();
        started.Wait();
    }

    // Keep the old hook active while a shortcut is held. Only inspect the two
    // configured triggers and their modifiers. Never buffer input or synthesize releases.
    public Task<bool> WaitForReleaseAsync(EmergencyStopSettings previous, EmergencyStopSettings next)
        => ReleasedAsync(previous,next);

    public static async Task<bool> ReleasedAsync(EmergencyStopSettings? before,EmergencyStopSettings? after)
    {
        static bool Held(EmergencyStopSettings? options)
        {
            if(options is not { Enabled:true }) return false;
            var key=StopKey.Parse(options.Hotkey);
            return GetAsyncKeyState(key.Trigger)<0 ||
                (key.Modifiers&1)!=0 && GetAsyncKeyState(0x12)<0 ||
                (key.Modifiers&2)!=0 && GetAsyncKeyState(0x11)<0 ||
                (key.Modifiers&4)!=0 && GetAsyncKeyState(0x10)<0 ||
                (key.Modifiers&8)!=0 && (GetAsyncKeyState(0x5B)<0 || GetAsyncKeyState(0x5C)<0);
        }
        for(int i=0;i<40;i++)
        {
            if(!Held(before) && !Held(after)) return true;
            await Task.Delay(25);
        }
        return false;
    }

    private void Run()
    {
        nint hook=0;
        HookProc? handler=null;
        Mutex? owner=null;
        try
        {
            var key=StopKey.Parse(options.Hotkey);
            threadId=GetCurrentThreadId();
            PeekMessageW(out _,0,0,0,0);
            owner=new Mutex(false,$@"Local\CuaMux-Stop-{key.Modifiers}-{key.Trigger}",out bool created);
            if(!created) { Error="LISTENER_BUSY"; return; }
            if(options.Consume)
            {
                if(!RegisterHotKey(0,1,key.Modifiers,key.Trigger)) { Error="HOTKEY_CONFLICT"; return; }
                if(!UnregisterHotKey(0,1)) { Error="HOTKEY_RELEASE_FAILED"; return; }
            }
            var chord=new StopChord(key,options.Consume,GetAsyncKeyState(key.Trigger)<0);
            handler=(code,msg,data)=>
            {
                if(code==0 && !quit)
                {
                    bool consume=chord.Handle(Marshal.ReadInt32(data),Marshal.ReadInt32(data,8),out bool fire);
                    if(fire)
                    {
                        var press=new StopPress(Environment.TickCount64,WindowsDesktop.Instance.ForegroundPid());
                        ThreadPool.UnsafeQueueUserWorkItem(notify,press,false);
                    }
                    if(consume) return 1;
                }
                return CallNextHookEx(0,code,msg,data);
            };
            hook=SetWindowsHookExW(13,handler,GetModuleHandleW(null),0);
            if(hook==0) { Error="HOOK_FAILED"; return; }
            ready=true;
            started.Set();
            while(!quit && GetMessageW(out _,0,0,0)>0) { }
            if(!quit) Error="HOOK_EXIT";
        }
        catch(UnauthorizedAccessException) { Error="LISTENER_BUSY"; }
        catch(Exception) { Error="HOOK_FAILED"; }
        finally
        {
            ready=false;
            if(hook!=0) UnhookWindowsHookEx(hook);
            GC.KeepAlive(handler);
            owner?.Dispose();
            started.Set();
        }
    }

    public void Dispose()
    {
        quit=true;
        if(thread.IsAlive) PostThreadMessageW(threadId,0x0012,0,0);
        thread.Join();
        started.Dispose();
    }

    private delegate nint HookProc(int code,nint message,nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct Message { public nint Window; public uint Id; public nint WParam,LParam; public uint Time; public int X,Y; public uint Private; }
    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id,HookProc callback,nint module,uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook,int code,nint msg,nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd,int id,int mods,int vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message msg,nint hwnd,uint min,uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessageW(out Message msg,nint hwnd,uint min,uint max,uint remove);
    [DllImport("user32.dll")] private static extern bool PostThreadMessageW(uint thread,uint msg,nint w,nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern nint GetModuleHandleW(string? name);
}
