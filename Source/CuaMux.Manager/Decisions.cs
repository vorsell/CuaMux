using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed record ElevationNotice(string Kind,string Actor,string? Session,string? Grant,ActionKind? Operation);

public sealed partial class Coordinator
{
    private readonly Action<ElevationNotice>? elevationNotice;
    private readonly Queue<ElevationNotice> notices=new();
    private void Notify(ElevationNotice n)
    {
        if(notices.Count>=128) notices.Dequeue();
        notices.Enqueue(n);
        if(elevationNotice!=null) _=Task.Run(()=>{try{elevationNotice(n);}catch(Exception){/* UI failure cannot change a decision. */}});
    }
    private Packet Notices(Caller caller,ClientCommand q)
    {
        var b=q.Session==null?null:registry.Require(caller,q.Session,Now);
        if(q.Notification is {} mode)
        {
            if(b!=null)b.Notification=mode;
            else caller.Actor.Notification=mode;
        }
        return Packet.Ok(new {minimum=cfg.Elevation.MinimumNotification,
            items=notices.Where(x=> (x.Actor==caller.Id || caller.Actor.Has(Rights.Runtime,Now)) &&
                (b==null || x.Session==b.Id)).ToArray()});
    }

    private void Charge(Ticket t,ClientStep step)
    {
        var b=t.Session!;
        var actor=t.Owner.Actor;
        --t.Remaining;
        lastUse=Now;
        journal.Write(new(Now,"ElevatedStep",step.Action.ToString(),actor.Id,b.Id,t.Id,Generation:t.BrokerGeneration));
        var mode=b.Notification??actor.Notification??cfg.Elevation.Notification;
        if(mode<cfg.Elevation.MinimumNotification) mode=cfg.Elevation.MinimumNotification;
        if(mode==NoticeMode.Always || mode==NoticeMode.Grant && !t.Notified || mode==NoticeMode.First && !actor.Notified)
        {
            Notify(new("operation",actor.Id,b.Id,t.Id,step.Action));
            actor.Notified=t.Notified=true;
        }
    }

    private Packet Revoke(Caller caller,ClientCommand q)
    {
        var t=approvals.Get(q.Id!);
        Protocol.Require(t.Owner.Key==caller.Key || caller.Actor.Has(Rights.Runtime,Now) ||
            t.Kind==ApprovalKind.Elevation && caller.Actor.Has(Rights.Sessions,Now,t.Session?.Id),"CONTROL_REQUIRED");
        Protocol.Require(q.Version==null || q.Version==t.Version,"STALE_REQUEST");
        Protocol.Require(t.State==Decision.Active || t.Waiting,"REQUEST_CLOSED");
        if(t.Kind==ApprovalKind.Management && t.State==Decision.Active && t.AssignmentVersion==t.Owner.Actor.Access.Version)
            registry.Assign(t.Owner.Actor,Rights.None,null,0);
        approvals.End(t,Now,Decision.Revoked);
        journal.Write(new(Now,"Revoke","Applied",caller.Id,t.Session?.Id,t.Id));
        Sweep();
        return Packet.Ok(t.Summary(Now));
    }

    // This entry point stays internal to the trusted host. No client field can select User as a source.
    internal Task<Packet> DecideFromPanelAsync(ClientCommand q,CancellationToken token=default)
    {
        lock(sync)
        {
            q.Validate();
            Sweep();
            Protocol.Require(life.Panel && q.Action==CommandKind.Review && !closing && !queue.Stopped,"REVIEW_DENIED");
            return DecideAsync(approvals.Get(q.Id!).Owner,q,token,true);
        }
    }

    private async Task<Packet> DecideAsync(Caller caller,ClientCommand q,CancellationToken token,bool panel=false)
    {
        Ticket t;
        if(q.Action==CommandKind.Request)
        {
            var binding=q.Kind==ApprovalKind.Elevation ? registry.Require(caller,q.Session,Now):null;
            if(binding!=null && !worker.Simulated)
                Protocol.Require(broker!=null && binding.Match!=null && !queue.Locked,"ELEVATION_UNAVAILABLE");
            t=approvals.Request(caller,binding,q,cfg,Now,!worker.Simulated,!worker.Simulated && !startedOnce);
            // Repeated requests return the original ticket. Only its first decision can activate it.
            if(t.State==Decision.Activating && t.Started) return Packet.Ok(t.Summary(Now));
        }
        else
        {
            var current=approvals.Get(q.Id!);
            var source=panel?ApprovalSource.User:q.Action==CommandKind.Review?ApprovalSource.Reviewer:ApprovalSource.Caller;
            if(source==ApprovalSource.Caller) Protocol.Require(current.Owner.Key==caller.Key,"REVIEW_DENIED");
            t=approvals.Decide(current.Id,panel?null:caller.Actor,source,q.Deny || q.Action==CommandKind.Withdraw,
                Now,!worker.Simulated && current.Kind==ApprovalKind.Elevation,q);
        }
        approvals.Sweep(cfg,Now);
        if(t.State!=Decision.Activating) return Packet.Ok(t.Summary(Now));
        t.Started=true;
        var b=t.Session!;
        try
        {
            Protocol.Require(!releasing && !queue.Locked,"UNAVAILABLE");
            using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(token);
            lifetime.CancelAfter((int)Math.Max(0,t.Deadline-Now));
            await EnsureBrokerAsync(caller,lifetime.Token);
            // The UAC secure desktop can briefly outlast the launch reply.
            while(true)
            {
                lock(sync)
                {
                    Protocol.Require(!closing && !queue.Stopped && t.State==Decision.Activating,"REQUEST_CLOSED");
                    if(!queue.Locked) break;
                }
                await Task.Delay(100,lifetime.Token);
            }
            var available=await worker.ListAsync(new Deadline((int)Math.Clamp(t.Deadline-Now,1,15000)),lifetime.Token);
            Task<Reply> authorizing;
            lock(sync)
            {
                Sweep();
                RequireCurrent(t);
                Protocol.Require(available.Any(w=>w.Id==b.Window && w.Match==t.WindowMatch),"STALE_TARGET");
                t.BrokerGeneration=brokerGeneration;
                var permit=new Permit(t.Owner.Id,b.Id,t.WindowMatch!,t.Abilities,t.Operations,t.Seconds);
                journal.Write(new(Now,"Grant","Authorizing",t.Owner.Id,b.Id,t.Id,Generation:brokerGeneration));
                Protocol.Require(journal.Healthy,"ELEVATION_UNAVAILABLE");
                authorizing=broker!.SendAsync(brokerGeneration!,b.Window,new(StepKind.Authorize,Grant:t.Id,Permit:permit),
                    new Deadline((int)Math.Clamp(t.Deadline-Now,1,15000)),lifetime.Token);
            }
            var reply=await authorizing;
            lock(sync)
            {
                Sweep();
                lifetime.Token.ThrowIfCancellationRequested();
                RequireCurrent(t);
                Protocol.Require(t.BrokerGeneration==brokerGeneration,"BROKER_OFFLINE");
                if(reply.Result.Steps[0].Error is {} failure) throw new ProtocolException(failure.ToString());
                elevatedReady=true;
                lastUse=Now;
                approvals.Activate(t,Now);
                b.Grant=t;
                b.AuthorizationVersion++;
                return Packet.Ok(t.Summary(Now));
            }
        }
        catch
        {
            lock(sync)
            {
                approvals.End(t,Now,t.Deadline<=Now?Decision.Expired:Decision.Cancelled);
                if(t.BrokerGeneration!=null && t.BrokerGeneration==brokerGeneration) _=ForgetRemote(t);
            }
            throw;
        }
    }

    private void RequireCurrent(Ticket t)
    {
        Protocol.Require(t.State==Decision.Activating && t.Deadline>Now && !queue.Stopped &&
            !closing && !queue.Locked && Online && cfg.Elevation.Enabled && journal.Healthy &&
            t.Session is {} b && b.Grant==null && registry.Live(b,Now) && b.Generation==worker.Generation &&
            t.OwnerVersion==b.Caller.Actor.Access.Version && b.Match==t.WindowMatch,"REQUEST_CLOSED");
    }
}
