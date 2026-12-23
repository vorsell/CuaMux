using CuaMux.Contracts;

namespace CuaMux.Manager;

internal sealed class PauseState
{
    public bool Paused {get;set;}
    public bool Reject {get;set;}
}

internal sealed partial class Scheduler
{
    private readonly PauseState global=new();
    public bool HasWork(Binding b)=>pending.Concat(active).Any(j=>j.Binding==b);
    public int Work(Func<string,bool> included)=>pending.Concat(active).Count(j=>included(j.Binding.Caller.Id));
    public void ForgetResults(Caller c)
    {
        foreach(var pair in done.Where(x=>x.Value.Owner.Key==c.Key).ToArray()) Forget(pair.Key);
    }
    public bool Blocks(Job job)=>job.Binding.Restrictions.Append(global).Any(x=>x.Paused && !job.Allowed.Contains(x));

    public object Clear(Func<Binding,bool> matches)
    {
        var waiting=pending.Where(j=>matches(j.Binding)).ToArray();
        foreach(var job in waiting) job.CancelReason??="CANCELLED";
        var running=active.Where(j=>matches(j.Binding)).ToArray();
        return new {cancelled=waiting.Length,inFlight=running.Length,submitted=running.Sum(j=>j.Submitted)};
    }

    public void Pause(bool paused,bool includeInput,Binding? session=null,string? backlog=null,string? current=null,
        Actor? owner=null,bool self=false)
    {
        var source=owner?.Individual??(self ? session!.Self : session?.Managed??global);
        source.Reject=paused && backlog is "reject" or "drain";
        source.Paused=paused && backlog!="drain";
        bool Matches(Job j)=>owner!=null ? j.Binding.Caller.Actor==owner : session==null || j.Binding==session;
        foreach(var job in pending.Where(Matches))
        {
            if(paused && backlog=="cancel") job.CancelReason??="CANCELLED";
            if(!job.Input) continue;
            if(source.Paused) job.Holds.Add(source);
            else if(includeInput) job.Holds.Remove(source);
        }
        foreach(var job in active.Where(Matches))
        {
            if(source.Paused && current=="finish") job.Allowed.Add(source);
            else job.Allowed.Remove(source);
            if(source.Paused && current=="cancel") job.CancelReason??="CANCELLED";
        }
    }
}

public sealed partial class Coordinator
{
    private bool MayReadReceipt(Caller caller,ClientCommand q,(string,string) key,string session)
    {
        if(q.All) return caller.Actor.Has(Rights.Runtime,Now);
        if(q.Mine==true) return key.Item1==caller.Id;
        if(q.Session!=null) return session==q.Session && (caller.Id==key.Item1 ||
            caller.Actor.Has(Rights.Runtime,Now) || caller.Actor.Has(Rights.Sessions,Now,session));
        return key==caller.Key;
    }

    private object History(Caller caller,ClientCommand q)
    {
        if(q.All) Require(caller.Actor,Rights.Runtime);
        return queue.History(caller,q,(key,session)=>MayReadReceipt(caller,q,key,session));
    }

    private Packet ManageQueue(Caller caller,ClientCommand q)
    {
        Protocol.Require(q.Epoch==null,"STALE_STOP");
        var actor=caller.Actor;
        bool runtime=actor.Has(Rights.Runtime,Now);
        if(q.All || q.Session==null && q.Mine!=true && q.Action!=CommandKind.ClearQueue) Require(actor,Rights.Runtime);
        bool mine=q.Mine==true || q.Action==CommandKind.ClearQueue && q.Session==null && !q.All;
        var b=q.Session==null ? null : registry.Sessions.FirstOrDefault(x=>x.Id==q.Session)
            ??throw new ProtocolException("SESSION_EXPIRED");
        bool self=b!=null && b.Caller.Actor==actor && !runtime && !actor.Has(Rights.Sessions,Now,b.Id);
        Protocol.Require(b==null || self || runtime || actor.Has(Rights.Sessions,Now,b.Id),"CONTROL_REQUIRED");
        if(q.Action==CommandKind.ClearQueue)
        {
            var result=queue.Clear(x=>mine ? x.Caller.Actor==actor : b==null || x==b);
            SweepJobs();
            Pump();
            return Packet.Ok(result);
        }
        queue.Pause(q.Action==CommandKind.Pause,q.IncludeInput,b,q.Pending,q.InFlight,mine?actor:null,self);
        SweepJobs();
        Pump();
        return Packet.Ok(Status(caller));
    }
}
