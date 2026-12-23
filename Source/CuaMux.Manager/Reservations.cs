using CuaMux.Contracts;
namespace CuaMux.Manager;

// An unbound lease cannot be dispatched or carry a grant. Its first bind preserves the lease ID.
internal sealed partial class Registry
{
    private sealed class Reservation(Caller caller,long now,int seconds)
    {
        public string Id {get;}=Protocol.NewId();
        public Caller Caller=>caller;
        public int Seconds=seconds;
        public long Expires=now+seconds*1000L;
        public object Describe()=>new {session=Id,actor=Caller.Id,Caller.Actor.Name,Caller.Context,
            leaseSeconds=Seconds,Expires,bound=false};
    }
    private readonly Dictionary<(string,string),Reservation> reservations=[];

    public object Reserve(Caller c,long now,int seconds)
    {
        Protocol.Require(Count<512,"SESSION_LIMIT");
        var r=new Reservation(c,now,seconds);
        Protocol.Require(!sessions.ContainsKey(c.Key) && reservations.TryAdd(c.Key,r),"CONTEXT_BUSY");
        return r.Describe();
    }
    public object? ReservationAction(Caller caller,ClientCommand q,long now)
    {
        if(!reservations.TryGetValue(caller.Key,out var r) || q.Session!=null && r.Id!=q.Session) return null;
        if(q.Action==CommandKind.Release) reservations.Remove(caller.Key);
        if(q.Action==CommandKind.Heartbeat)
        {
            r.Seconds=q.LeaseSeconds??r.Seconds;
            r.Expires=now+r.Seconds*1000L;
        }
        return r.Describe();
    }
    public int ReleaseReservations(Caller caller)
    {
        var mine=reservations.Values.Where(r=>r.Caller.Id==caller.Id).ToArray();
        foreach(var r in mine) reservations.Remove(r.Caller.Key);
        return mine.Length;
    }
    public IEnumerable<object> Reserved(Caller c,bool all,long now)=>reservations.Values
        .Where(r=>r.Caller.Id==c.Id || all && c.Actor.Has(Rights.Read,now,r.Id)).Select(r=>r.Describe());

    public Binding Bind(Caller c,ClientCommand q,string window,string generation,long now)
    {
        if(!reservations.TryGetValue(c.Key,out var r) || r.Id!=q.Session || r.Expires<=now)
            throw new ProtocolException("SESSION_EXPIRED");
        var b=new Binding(c,window,generation,now,q.LeaseSeconds??r.Seconds,r.Id);
        sessions.Add(c.Key,b);
        reservations.Remove(c.Key);
        return b;
    }
}
