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
    public int ConnectionVersion {get;set;}
    public string? Name { get; set; }
    public Assignment Access { get; set; } = new(Rights.None, null, 0, 0);
    public long Seen { get; set; }
    public long LastActivity { get; set; }
    // A key has exactly one owner. Resolve templates only when replacing the grant.
    // Renewal preserves order, so the index always reads the current expiry from Items.
    private Dictionary<string,int>? itemIndex;
    public GrantedItem[] Items {get;private set;}=[];
    public string? Profile {get;private set;}
    public bool Assigned=>Access.Rights!=Rights.None || Items.Length>0;
    private GrantedItem? Find(string key,long now)
    {
        if(itemIndex==null || !itemIndex.TryGetValue(key,out int index)) return null;
        var item=Items[index];
        return item.Until>now?item:null;
    }
    public bool HasItem(string key,long now,string? session=null)=>Find(key,now) is {} item &&
        (item.Session==null || item.Session==session);
    public bool Any(Rights right,long now)=>Items.Length==0 ? Has(right,now,Access.Session) :
        Find(right.ToString(),now)!=null;
    public void ReplaceItems(GrantedItem[] items,string? profile)
    {
        Dictionary<string,int>? index=null;
        if(items.Length>0)
        {
            index=new(items.Length,StringComparer.Ordinal);
            for(int i=0;i<items.Length;i++) Protocol.Require(index.TryAdd(items[i].Key,i),"INVALID_GROUPS");
        }
        itemIndex=index;
        Items=items;
        Profile=items.Length==0?null:profile;
        Rights rights=Rights.None;
        foreach(var item in items)
            if(Enum.TryParse<Rights>(item.Key,out var r)) rights|=r;
        var scopes=items.Select(x=>x.Session).Distinct().ToArray();
        Access=new(rights,scopes.Length==1?scopes[0]:null,items.Length>0?items.Max(x=>x.Until):0,checked(Access.Version+1));
        Automatic=false;
        BlockAuto=true;
    }
    public void RenewAutomatic(long until)
    {
        if(Items.Length!=0) Items=Items.Select(x=>x with {Until=until}).ToArray();
        Access=Access with {Until=until};
    }
    public PauseState Individual {get;}=new();
    public bool Automatic { get; set; }
    public bool BlockAuto { get; set; }
    public Ticket? ReviewDelegation { get; set; }
    public bool Reviews(long now,string? scope,bool any=false)
    {
        if(any?Any(Rights.Review,now):Has(Rights.Review,now,scope)) return true;
        return ReviewDelegation is {State:Decision.Active} t && t.Until>now &&
            (any || t.ManagedSession==null || t.ManagedSession==scope);
    }
    public NoticeMode? Notification { get; set; }
    public bool Notified { get; set; }
    public bool Has(Rights right, long now, string? session = null) =>
        Items.Length!=0 ? HasItem(right.ToString(),now,session) : Access.Until > now && (Access.Session == null || Access.Session == session) &&
        Access.Rights.HasFlag(right);
}

public sealed class Caller
{
    internal Actor Actor { get; }
    internal string Context { get; }
    internal bool InspectOnly { get; init; }
    internal int ConnectionVersion {get;}
    internal Caller(Actor actor,string context)=>(Actor,Context,ConnectionVersion)=(actor,context,actor.ConnectionVersion);
    public string Id => Actor.Id;
    internal (string, string) Key => (Id, Context);
}

internal sealed class Binding(Caller caller, string target, string generation, long now, int seconds,string? reserved=null)
{
    public string Id { get; } = reserved??Protocol.NewId();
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
    public long FrameUntil {get;set;}=long.MaxValue;
    public long FrameRevision { get; private set; }
    public void InvalidateFrame()
    {
        Frame=null;
        FrameRevision++;
    }
    public PauseState Managed {get;}=new();
    public PauseState Self {get;}=new();
    public IEnumerable<PauseState> Restrictions=>[Managed,Self,Caller.Actor.Individual];
    public bool Paused=>Restrictions.Any(x=>x.Paused);
    public bool RejectNew=>Restrictions.Any(x=>x.Reject);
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
internal sealed partial class Registry
{
    private readonly Dictionary<string, Actor> actors = [];
    private readonly Dictionary<(string, string), Binding> sessions = [];
    private bool assigned;
    public Rights Enabled {get;set;}=~Rights.None;
    public IEnumerable<Binding> Sessions => sessions.Values;
    public IEnumerable<Actor> Actors => actors.Values;
    public int Count => sessions.Count+reservations.Count;
    public bool Bound(Func<string,bool> included)=>sessions.Keys.Concat(reservations.Keys).Any(k=>included(k.Item1));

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

    public (Caller Caller,ClientReady Ready) Rotate(Caller caller)
    {
        var actor=caller.Actor;
        string prior=actors.Single(x=>x.Value==actor).Key;
        string next=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        actors.Add(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(next))),actor);
        actors.Remove(prior);
        actor.ConnectionVersion++;
        return (new(actor,caller.Context),new(actor.Id,next));
    }

    public bool First(Actor actor, bool enabled, long now=0, ManagementSettings? policy=null, bool takeover=false,
        GroupDocument? groups=null)
    {
        if ((!takeover && assigned) || !enabled || actor.BlockAuto || actor.Assigned) return false;
        policy??=new();
        long until=policy.LeaseSeconds==0?long.MaxValue:now+policy.LeaseSeconds*1000L;
        GrantedItem[]? items=null;
        if(groups?.InitialProfile is {} id)
        {
            var profile=groups.Profiles.FirstOrDefault(p=>p.Id==id);
            if(profile==null) return false;
            // Automatic assignments never union a custom selection with the legacy defaults.
            items=groups.Groups.Where(g=>profile.Members.Contains(g.Id)).SelectMany(g=>g.Members
                .Where(k=>k switch {"Stop"=>policy.AllowStop,"Resume"=>policy.AllowResume,
                    "Review"=>policy.InitialReviewer,_=>true})
                .Select(k=>new GrantedItem(k,g.Id,null,until))).ToArray();
            if(items.Length==0 || takeover && !items.Any(i=>i.Key=="Runtime")) return false;
        }
        else if(!Enabled.HasFlag(Rights.Runtime)) return false;
        var owner=Actors.FirstOrDefault(a=>a.Has(Rights.Runtime,now));
        if(policy.ExclusiveSessions && (items?.Any(i=>i.Key=="Sessions")??true) &&
            Actors.Any(a=>a!=owner && a.Any(Rights.Sessions,now))) return false;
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
        if(items==null) Assign(actor,rights & Enabled,null,until);
        else
        {
            actor.ReplaceItems(items,groups!.InitialProfile);
            assigned=true;
        }
        actor.Automatic=true;
        actor.LastActivity=now;
        return true;
    }

    public static void Activity(Actor actor,long now,ManagementSettings policy)
    {
        actor.LastActivity=now;
        if(actor.Automatic && policy.RenewOnActivity && policy.LeaseSeconds>0 && actor.Access.Until>now)
            actor.RenewAutomatic(now+policy.LeaseSeconds*1000L);
    }

    public bool Conflicts(Actor actor,string? scope,long now)=>Actors.Any(a=>a!=actor &&
        (scope==null ? a.Any(Rights.Sessions,now) : a.Has(Rights.Sessions,now,scope)));

    public void Assign(Actor actor, Rights rights, string? session, long until)
    {
        Protocol.Require((rights & ~Enabled)==0,"PERMISSION_DISABLED");
        if (rights.HasFlag(Rights.Runtime))
        {
            Protocol.Require(session == null && !Actors.Any(a => a != actor && a.Access.Rights.HasFlag(Rights.Runtime)),
                "CONTROL_BUSY");
            assigned = true;
        }
        if (session != null) Protocol.Require(Sessions.Any(x => x.Id == session), "SESSION_EXPIRED");
        if(actor.Items.Length!=0) actor.ReplaceItems([],null);
        actor.Automatic=false;
        actor.BlockAuto=rights==Rights.None;
        actor.Access = rights==Rights.None
            ? new(Rights.None,null,0,checked(actor.Access.Version+1))
            : new(rights,session,until,checked(actor.Access.Version+1));
    }

    public Binding Acquire(Caller caller, string window, string generation, long now, int seconds)
    {
        Protocol.Require(Count < 512, "SESSION_LIMIT");
        Protocol.Require(!reservations.ContainsKey(caller.Key),"CONTEXT_BUSY");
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
        foreach(var r in reservations.Values.Where(r=>r.Expires<=now).ToArray()) reservations.Remove(r.Caller.Key);
        foreach (var a in actors.Values)
            if(a.Items.Any(x=>x.Until<=now)) a.ReplaceItems(a.Items.Where(x=>x.Until>now).ToArray(),a.Profile);
            else if (a.Access.Rights != Rights.None && a.Access.Until <= now) Assign(a, Rights.None, null, 0);
        foreach (var entry in actors.Where(p => p.Value.Seen + 86400000 < now && !p.Value.Assigned &&
            !p.Value.Reviews(now,null,true) && !Sessions.Any(x => x.Caller.Actor == p.Value) && !reservations.Values.Any(r=>r.Caller.Actor==p.Value)).ToArray()) actors.Remove(entry.Key);
    }
}
