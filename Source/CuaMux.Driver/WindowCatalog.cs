using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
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

internal sealed class WindowCatalog(IDriver driver, WindowEvents events, bool elevated)
{
    private Dictionary<string,Target> entries = [];
    public async Task<CatalogEntry[]> ListAsync(CancellationToken token)
    {
        var raw=await driver.InvokeAsync("list_windows",new { on_screen_only=false },token);
        var rows=raw["structuredContent"]?["windows"] as JsonArray ?? throw new DriverError(Failure.InvalidReply);
        var previous=entries.Values.ToDictionary(x=>x.Key);
        var updated=new Dictionary<string,Target>();
        var seen=new HashSet<nint>();
        foreach(var w in rows)
        {
            token.ThrowIfCancellationRequested();
            if(!int.TryParse(w?["pid"]?.ToString(),out var pid) || pid<=0 ||
                !long.TryParse(w?["window_id"]?.ToString(),out var id) || id<=0 || !seen.Add((nint)id)) continue;
            var target=Windows.Inspect((nint)id,pid,w?["app_name"]?.ToString()??"",Protocol.NewId(),events.Watch((nint)id));
            if(target==null) { events.Forget((nint)id); continue; }
            if(previous.TryGetValue(target.Key,out var existing))
                target=target with { Info=target.Info with { Id=existing.Info.Id } };
            updated[target.Info.Id]=target;
        }
        foreach(var t in previous.Values.Where(t=>!seen.Contains(t.Key.Handle))) events.Forget(t.Key.Handle);
        entries=updated;
        return entries.Values.Select(t=>new CatalogEntry(t.Info, Match(t.Key))).ToArray();
    }

    // Window IDs and event revisions are executor-local. Never match by title, position or PID alone.
    private static string? Match(Identity key)
    {
        if(key.Started==0) return null;
        var bytes=System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{(long)key.Handle}/{key.Pid}/{key.Thread}/{key.Started}/{key.Class}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }
    internal Target? Current(string id)
    {
        if(!entries.TryGetValue(id,out var t)) return null;
        var key=t.Key;
        var target=Windows.Inspect(key.Handle,key.Pid,t.Info.App,id,events.Watch(key.Handle));
        return key==target?.Key ? target : null;
    }
    internal Target Check(string id)
    {
        var current=Current(id) ?? throw new DriverError(Failure.TargetChanged);
        if (current.Info.Privilege==Privilege.Unknown || !elevated && current.Info.Privilege!=Privilege.Standard || current.Key.Started==0)
            throw new DriverError(Failure.PermissionRequired);
        if (!CuaMux.Transport.DesktopState.InputAccessible()) throw new DriverError(Failure.DesktopLocked);
        return current;
    }
}
