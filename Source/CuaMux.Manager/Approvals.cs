using CuaMux.Contracts;

namespace CuaMux.Manager;

internal enum Decision { Pending, Activating, Active, Denied, Expired, Cancelled, Revoked, Exhausted }
internal enum ApprovalSource { Caller, Reviewer, User, Policy }

internal sealed class Ticket(Caller owner, ApprovalKind kind, Binding? binding, ReviewMode mode,
    long now, long deadline, int seconds, int operations)
{
    public string? Fingerprint {get;init;}
    public string? Operation {get;init;}
    public bool Submitted {get;set;}
    public ActionPolicy Required {get;init;}
    public string Id { get; } = Protocol.NewId();
    public Caller Owner => owner;
    public Binding? Session => binding;
    public ApprovalKind Kind => kind;
    public ReviewMode Mode { get; set; } = mode;
    public long Created => now;
    public long Deadline => deadline;
    public int Seconds { get; set; }=seconds;
    public int Operations { get; set; }=operations;
    public int Remaining { get; set; }=operations;
    public Ability[] Abilities { get; set; }=[];
    public string? BrokerGeneration { get; set; }
    public int Version { get; set; }
    public int OwnerVersion { get; }=owner.Actor.Access.Version;
    public int AssignmentVersion { get; set; }
    public bool Notified { get; set; }
    public bool Started { get; set; }
    public string? ManagedSession { get; init; }
    public bool ExclusiveSessions { get; init; }
    public string? WindowMatch { get; }=binding?.Match;
    public long Until { get; set; }
    public Decision State { get; set; }
    public bool Waiting => State is Decision.Pending or Decision.Activating;
    public long? Reminded { get; set; }

    public object Summary(long now) => new { requestId = Id, Operation, actor = owner.Id, owner.Actor.Name, session = binding?.Id??ManagedSession,
        target=binding?.Window, pid=binding?.Details?.Pid, app=binding?.Details?.App, Abilities, Version,
        remainingOperations=State==Decision.Active?Remaining:0,
        remainingSeconds=Math.Max(0,((Waiting?Deadline:State==Decision.Active?Until:0)-now+999)/1000),
        Kind, Mode, State, requestExpires = Deadline, durationSeconds = Seconds, maxOperations = Operations,
        until = Until, next = State == Decision.Pending ? Mode switch
        {
            ReviewMode.TwoStep => "askUserThenConfirm", ReviewMode.Dialog => "openPanel", _ => "waitForReview"
        } : State==Decision.Active?"execute":State==Decision.Activating?"waitForActivation":null };
}

public sealed record Reminder(int Count, bool Windows, bool Sound, bool Show, bool Focus);
internal sealed class Approvals(Registry registry, IAudit audit, Action<Reminder> notify)
{
    private readonly Dictionary<string, Ticket> entries = [];
    private TaskCompletionSource changed = NewSignal();
    private long? lastReminder;
    private bool visible,dirty=true;
    private long? nextReminder;
    private ReminderSettings? previousSettings;
    internal Action<long?>? Schedule { get; init; }
    internal Action? Updated { get; init; }
    internal long? NextReminder=>nextReminder;
    public bool Focused { get; set; }
    public bool Waiting => entries.Values.Any(t => t.Waiting);
    public Task Changed => changed.Task;
    public IEnumerable<Ticket> Entries=>entries.Values;
    public Ticket Get(string id)=>entries.GetValueOrDefault(id)??throw new ProtocolException("REQUEST_NOT_FOUND");
    public void Signal() {dirty=true;changed.TrySetResult();changed=NewSignal();}
    public void End(Ticket t,long now,Decision why)
    {
        if(t.Waiting || t.State==Decision.Active) Change(t,why,now);
    }
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Change(Ticket t, Decision state, long now, ApprovalSource? source = null, Actor? by = null)
    {
        if(t.Kind==ApprovalKind.Reviewer && state!=Decision.Active && t.Owner.Actor.ReviewDelegation==t)
            t.Owner.Actor.ReviewDelegation=null;
        t.State = state;
        t.Version++;
        Updated?.Invoke();
        audit.Write(new(now, "Approval", state.ToString(), by?.Id ?? t.Owner.Id, t.Session?.Id, t.Id,
            Source: source?.ToString()));
        Signal();
    }

    internal static bool CanReview(Actor actor, Ticket t, long now) =>
        t.Kind!=ApprovalKind.Reviewer && actor != t.Owner.Actor && actor.Reviews(now,t.Session?.Id??t.ManagedSession);

    public object[] List(Caller caller, long now, bool pendingOnly) =>
        entries.Values.Where(t => pendingOnly
            ? t.State == Decision.Pending && t.Mode == ReviewMode.Reviewer && CanReview(caller.Actor, t, now)
            : t.Owner.Key == caller.Key || CanReview(caller.Actor, t, now))
            .Select(t => t.Summary(now)).ToArray();

    public Ticket Request(Caller caller, Binding? session, ClientCommand q, Settings cfg, long now,
        bool defer=false,bool first=false)
    {
        var kind = q.Kind!.Value;
        bool high = kind == ApprovalKind.Elevation;
        Protocol.Require(!high || (cfg.Elevation.Enabled && audit.Healthy && session != null), "ELEVATION_UNAVAILABLE");
        int seconds = q.DurationSeconds ?? (high ? cfg.Elevation.Grant.DefaultDurationSeconds : 1800);
        int operations = high ? q.MaxOperations ?? cfg.Elevation.Grant.DefaultMaxOperations : 0;
        if(!high && q.Session!=null)
            Protocol.Require(registry.Sessions.Any(b=>b.Id==q.Session && registry.Live(b,now)),"SESSION_EXPIRED");
        var limits=cfg.Elevation.Grant;
        Ability[] abilities=high?(q.Abilities??limits.DefaultAbilities).Order().ToArray():[];
        if(high)
        {
            Protocol.Require(abilities.All(limits.AllowedAbilities.Contains) && seconds<=limits.MaxSeconds &&
                operations<=limits.MaxOperations,"SCOPE_DENIED");
            Protocol.Require(session!.Grant==null,"ALREADY_GRANTED");
        }
        var current = entries.Values.FirstOrDefault(t => t.Waiting && t.Owner.Key == caller.Key && t.Kind == kind);
        if (current != null)
        {
            Protocol.Require(current.Seconds == seconds && current.Operations == operations && current.Session == session && (high || current.ManagedSession==q.Session) && current.Abilities.SequenceEqual(abilities),
                "REQUEST_PENDING");
            return current;
        }
        MakeRoom();
        var mode = high ? cfg.Requests.Elevation : cfg.Requests.Management;
        // Delegation of approval authority is reserved for the trusted user interface.
        if(kind==ApprovalKind.Reviewer) mode=ReviewMode.Dialog;
        if (high && first && mode==ReviewMode.Direct) mode=ReviewMode.TwoStep;
        var ticket = new Ticket(caller, kind, session, mode, now, now + cfg.Requests.TimeoutSeconds * 1000L, seconds, operations)
            { Abilities=abilities, ManagedSession=high?null:q.Session, ExclusiveSessions=cfg.Management.ExclusiveSessions };
        entries.Add(ticket.Id, ticket);
        Change(ticket, Decision.Pending, now);
        if (mode == ReviewMode.Direct) Decide(ticket.Id, null, ApprovalSource.Policy, false, now,defer && high);
        return ticket;
    }

    private void MakeRoom()
    {
        if (entries.Count >= 256)
        {
            var old = entries.Values.FirstOrDefault(t => !t.Waiting && t.State != Decision.Active);
            if (old == null) throw new ProtocolException("REQUEST_CAPACITY");
            entries.Remove(old.Id);
        }
    }

    public Ticket Operation(Caller caller,Binding? binding,string description,string fingerprint,ActionPolicy policy,long now,int seconds)
    {
        var prior=entries.Values.FirstOrDefault(t=>t.Waiting && t.Owner.Key==caller.Key && t.Kind==ApprovalKind.Operation &&
            t.Fingerprint==fingerprint && t.Session==binding && t.Required==policy);
        if(prior!=null) return prior;
        MakeRoom();
        var ticket=new Ticket(caller,ApprovalKind.Operation,binding,Enum.Parse<ReviewMode>(policy.ToString()),
            now,now+seconds*1000L,seconds,1) {Operation=description,Fingerprint=fingerprint,Required=policy};
        entries.Add(ticket.Id,ticket);
        Change(ticket,Decision.Pending,now);
        return ticket;
    }

    public Ticket Decide(string id, Actor? by, ApprovalSource source, bool deny, long now, bool delayActivation = false, ClientCommand? changes=null)
    {
        var t = entries.GetValueOrDefault(id) ?? throw new ProtocolException("REQUEST_NOT_FOUND");
        Protocol.Require(source switch
        {
            ApprovalSource.User => by == null,
            ApprovalSource.Policy => by == null && t.Mode == ReviewMode.Direct,
            ApprovalSource.Caller => by == t.Owner.Actor && (deny || t.Mode == ReviewMode.TwoStep),
            ApprovalSource.Reviewer => by != null && t.Mode == ReviewMode.Reviewer && CanReview(by, t, now),
            _ => false
        }, "REVIEW_DENIED");
        Protocol.Require(t.State == Decision.Pending && t.Deadline > now, "REQUEST_CLOSED");
        Protocol.Require(changes?.Version==null || changes.Version==t.Version,"STALE_REQUEST");
        if(!deny && changes!=null && source is ApprovalSource.User or ApprovalSource.Reviewer)
        {
            changes.Validate();
            var proposed=changes.Abilities??t.Abilities;
            var duration=changes.DurationSeconds??t.Seconds;
            var amount=changes.MaxOperations??t.Operations;
            Protocol.Require(duration<=t.Seconds && amount<=t.Operations && proposed.All(t.Abilities.Contains),"SCOPE_DENIED");
            t.Abilities=[..proposed];
            t.Seconds=duration;
            t.Operations=t.Remaining=amount;
        }
        if (deny) Change(t, source == ApprovalSource.Caller ? Decision.Cancelled : Decision.Denied, now, source, by);
        else
        {
            Change(t, Decision.Activating, now, source, by);
            if (!delayActivation) Activate(t, now);
        }
        return t;
    }

    // Real grants enter Active only after the Broker has re-identified the window.
    public void Activate(Ticket t, long now)
    {
        Protocol.Require(t.State == Decision.Activating && now < t.Deadline, "REQUEST_CLOSED");
        if (t.Kind == ApprovalKind.Elevation)
        {
            if (!audit.Healthy || t.Session == null || !registry.Live(t.Session, now))
            {
                Change(t, Decision.Cancelled, now);
                throw new ProtocolException("ELEVATION_UNAVAILABLE");
            }
        }
        var required=t.Kind switch {
            ApprovalKind.Reviewer=>Rights.Review,
            ApprovalKind.Management=>Rights.Read | Rights.Sessions,
            _=>Rights.None
        };
        if(!registry.Enabled.HasFlag(required))
        {
            Change(t,Decision.Cancelled,now);
            throw new ProtocolException("PERMISSION_DISABLED");
        }
        t.Until = now + t.Seconds * 1000L;
        if(t.Kind==ApprovalKind.Reviewer)
        {
            if(t.Owner.Actor.Reviews(now,null,true) || !audit.Healthy ||
                t.ManagedSession!=null && !registry.Sessions.Any(b=>b.Id==t.ManagedSession && registry.Live(b,now)))
            {
                Change(t,Decision.Cancelled,now);
                throw new ProtocolException("REVIEW_DENIED");
            }
            t.Owner.Actor.ReviewDelegation=t;
        }
        if (t.Kind == ApprovalKind.Management)
        {
            if (t.Owner.Actor.Assigned)
            {
                Change(t, Decision.Cancelled, now);
                throw new ProtocolException("ALREADY_ASSIGNED");
            }
            if(t.ManagedSession!=null && !registry.Sessions.Any(b=>b.Id==t.ManagedSession && registry.Live(b,now)) ||
                t.ExclusiveSessions && registry.Conflicts(t.Owner.Actor,t.ManagedSession,now))
            {
                Change(t,Decision.Cancelled,now);
                throw new ProtocolException("CONTROL_BUSY");
            }
            registry.Assign(t.Owner.Actor, Rights.Read | Rights.Sessions,t.ManagedSession,t.Until);
            t.AssignmentVersion=t.Owner.Actor.Access.Version;
        }
        Change(t, Decision.Active, now);
        if (t.Kind is ApprovalKind.Elevation or ApprovalKind.Reviewer && !audit.Healthy)
        {
            Change(t, Decision.Cancelled, now);
            throw new ProtocolException("ELEVATION_UNAVAILABLE");
        }
    }

    public void Invalidate(long now, Binding? target = null, bool retain = false)
    {
        foreach (var t in entries.Values.Where(t => target == null || t.Session == target || t.ManagedSession==target.Id))
        {
            if (t.Waiting) Change(t, Decision.Cancelled, now);
            else if (t.State==Decision.Active && (target!=null || t.Kind==ApprovalKind.Operation || !retain && t.Kind==ApprovalKind.Elevation))
                Change(t, Decision.Revoked, now);
        }
    }

    public void Sweep(Settings cfg, long now)
    {
        foreach (var t in entries.Values)
        {
            if(t.Kind==ApprovalKind.Operation && t.OwnerVersion!=t.Owner.Actor.Access.Version) End(t,now,Decision.Revoked);
            if(t.Kind==ApprovalKind.Management && t.State==Decision.Active &&
               t.AssignmentVersion!=t.Owner.Actor.Access.Version) Change(t,Decision.Revoked,now);
            if (t.Waiting && now >= t.Deadline) Change(t, Decision.Expired, now);
            if (t.State == Decision.Active && now >= t.Until) Change(t, Decision.Expired, now);
            if (t.Mode == ReviewMode.Reviewer && t.State == Decision.Pending &&
                (now >= t.Created + cfg.Requests.ReviewerWaitSeconds * 1000L ||
                !registry.Actors.Any(a => CanReview(a, t, now))))
            {
                t.Mode = ReviewMode.Dialog;
                Change(t, Decision.Pending, now);
            }
        }
        var settings=cfg.ApprovalNotification;
        if(!dirty && previousSettings==settings && (nextReminder==null || nextReminder>now)) return;
        dirty=false;
        previousSettings=settings;
        Remind(settings,now);
        long? due=null;
        foreach(var t in entries.Values.Where(t=>t.State==Decision.Pending && t.Mode!=ReviewMode.TwoStep))
        {
            if(t.Reminded!=null && settings.RepeatSeconds==0) continue;
            long ready=t.Mode==ReviewMode.Reviewer?t.Created+settings.ReviewerDelaySeconds*1000L:t.Created;
            if(t.Reminded is long last) ready=Math.Max(ready,last+settings.RepeatSeconds*1000L);
            if(lastReminder is long sent) ready=Math.Max(ready,sent+settings.IntervalSeconds*1000L);
            if(ready<t.Deadline) due=Math.Min(due??long.MaxValue,ready);
        }
        if(due!=nextReminder) { nextReminder=due; Schedule?.Invoke(due); }
    }

    private void Remind(ReminderSettings settings, long now)
    {
        var pending = entries.Values.Where(t => t.State == Decision.Pending && t.Mode!=ReviewMode.TwoStep).ToArray();
        if (pending.Length == 0)
        {
            if (visible) notify(new(0, false, false, false, false));
            visible = false;
            return;
        }
        var due = pending.Where(t => t.Mode != ReviewMode.Reviewer ||
            t.Created + settings.ReviewerDelaySeconds * 1000L <= now).ToArray();
        if (!due.Any(t => t.Reminded == null || settings.RepeatSeconds > 0 &&
            now >= t.Reminded + settings.RepeatSeconds * 1000L)) return;
        if (Focused && !settings.NotifyWhenFocused)
        {
            foreach (var t in due) t.Reminded = now;
            return;
        }
        if (lastReminder != null && now < lastReminder + settings.IntervalSeconds * 1000L) return;
        foreach (var t in due) t.Reminded = now;
        lastReminder = now;
        visible = true;
        notify(new(due.Length, settings.Windows, settings.Sound, settings.AutoShow, settings.AutoShow && settings.AutoFocus));
    }
}
