using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private readonly Trees trees=new();
    private readonly Dictionary<string,(AxSummary Summary,long Expires)> summaries=[];
    private readonly Dictionary<string,Task<Packet>> probes=[];
    private void Invalidate(string window,bool image)
    {
        trees.Invalidate(window);
        summaries.Remove(window);
        foreach(var b in registry.Sessions.Where(x=>x.Window==window))
        {
            if(image) b.InvalidateFrame();
            b.Accessibility=null;
        }
    }
    private void PublishPending(Binding source)
    {
        foreach(var b in registry.Sessions.Where(x=>x.Window==source.Window && x.Generation==source.Generation))
            b.Accessibility=new("pending","unknown",0);
    }
    private void Publish(Binding source,AxSummary summary)
    {
        if(!registry.Live(source,Now)) return;
        if(source.Elevated || source.Grant!=null) {source.Accessibility=summary;return;}
        summaries[source.Window]=(summary,summary.State=="available"?long.MaxValue:Now+30000);
        foreach(var b in registry.Sessions.Where(x=>x.Window==source.Window && x.Generation==source.Generation))
            b.Accessibility=summary;
    }
    private async Task<Packet> AutoProbe(Binding b,ClientCommand q,CancellationToken token)
    {
        int epoch=queue.Epoch;
        var mode=q.ProbeMode??cfg.Desktop.ProbeMode;
        if(worker.Simulated || b.Elevated || mode==ProbeMode.Off) return Packet.Ok(b.Describe());
        // A silent probe must not create a pending approval or disclose a cached tree summary.
        if(OperationPolicy.Pick(cfg,[new(ActionKind.Probe)])!=ActionPolicy.Direct)
        {
            b.Accessibility=new("skipped","unknown",0);
            return Packet.Ok(b.Describe());
        }
        if(summaries.TryGetValue(b.Window,out var previous) && previous.Expires>Now)
        {
            b.Accessibility=previous.Summary;
            return Packet.Ok(b.Describe());
        }
        b.Accessibility=new("pending","unknown",0);
        if(!probes.TryGetValue(b.Window,out var pending))
        {
            if (registry.Sessions.Any(s=>s.Window==b.Window && s.Snapshot!=null))
            {
                b.Accessibility=new("skipped","unknown",0);
                return Packet.Ok(b.Describe());
            }
            try
            {
                var probe=new ClientCommand(CommandKind.Run,Session:b.Id,TimeoutMs:cfg.Desktop.ProbeTimeoutMs,
                    Steps:[new(ActionKind.Probe)]);
                pending=Submit(b.Caller,probe,CancellationToken.None);
                probes[b.Window]=pending;
                _=ObserveProbe(b,pending);
            }
            catch(ProtocolException)
            {
                b.Accessibility=new("skipped","unknown",0);
                return Packet.Ok(b.Describe());
            }
        }
        var ms=mode==ProbeMode.Sync ? Math.Min(cfg.Desktop.ProbeTimeoutMs,Math.Max(0,q.TimeoutMs-100)) :
            cfg.Desktop.ProbeWaitMs;
        await Task.WhenAny(pending,Task.Delay(ms,token));
        lock(sync)
        {
            Protocol.Require(!closing && !queue.Stopped && epoch==queue.Epoch,"STOPPED");
            return Packet.Ok(b.Describe());
        }
    }
    private async Task ObserveProbe(Binding b,Task<Packet> pending)
    {
        var outcome=await pending;
        lock(sync)
        {
            if(probes.GetValueOrDefault(b.Window)!=pending) return;
            probes.Remove(b.Window);
            if(!outcome.Reply.Ok)
            {
                var reason=outcome.Reply.Code switch
                {
                    "DEADLINE_EXPIRED" or "Deadline"=>"timeout",
                    "PermissionRequired" or "AccessDenied"=>"permissionRequired",
                    _=>"unknown"
                };
                foreach(var s in registry.Sessions.Where(s=>s.Window==b.Window && s.Accessibility?.State=="pending"))
                    s.Accessibility=new(reason,"unknown",0);
            }
        }
    }

    private async Task<Packet> RefreshInfo(Caller c,Binding b,ClientCommand q,CancellationToken token)
    {
        int epoch=queue.Epoch;
        var windows=await worker.ListAsync(new Deadline(q.TimeoutMs),token);
        lock(sync)
        {
            Protocol.Require(!closing && !queue.Stopped && epoch==queue.Epoch,"STOPPED");
            Protocol.Require(registry.Live(b,Now) && b.Generation==worker.Generation,"SESSION_EXPIRED");
            var current=windows.FirstOrDefault(w=>w.Id==b.Window)?.Details;
            if(current==null) { Drop(b,"TargetChanged"); throw new ProtocolException("STALE_TARGET"); }
            if(current.Bounds!=b.Details?.Bounds || current.Dpi!=b.Details?.Dpi || current.State!=b.Details?.State)
                Invalidate(b.Window,true);
            b.Details=current;
            return Format(c,q,b.Describe());
        }
    }

    private Task<Packet> ReadTree(Caller c,ClientCommand q,CancellationToken token)
    {
        var b=registry.Require(c,q.Session,Now);
        int epoch=queue.Epoch;
        var version=b.AuthorizationVersion;
        var read=trees.Read(b,q,Now,out var valid);
        return Task.Run(()=>
        {
            var view=read();
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                Sweep();
                Protocol.Require(!closing && !queue.Stopped && !queue.Locked && epoch==queue.Epoch && b.AuthorizationVersion==version && registry.Live(b,Now),"STALE_TARGET");
                Protocol.Require(valid(),"STALE_REFERENCE");
                return Format(c,q,view);
            }
        },token);
    }

    private async Task<Packet> AfterProbe(Caller c,ClientCommand q,Task<Packet> previous,long expires,CancellationToken token,CancellationToken disconnected)
    {
        int epoch=queue.Epoch;
        await previous.WaitAsync(token);
        Task<Packet> next;
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            Protocol.Require(epoch==queue.Epoch && !queue.Stopped,"STOPPED");
            var remaining=(int)Math.Max(0,expires-Environment.TickCount64);
            Protocol.Require(remaining>0 && !closing,"DEADLINE_EXPIRED");
            next=Submit(c,q with { TimeoutMs=remaining },token,disconnected);
        }
        return await next;
    }
}
