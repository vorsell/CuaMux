using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Driver;

// The out-of-context WinEvent hook needs its own message loop. Never install a DLL in the target.
internal sealed class WindowEvents : IDisposable
{
    private delegate void EventHandler(nint hook,uint id,nint hwnd,int obj,int child,uint thread,uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min,uint max,nint module,
        EventHandler handler,uint process,uint thread,uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint handle);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread,uint message,nint w,nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    private readonly ConcurrentDictionary<nint,long> observed = new();
    private readonly Thread thread;
    private uint tid;
    private long serial;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal long Watch(nint h) => observed.GetOrAdd(h,_=>Interlocked.Increment(ref serial));
    internal void Forget(nint h) => observed.TryRemove(h,out _);
    internal WindowEvents()
    {
        thread=new Thread(Loop) { IsBackground=true, Name="CuaMux window lifecycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Task.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
    }
    private void Loop()
    {
        tid=GetCurrentThreadId();
        EventHandler onEvent=(_,id,h,obj,child,_,_) =>
        {
            if (obj==0 && child==0 && h!=0 && observed.TryGetValue(h,out var before))
                observed.TryUpdate(h,Interlocked.Increment(ref serial),before);
        };
        var hook=SetWinEventHook(0x8000,0x8001,0,onEvent,0,0,2);
        if(hook==0) { ready.SetException(new ProtocolException("WINDOW_HOOK_FAILED")); return; }
        try { ready.SetResult(); Application.Run(); }
        finally { UnhookWinEvent(hook); GC.KeepAlive(onEvent); }
    }
    public void Dispose()
    {
        PostThreadMessage(tid,0x12,0,0);
        thread.Join(1000);
    }
}
