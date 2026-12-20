using System.Security.Cryptography;
using System.Text;
using CuaMux.Contracts;

namespace CuaMux.Manager;

[Flags]
public enum Rights { None = 0, Read = 1, Sessions = 2, Runtime = 4, Review = 8, Stop = 16, Resume = 32, Gui = 64 }

internal sealed record Assignment(Rights Rights, string? Session, long Until, int Version);
internal sealed class Actor(string owner)
{
    public string Id { get; } = Protocol.NewId();
    public string Owner { get; } = owner;
    public string? Name { get; set; }
    public Assignment Access { get; set; } = new(Rights.None, null, 0, 0);
    public long Seen { get; set; }
    public long LastActivity { get; set; }
    public bool Automatic { get; set; }
    public bool BlockAuto { get; set; }
    public Ticket? ReviewDelegation { get; set; }
    public bool Reviews(long now,string? scope,bool any=false)
    {
        if(Has(Rights.Review,now,any?Access.Session:scope)) return true;
        return ReviewDelegation is {State:Decision.Active} t && t.Until>now &&
            (any || t.ManagedSession==null || t.ManagedSession==scope);
    }
    public NoticeMode? Notification { get; set; }
    public bool Notified { get; set; }
    public bool Has(Rights right, long now, string? session = null) =>
        Access.Until > now && (Access.Session == null || Access.Session == session) &&
        Access.Rights.HasFlag(right);
}

public sealed class Caller
{
    internal Actor Actor { get; }
    internal string Context { get; }
    internal bool InspectOnly { get; init; }
    internal Caller(Actor actor, string context) => (Actor, Context) = (actor, context);
    public string Id => Actor.Id;
    internal (string, string) Key => (Id, Context);
}

internal sealed class Binding(Caller caller, string target, string generation, long now, int seconds)
{
    public string Id { get; } = Protocol.NewId();
    public Caller Caller { get; } = caller;
    public string Window { get; } = target;
    public string Generation { get; } = generation;
    public int Ttl { get; private set; } = seconds;
    public long Expires { get; private set; } = now + seconds * 1000L;
    public string? Snapshot { get; set; }
    public object? Tree { get; set; }
    public WindowInfo? Details { get; set; }
    public AxSummary? Accessibility { get; set; }
    public FrameInfo? Frame { get; set; }
    public bool Paused { get; set; }
    public bool Elevated { get; set; }
    public string? Match { get; set; }
    public Ticket? Grant { get; set; }
    public int AuthorizationVersion { get; set; }
    public NoticeMode? Notification { get; set; }
    public void Renew(long time, int? seconds)
    {
        Ttl = seconds ?? Ttl;
        Expires = time + Ttl * 1000L;
    }

    public object Describe() => new { session = Id, actor = Caller.Id, Caller.Actor.Name, Caller.Context,
        target = Window, Generation, Expires, leaseSeconds = Ttl, snapshot = Snapshot, Paused,
        Details, Accessibility, frame = Frame?.Id, Elevated, grantId=Grant?.Id, remaining=Grant?.Remaining };
}

// Called under the manager lock. A label is never consulted when granting access.
internal sealed class Registry
{
    private readonly Dictionary<string, Actor> actors = [];
    private readonly Dictionary<(string, string), Binding> sessions = [];
    private bool assigned;
    public IEnumerable<Binding> Sessions => sessions.Values;
    public IEnumerable<Actor> Actors => actors.Values;
    public int Count => sessions.Count;

    public (Caller Caller, ClientReady Ready) Open(ClientOpen open, long now)
    {
        open.Validate();
        if (open.InspectOnly)
        {
            var transient = new Actor(open.Owner);
            return (new Caller(transient, open.Context) { InspectOnly = true }, new(transient.Id));
        }
        string? fresh = null;
        if (open.Credential == null) fresh = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(open.Credential ?? fresh!)));
        if (fresh != null)
        {
            Protocol.Require(actors.Count < 512, "ACTOR_LIMIT");
            actors.Add(digest, new(open.Owner));
        }
        if (!actors.TryGetValue(digest, out var actor) || actor.Owner != open.Owner)
            throw new ProtocolException("STALE_CREDENTIAL");
        actor.Name = open.Name ?? actor.Name;
        actor.Seen = now;
        return (new(actor, open.Context), new(actor.Id, fresh));
    }

    public bool First(Actor actor, bool enabled, long now=0, ManagementSettings? policy=null, bool takeover=false)
    {
        if ((!takeover && assigned) || !enabled || actor.BlockAuto || actor.Access.Rights!=Rights.None) return false;
        policy??=new();
        var owner=Actors.FirstOrDefault(a=>a.Has(Rights.Runtime,now));
        if(policy.ExclusiveSessions && Actors.Any(a=>a!=owner && a.Access.Until>now &&
            a.Access.Rights.HasFlag(Rights.Sessions))) return false;
        if(owner!=null)
        {
            if(!takeover || !owner.Automatic || policy.TakeoverIdleSeconds==0 ||
                now-owner.LastActivity<policy.TakeoverIdleSeconds*1000L) return false;
            Assign(owner,Rights.None,null,0);
        }
        var rights=Rights.Runtime|Rights.Sessions|Rights.Read;
        if(policy.AllowStop) rights|=Rights.Stop;
        if(policy.AllowResume) rights|=Rights.Resume;
        if(policy.InitialReviewer) rights|=Rights.Review;
        Assign(actor,rights,null,policy.LeaseSeconds==0?long.MaxValue:now+policy.LeaseSeconds*1000L);
        actor.Automatic=true;
        actor.LastActivity=now;
        return true;
    }

    public static void Activity(Actor actor,long now,ManagementSettings policy)
    {
        actor.LastActivity=now;
        if(actor.Automatic && policy.RenewOnActivity && policy.LeaseSeconds>0 && actor.Access.Until>now)
            actor.Access=actor.Access with {Until=now+policy.LeaseSeconds*1000L};
    }

    public bool Conflicts(Actor actor,string? scope,long now)=>Actors.Any(a=>a!=actor && a.Access.Until>now &&
        a.Access.Rights.HasFlag(Rights.Sessions) && (scope==null || a.Access.Session==null || a.Access.Session==scope));

    public void Assign(Actor actor, Rights rights, string? session, long until)
    {
        if (rights.HasFlag(Rights.Runtime))
        {
            Protocol.Require(session == null && !Actors.Any(a => a != actor && a.Access.Rights.HasFlag(Rights.Runtime)),
                "CONTROL_BUSY");
            assigned = true;
        }
        if (session != null) Protocol.Require(Sessions.Any(x => x.Id == session), "SESSION_EXPIRED");
        actor.Automatic=false;
        actor.BlockAuto=rights==Rights.None;
        actor.Access = new(rights, session, until, checked(actor.Access.Version + 1));
    }

    public Binding Acquire(Caller caller, string window, string generation, long now, int seconds)
    {
        Protocol.Require(sessions.Count < 512, "SESSION_LIMIT");
        var s = new Binding(caller, window, generation, now, seconds);
        Protocol.Require(sessions.TryAdd(caller.Key, s), "CONTEXT_BUSY");
        return s;
    }

    public Binding Require(Caller caller, string? id, long now, bool manage = false)
    {
        var session = sessions.GetValueOrDefault(caller.Key);
        if (manage && id != null && caller.Actor.Has(Rights.Sessions, now, id))
            session = Sessions.FirstOrDefault(s => s.Id == id);
        if (session == null || session.Expires <= now || (id != null && session.Id != id))
            throw new ProtocolException("SESSION_EXPIRED");
        return session;
    }

    public bool Live(Binding b, long now) => b.Expires > now && sessions.GetValueOrDefault(b.Caller.Key) == b;
    public void Remove(Binding s) => sessions.Remove(s.Caller.Key);
    public void Sweep(long now)
    {
        foreach (var a in actors.Values)
            if (a.Access.Rights != Rights.None && a.Access.Until <= now) Assign(a, Rights.None, null, 0);
        foreach (var entry in actors.Where(p => p.Value.Seen + 86400000 < now && p.Value.Access.Rights == Rights.None &&
            !p.Value.Reviews(now,null,true) && !Sessions.Any(x => x.Caller.Actor == p.Value)).ToArray()) actors.Remove(entry.Key);
    }
}
