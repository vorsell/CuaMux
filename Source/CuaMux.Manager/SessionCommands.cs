using CuaMux.Contracts;
using CuaMux.Transport;
namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    // Called under sync after an exact catalog match. Never drop the old target on a failed lookup.
    private Binding Attach(Caller c,ClientCommand q,Window target,string generation)
    {
        if(q.Elevated) Protocol.Require(cfg.Elevation.Enabled && broker!=null && target.Match!=null,"ELEVATION_UNAVAILABLE");
        if(!worker.Simulated && !q.Elevated && target.Details?.Privilege!=Privilege.Standard)
            throw new ProtocolException("PERMISSION_REQUIRED");
        int seconds=q.LeaseSeconds??cfg.LeaseSeconds;
        if(q.Action==CommandKind.Rebind)
        {
            var old=registry.Require(c,q.Session,Now);
            Protocol.Require(old.Window!=target.Id,"SAME_WINDOW");
            Protocol.Require(!queue.HasWork(old),"BUSY");
            seconds=q.LeaseSeconds??old.Ttl;
            Drop(old,"Rebound");
            cache.Forget(c);
            queue.ForgetResults(c);
        }
        var bound=q.Action==CommandKind.Bind ? registry.Bind(c,q,target.Id,generation,Now) :
            registry.Acquire(c,target.Id,generation,Now,seconds);
        bound.Details=target.Details;
        bound.Match=target.Match;
        bound.Elevated=q.Elevated;
        journal.Write(new(Now,"Lease","Created",c.Id,bound.Id));
        return bound;
    }

    private Packet SessionCommand(Caller c,ClientCommand q)
    {
        if(q.Action==CommandKind.Reserve)
        {
            life.Activity(Now);
            return Packet.Ok(registry.Reserve(c,Now,q.LeaseSeconds??cfg.LeaseSeconds));
        }
        if(q.Action==CommandKind.Sessions)
        {
            bool Read(string? id)=>c.Actor.Has(Rights.Read,Now,id);
            Protocol.Require(!q.All || c.Actor.Any(Rights.Read,Now),"CONTROL_REQUIRED");
            var list=registry.Sessions.Where(s=>s.Caller.Id==c.Id || q.All && Read(s.Id)).Select(s=>s.Describe())
                .Concat(registry.Reserved(c,q.All,Now)).ToArray();
            return Format(c,q,list);
        }
        if(q is {Action:CommandKind.Release,All:true})
        {
            var mine=registry.Sessions.Where(s=>s.Caller.Id==c.Id).ToArray();
            foreach(var item in mine) Drop(item,"Released");
            return Packet.Ok(new {released=mine.Length+registry.ReleaseReservations(c)});
        }
        if(q.Action is CommandKind.Info or CommandKind.Release or CommandKind.Heartbeat &&
            registry.ReservationAction(c,q,Now) is {} reservation) return Format(c,q,reservation);
        if(q.Action==CommandKind.Owner && q.Session==null && !registry.Sessions.Any(x=>x.Caller.Key==c.Key))
            return Format(c,q,new {actor=c.Id,c.Context,owners=Array.Empty<object>()});
        var b=registry.Require(c,q.Session,Now,q.Action is CommandKind.Release or CommandKind.Heartbeat);
        if(q.Action==CommandKind.Owner)
        {
            var owners=registry.Sessions.Where(s=>s.Window==b.Window &&
                (s.Caller.Id==c.Id || c.Actor.Has(Rights.Read,Now,s.Id)))
                .Select(s=>new {session=s.Id,actor=s.Caller.Id,s.Caller.Actor.Name,s.Caller.Context,s.Expires}).ToArray();
            return Format(c,q,new {actor=c.Id,c.Context,windowId=b.Window,owners});
        }
        if(q.Action==CommandKind.Heartbeat) b.Renew(Now,q.LeaseSeconds);
        if(q.Action==CommandKind.Release) Drop(b,"Released");
        return Format(c,q,b.Describe());
    }
}
