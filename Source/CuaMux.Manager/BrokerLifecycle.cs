using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private readonly IBroker? broker;
    private string? brokerGeneration;
    private long? brokerUntil;
    private bool startedOnce, elevatedReady, brokerClosing, releasing;
    private long lastUse;
    private Task closeTask=Task.CompletedTask;
    private CancellationTokenSource? launch;
    private bool Online=>!brokerClosing && brokerGeneration!=null && brokerGeneration==broker?.Generation;

    private async Task<Packet> PrestartAsync(Caller caller,CancellationToken token)
    {
        var version=caller.Actor.Access.Version;
        await EnsureBrokerAsync(caller,token);
        lock(sync)
        {
            if(!caller.Actor.Has(Rights.Runtime,Now) || caller.Actor.Access.Version!=version)
            {
                BeginClose();
                throw new ProtocolException("ACCESS_CHANGED");
            }
            return Packet.Ok(Status(caller));
        }
    }

    // Called under sync. Never wait for the secure desktop while holding the coordinator lock.
    private async Task EnsureBrokerAsync(Caller caller,CancellationToken token)
    {
        Protocol.Require(!worker.Simulated && broker!=null && cfg.Elevation.Enabled && journal.Healthy &&
            !queue.Stopped && !closing && !brokerClosing,"ELEVATION_UNAVAILABLE");
        if(Online) return;
        Protocol.Require(!switchingHotkey,"BUSY");
        Protocol.Require(launch==null,"BROKER_STARTING");
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
        launch=lifetime;
        try
        {
            journal.Write(new(Now,"Broker","Starting",caller.Id));
            Protocol.Require(journal.Healthy,"ELEVATION_UNAVAILABLE");
            await Task.Yield();
            await broker!.StartAsync(lifetime.Token);
            lock(sync)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                Protocol.Require(!closing && !queue.Stopped && !brokerClosing && cfg.Elevation.Enabled &&
                    broker.Generation!=null && journal.Healthy,"ELEVATION_UNAVAILABLE");
                brokerGeneration=broker.Generation;
                brokerUntil=cfg.Elevation.BrokerSeconds==0 ? null:Now+cfg.Elevation.BrokerSeconds*1000L;
                journal.Write(new(Now,"Broker","Online",caller.Id,Generation:brokerGeneration));
                Protocol.Require(journal.Healthy,"ELEVATION_UNAVAILABLE");
                startedOnce=true;
                if(cfg.Elevation.NotifyStartup) Notify(new("broker",caller.Id,null,null,null));
            }
        }
        catch
        {
            lock(sync)
            {
                journal.Write(new(Now,"Broker","StartFailed",caller.Id));
                if(!brokerClosing) BeginClose();
            }
            throw;
        }
        finally { lock(sync) launch=null; }
    }

    private void CancelLaunch() { if(launch!=null) _=launch.CancelAsync(); }

    private void BeginClose()
    {
        CancelLaunch();
        if(brokerClosing) return;
        foreach(var t in approvals.Entries.Where(t=>t.Kind==ApprovalKind.Elevation))
            approvals.End(t,Now,Decision.Revoked);
        bool live=brokerGeneration!=null || launch!=null || broker?.Generation!=null;
        brokerGeneration=null;
        brokerUntil=null;
        elevatedReady=false;
        if(broker==null || !live) return;
        brokerClosing=true;
        closeTask=Task.Run(async ()=>
        {
            bool success=false;
            try { await broker.CloseAsync(); success=true; }
            finally
            {
                lock(sync)
                {
                    brokerClosing=false;
                    journal.Write(new(Now,"Broker",success?"Closed":"CloseFailed"));
                }
            }
        });
    }

    private async Task<Packet> CloseBrokerAsync()
    {
        BeginClose();
        Sweep();
        await closeTask;
        return Packet.Ok(new {brokerOnline=false});
    }

    private void CheckGrants(long now)
    {
        if(brokerGeneration!=null && (!Online || brokerUntil<=now)) BeginClose();
        foreach(var t in approvals.Entries.Where(t=>t.Kind==ApprovalKind.Elevation))
        {
            if(t.OwnerVersion!=t.Owner.Actor.Access.Version || !journal.Healthy)
                approvals.End(t,now,Decision.Revoked);
            if(t.Session is {} b && b.Grant==t && t.State!=Decision.Active) ClearGrant(b,t);
        }
        if(Online && !releasing && elevatedReady && !queue.Stopped && now-lastUse>=cfg.Elevation.ExecutorIdleSeconds*1000L &&
            !approvals.Entries.Any(t=>t.Kind==ApprovalKind.Elevation && t.State is Decision.Activating or Decision.Active))
        {
            releasing=true;
            _=ReleaseWorkerAsync(brokerGeneration!);
        }
    }

    private async Task ReleaseWorkerAsync(string gen)
    {
        try
        {
            var reply=await broker!.SendAsync(gen,"idle",new(StepKind.Retire),new Deadline(6000),CancellationToken.None);
            lock(sync)
            {
                if(gen==brokerGeneration && reply.Result.Steps[0].Status==StepStatus.Completed)
                {
                    elevatedReady=false;
                    journal.Write(new(Now,"ElevatedWorker","Retired",Generation:gen));
                }
            }
        }
        catch(Exception) { lock(sync) journal.Write(new(Now,"ElevatedWorker","RetireFailed",Generation:gen)); }
        finally { lock(sync) {releasing=false; lastUse=Now;} }
    }

    private void ClearGrant(Binding b,Ticket t)
    {
        b.Grant=null;
        b.AuthorizationVersion++;
        trees.Forget(b);
        b.Snapshot=null;
        b.Tree=null;
        b.InvalidateFrame();
        b.Accessibility=null;
        queue.ForgetGrant(t);
        cache.Forget(b.Caller);
        if(t.BrokerGeneration!=null && t.BrokerGeneration==brokerGeneration) _=ForgetRemote(t);
    }

    private async Task ForgetRemote(Ticket t)
    {
        try
        {
            await broker!.SendAsync(t.BrokerGeneration!,t.Session!.Window,new(StepKind.Revoke,Grant:t.Id),
                new Deadline(3000),CancellationToken.None);
        }
        catch(Exception) { lock(sync) journal.Write(new(Now,"Revoke","RemoteUnavailable",t.Owner.Id,t.Session?.Id,t.Id)); }
    }
}
