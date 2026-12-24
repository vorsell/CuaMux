using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

// Only the authenticated manager/broker pair can exchange these records. No client RPC maps to them.
public sealed record ArmStop(Scope Scope,EmergencyStopSettings? Settings=null,string? Request=null)
{
    // A press is not an acknowledgement. Only a held key can reject a change
    // while the old elevated hook is still running.
    internal bool Matches(StopSignal ack) =>
        ack.Scope==Scope && ack.Receipt==Request && ack.Press==null && (ack.Error switch
        {
            null => ack.Ready==(Settings!=null),
            "HOTKEY_HELD" => Request!=null,
            "HOOK_FAILED" or "HOOK_EXIT" or "HOTKEY_RELEASE_FAILED" or "HOTKEY_CONFLICT" or "LISTENER_BUSY"
                => !ack.Ready && Settings!=null,
            _ => false
        });
}

public sealed class StopListeners(EmergencyStopSettings initial,
    Func<EmergencyStopSettings,Action<StopPress>,IStopListener> create, IDesktopState? desktop=null) : IDisposable
{
    private readonly object sync=new();
    private EmergencyStopSettings settings=initial;
    internal EmergencyStopSettings Current {get {lock(sync) return settings;}}
    private bool changing;
    private IStopListener? local;
    private Scope? owner,armedPeer;
    private StopSignal? remote;
    private string? fallback;
    private bool disposed;
    public event Action<string,StopPress>? Fired;
    internal bool Failed { get { lock(sync) return local?.Error!=null; } }
    public bool ElevatedReady { get { lock(sync) return remote?.Ready==true; } }

    public void Start()
    {
        lock(sync)
        {
            if(settings.Enabled && local==null && owner==null && !disposed)
                local=create(settings,press=>Fired?.Invoke("local",press));
        }
    }

    public ArmStop Handoff(Scope scope)
    {
        IStopListener? old;
        lock(sync)
        {
            if(!settings.Enabled || !settings.FollowElevation || disposed) return new(scope,null);
            Protocol.Require(owner==null,"LISTENER_BUSY");
            owner=armedPeer=scope;
            old=local;
            local=null;
            fallback=null;
        }
        old?.Dispose(); // join before allowing the broker to arm
        return new(scope,settings);
    }

    public void Signal(StopSignal signal)
    {
        lock(sync)
        {
            if(disposed || signal.Receipt!=null) return;
            // A physical press already queued by the old hook may follow its handback.
            // Preserve it until that authenticated broker generation has exited.
            if(signal.Press!=null)
            {
                if(signal.Scope!=armedPeer) return;
            }
            else
            {
                if(signal.Scope!=owner || changing) return;
                remote=signal;
            }
        }
        if(signal.Press is {} press) Fired?.Invoke("elevated",press);
        else if(!signal.Ready) Restore(signal.Scope,signal.Error??"HOOK_FAILED");
    }

    public void Detaching(Scope scope)
    {
        lock(sync) if(owner==scope) remote=null;
    }

    // Only after a negative arm acknowledgement or confirmed process exit.
    public void Restore(Scope scope,string reason)
    {
        lock(sync)
        {
            if(armedPeer==scope) armedPeer=null;
            if(owner!=scope) return;
            owner=null;
            remote=null;
            fallback=reason;
        }
        Start();
    }

    // The broker's lifecycle semaphore serializes switches with open/exit. No pipe
    // wait or thread join is performed under the coordinator or listener lock.
    internal async Task ChangeAsync(EmergencyStopSettings next,Scope? scope=null,
        Func<ArmStop,Task<StopSignal>>? exchange=null)
    {
        EmergencyStopSettings previous;
        bool wasHigh;
        lock(sync)
        {
            Protocol.Require(!disposed && !changing && (owner==null || owner==scope),"LISTENER_BUSY");
            previous=settings;
            // Editing the recovery policy or a disabled binding needs no hook restart.
            if((!previous.Enabled && !next.Enabled) ||
                (previous with {RequireManualResume=next.RequireManualResume})==next)
            {
                settings=next;
                return;
            }
            wasHigh=owner!=null;
            changing=true;
        }
        try
        {
            if(local is {} listener && !await listener.WaitForReleaseAsync(previous,next))
                throw new ProtocolException("HOTKEY_HELD");
            bool high=scope!=null && next.Enabled && next.FollowElevation;
            string? error=await Install(next,high);
            if(error!=null)
            {
                // A held key leaves the existing remote hook untouched.
                if(!(error=="HOTKEY_HELD" && wasHigh && ElevatedReady) &&
                    await Install(previous,wasHigh)!=null) throw new ProtocolException("LISTENER_LOST");
                throw new ProtocolException(error);
            }
            lock(sync) {settings=next;fallback=null;}
        }
        catch(Exception ex) when(ex is not ProtocolException)
        {
            throw new ProtocolException("LISTENER_LOST");
        }
        finally {lock(sync) changing=false;}

        async Task<string?> Install(EmergencyStopSettings options,bool elevated)
        {
            IStopListener? old;
            bool send;
            lock(sync)
            {
                Protocol.Require(!disposed,"SHUTTING_DOWN");
                old=local;
                local=null;
                send=elevated || owner!=null;
                if(send)
                {
                    owner=armedPeer=scope;
                    remote=null;
                }
            }
            old?.Dispose();
            if(send)
            {
                var request=new ArmStop(scope!,elevated?options:null,Protocol.NewId());
                var ack=await exchange!(request);
                Protocol.Require(request.Matches(ack) &&
                    (!ack.Ready || ack.Error==null || wasHigh),"LISTENER_LOST");
                lock(sync)
                {
                    remote=ack.Ready?ack:null;
                    owner=ack.Ready?scope:null;
                }
                if(ack.Error!=null) return ack.Error;
            }
            if(elevated || !options.Enabled) return null;
            IStopListener replacement;
            try { replacement=create(options,press=>Fired?.Invoke("local",press)); }
            catch(Exception) { return "HOOK_FAILED"; }
            lock(sync)
            {
                if(!disposed)
                {
                    local=replacement;
                    return replacement.Ready?null:replacement.Error??"HOOK_FAILED";
                }
            }
            replacement.Dispose();
            throw new ProtocolException("SHUTTING_DOWN");
        }
    }

    public static string Coverage(bool ready,bool elevated,bool accessible,Privilege foreground)
        =>!ready?"inactive":!accessible?"secureDesktop":foreground==Privilege.Unknown?"unknown":
            foreground==Privilege.Elevated && !elevated?"insufficient":"sufficient";

    public object Describe(bool real)
    {
        lock(sync)
        {
            bool high=remote?.Ready==true;
            bool ready=high || local?.Ready==true;
            bool switching=changing || owner!=null && !high;
            var foreground=Privilege.Unknown;
            bool accessible=false;
            int pid=0;
            if(ready && real && desktop!=null)
            {
                accessible=desktop.InputAccessible();
                if(accessible)
                {
                    pid=desktop.ForegroundPid();
                    foreground=desktop.ForegroundPrivilege();
                    if(foreground==Privilege.Unknown && high && remote!.ForegroundPid==pid)
                        foreground=remote.Foreground;
                }
            }
            var coverage=Coverage(ready,high,accessible,foreground);
            return new { settings.Enabled,settings.Hotkey,settings.Consume,settings.FollowElevation,settings.RequireManualResume,
                source=high?"elevated":local!=null?"local":"inactive",hookReady=ready,switching,
                error=local?.Error,fallback,coverage,foreground,foregroundPid=pid,
                alternative=settings.Enabled && coverage!="sufficient"?"cu emergency":null };
        }
    }

    public void Dispose()
    {
        IStopListener? old;
        lock(sync) { disposed=true; old=local; local=null; remote=null; owner=null; }
        old?.Dispose();
    }
}
