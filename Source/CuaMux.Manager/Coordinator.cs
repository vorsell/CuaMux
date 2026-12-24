using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator : IAsyncDisposable
{
    private readonly object sync = new();
    private readonly IExecutor worker;
    private readonly Registry registry = new();
    private readonly Scheduler queue = new();
    private readonly Results cache = new();
    private readonly Lifecycle life;
    private readonly Approvals approvals;
    private readonly TimeProvider clock;
    private readonly IAudit journal;
    private readonly Func<Settings>? reload;
    private readonly SemaphoreSlim transitions = new(1);
    private readonly TaskCompletionSource exit = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Settings cfg;
    private int waking;
    private bool retiring;
    private bool closing;
    private bool stopConfirmed;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public Task Exiting => exit.Task;

    public Coordinator(IExecutor executor, Settings options, IAudit audit, TimeProvider? time = null,
        Action<Reminder>? notify = null, Func<Settings>? reloadSettings = null, IBroker? broker = null,
        Action<ElevationNotice>? onElevation=null,StopListeners? stopListeners=null,SettingsStore? store=null,
        CuaMux.Platform.IApplicationLauncher? applications=null)
    {
        options.Validate();
        worker = executor;
        this.applications=applications;
        this.broker=broker;
        elevationNotice=onElevation;
        clock = time ?? TimeProvider.System;
        journal = audit;
        cfg = savedSettings = options;
        settingsStore=store;
        groups=new(store);
        registry.Enabled=PermissionGroups.Available(groups.Current);
        life = new(Now);
        reload = store!=null ? store.Load : reloadSettings;
        gui=new(options.Gui);
        approvals = new(registry,journal,message=>
        {
            gui.Remind(message);
            if(message is {Count:>0,Sound:true}) Cue(SoundCue.Notification);
            notify?.Invoke(message);
        }) { Schedule=ScheduleReminder, Updated=gui.Signal };
        journal.Write(new(Now, "Manager", "Started"));
        listeners=stopListeners;
        if(listeners!=null)
        {
            listeners.Fired+=OnPress;
            listeners.Start();
        }
    }

    public (Caller Caller, ClientReady Ready) Connect(ClientOpen open)
    {
        lock (sync)
        {
            Protocol.Require(!closing, "SHUTTING_DOWN");
            var result = OpenCaller(open);
            journal.Write(new(Now, "Connect", "OK", result.Caller.Id));
            return result;
        }
    }

    public async Task<Packet> CommandAsync(Caller caller, ClientCommand request, CancellationToken token = default)
    {
        Packet result;
        try
        {
            request.Validate();
            var timeout = (int)Math.Clamp((request.ExpiresAtMs ?? long.MaxValue) - Environment.TickCount64, 0, request.TimeoutMs);
            Protocol.Require(timeout > 0, "DEADLINE_EXPIRED");
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(timeout);
            result = await RouteAsync(caller, request with { TimeoutMs = timeout }, budget.Token,token);
        }
        catch (ProtocolException e) { result = Packet.Fail(e.Message); }
        catch (OperationCanceledException) { result = Packet.Fail(token.IsCancellationRequested ? "CANCELLED" : "DEADLINE_EXPIRED"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or InvalidOperationException or TimeoutException) { result = Packet.Fail("BACKEND_UNAVAILABLE"); }
        lock (sync)
        {
            if(request.Action is not (CommandKind.Status or CommandKind.Doctor or CommandKind.Gui)) gui.Signal();
            var session = registry.Sessions.FirstOrDefault(s => s.Caller.Key == caller.Key);
            journal.Write(new(Now, request.Action.ToString(), result.Reply.Code, caller.Id, session?.Id));
        }
        return result;
    }

    private async Task<Packet> RouteAsync(Caller caller, ClientCommand q, CancellationToken token,CancellationToken disconnected)
    {
        var actor = caller.Actor;
        var action = q.Action;
        bool wake = q.Live==true || action is CommandKind.Launch or CommandKind.Bind or CommandKind.Rebind or CommandKind.Windows or CommandKind.Acquire or CommandKind.Wake or CommandKind.WaitWindow;
        bool halt = false;
        int epoch;
        Func<ClientReply>? read = null;
        Task<Packet>? wait = null;
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            Sweep();
            Protocol.Require(!closing, "SHUTTING_DOWN");
            if (caller.InspectOnly)
            {
                if(q is {Action:CommandKind.Gui,Target:"status",Paged:false}) return Packet.Ok(gui.Describe(PendingReviews));
                Protocol.Require(!q.Paged && action is CommandKind.Status or CommandKind.Doctor, "IDENTITY_REQUIRED");
                return Packet.Ok(Status(caller,action==CommandKind.Doctor));
            }
            Protocol.Require(registry.Actors.Contains(actor) && caller.ConnectionVersion==actor.ConnectionVersion, "STALE_CREDENTIAL");
            actor.Seen = Now;
            if(Admission(q) is {} refusal) return refusal;
            if (q.Live!=true && action is CommandKind.Status or CommandKind.Doctor)
                return Format(caller, q, Status(caller,action==CommandKind.Doctor));
            if (action == CommandKind.History) return Packet.Ok(History(caller,q));
            if (action == CommandKind.Gui) return GuiCommand(caller,q);
            if (action == CommandKind.Emergency)
            {
                RequireStop(actor,false);
                StopLocked("client",null,caller.Id);
                halt=true;
            }
            else if (action == CommandKind.Resume && queue.Stopped)
            {
                RequireStop(actor,true);
                Protocol.Require(!userResume,"USER_RESUME_REQUIRED");
                Protocol.Require(q.Session == null && q.Epoch == queue.Epoch && stopConfirmed, "STALE_STOP");
            }
            else
            {
                Protocol.Require(!queue.Stopped || action is CommandKind.Stop or CommandKind.Release or
                    CommandKind.Revoke or CommandKind.BrokerStop or CommandKind.Relinquish, "STOPPED");
                if (action is CommandKind.Start or CommandKind.Acquire or CommandKind.Windows or CommandKind.WaitWindow or CommandKind.Reserve &&
                    registry.First(actor,cfg.AutoAssign,Now,cfg.Management,groups:groups.Current))
                    journal.Write(new(Now, "Assignment", "Initial", caller.Id, Source: "Policy"));
                if(action is CommandKind.Start or CommandKind.Acquire or CommandKind.Windows or CommandKind.WaitWindow or CommandKind.Reserve) SetInitialMode(q,actor);
                if(action is not (CommandKind.Requests or CommandKind.Sessions or CommandKind.Info or CommandKind.Result
                    or CommandKind.Task or CommandKind.Heartbeat or CommandKind.Notifications))
                    Registry.Activity(actor,Now,cfg.Management);
                if(action==CommandKind.Start && q.Elevated)
                {
                    Require(actor,Rights.Runtime);
                    Protocol.Require(cfg.Elevation.AllowPrestart && !worker.Simulated,"ELEVATION_UNAVAILABLE");
                    life.Pinned=true;
                    life.Activity(Now);
                    wait=PrestartAsync(caller,token);
                }
                else if(action==CommandKind.Restart) wait=RestartAsync(caller,q,token);
                else if(action==CommandKind.Assist && q.Target is not ("apply" or "save" or "read"))
                    return Guide(actor,q);
                else if(action is CommandKind.Settings or CommandKind.Assist) wait=DelegatedSettings(actor,q,token);
                else if(action==CommandKind.Reload) wait=ReloadAsync(actor,token);
                else if(action is CommandKind.Request or CommandKind.Confirm or CommandKind.Review or CommandKind.Withdraw)
                    wait=DecideAsync(caller,q,token);
                else if(action==CommandKind.BrokerStop)
                {
                    Require(actor,Rights.Runtime);
                    wait=CloseBrokerAsync();
                }
                else if (wake)
                {
                    Protocol.Require(!retiring && !queue.Locked, "UNAVAILABLE");
                    if (action is CommandKind.Wake or CommandKind.Launch || q.Live==true) Require(actor, Rights.Runtime);
                    if(action==CommandKind.Launch) CheckLaunch(caller);
                    waking++;
                }
                else if (action == CommandKind.Standby)
                {
                    Require(actor, Rights.Runtime);
                    Protocol.Require(!retiring && waking == 0 && !queue.Busy && registry.Count == 0, "BUSY");
                    retiring = true;
                }
                else if (action == CommandKind.Result)
                    read = cache.Reader(caller, q, Now, cfg.Results);
                else if (action == CommandKind.Requests && q.Wait)
                    wait = WaitForReviewAsync(caller, token);
                else if (action==CommandKind.Info && registry.ReservationAction(caller,q,Now) is {} reserved)
                    return Format(caller,q,reserved);
                else if (!worker.Simulated && action == CommandKind.Info)
                    wait = RefreshInfo(caller,registry.Require(caller,q.Session,Now),q,token);
                else if (!worker.Simulated && action is CommandKind.Snapshot or CommandKind.Find or CommandKind.Diff or CommandKind.Snapshots or CommandKind.Element)
                    wait = ReadTree(caller,q,token);
                else if (action is CommandKind.Click or CommandKind.Tree or CommandKind.Run or CommandKind.Shot)
                {
                    var binding=registry.Require(caller,q.Session,Now);
                    if (!q.Queue && probes.TryGetValue(binding.Window,out var probe) && !probe.IsCompleted)
                        wait=AfterProbe(caller,q with { Session=binding.Id },probe,Environment.TickCount64+q.TimeoutMs,token,disconnected);
                    else wait = Submit(caller,q,token,disconnected);
                }
                else return Immediate(caller, q);
            }
            epoch = queue.Epoch;
        }

        if (read != null)
        {
            var value=read();
            lock(sync)
            {
                Sweep();
                Protocol.Require(!queue.Stopped && epoch==queue.Epoch && !queue.Locked && cache.Contains(caller,q.Id!,Now),"RESULT_NOT_FOUND");
                return new(value);
            }
        }
        if (wait != null) return await wait;
        if (wake)
        {
            try
            {
                var deadline=new Deadline(q.TimeoutMs);
                await worker.EnsureAsync(token);
                var generation=worker.Generation;
                if (action == CommandKind.Launch) return await LaunchAsync(caller,q,epoch,generation,deadline,token);
                if (action == CommandKind.WaitWindow)
                    {
                    Binding? bound=null;
                    lock(sync) if(q.Session!=null) bound=registry.Require(caller,q.Session,Now);
                    return await WaitWindowAsync(q,epoch,generation,deadline,token,bound:bound);
                }
                var windows=action==CommandKind.Wake ? [] : await worker.ListAsync(deadline,token);
                Task<Packet> probe;
                lock (sync)
                {
                    token.ThrowIfCancellationRequested();
                    Protocol.Require(!closing && !queue.Stopped && epoch == queue.Epoch, "STOPPED");
                    var gen = worker.Generation ?? throw new ProtocolException("DISCONNECTED");
                    life.Activity(Now);
                    Protocol.Require(caller.ConnectionVersion==actor.ConnectionVersion,"STALE_CREDENTIAL");
                    if (action == CommandKind.Wake) return Packet.Ok(Status(caller));
                    Protocol.Require(generation==gen,"STALE_TARGET");
                    var matching = MatchWindows(windows,q);
                    if(q.Live==true) return Format(caller,q,new {status=Status(caller,true),live=true,windows=matching.Length});
                    if (action == CommandKind.Windows)
                    {
                        if (!q.Paged && Wire.Value(matching).GetRawText().Length>Protocol.MaxJson-4096)
                            return Format(caller,q with { Paged=true },matching);
                        return Format(caller,q,matching);
                    }
                    Protocol.Require(matching.Length == 1, matching.Length > 0 ? "AMBIGUOUS_WINDOW" : "WINDOW_NOT_FOUND");
                    var s=Attach(caller,q,matching[0],gen);
                    probe=AutoProbe(s,q with { TimeoutMs=deadline.RemainingMs },token);
                }
                return await probe;
            }
            finally { lock (sync) waking--; }
        }
        if (action == CommandKind.Standby)
        {
            await RetireAsync();
            return Packet.Ok(new { standby = true });
        }
        return await TransitionAsync(epoch, halt);
    }

    private void Require(Actor actor, Rights rights) =>
        Protocol.Require(actor.Has(rights, Now), "CONTROL_REQUIRED");

    private Packet Immediate(Caller caller, ClientCommand q)
    {
        var actor = caller.Actor;
        var now = Now;
        switch (q.Action)
        {
            case CommandKind.Start:
                if (actor.Has(Rights.Runtime, now)) life.Pinned = true;
                life.Activity(now);
                return Packet.Ok(Status(caller));
            case CommandKind.Sessions or CommandKind.Reserve or CommandKind.Release or CommandKind.Info
                or CommandKind.Heartbeat or CommandKind.Owner:
                return SessionCommand(caller,q);
            case CommandKind.Snapshot:
                var s=registry.Require(caller,q.Session,now);
                Protocol.Require(s.Tree!=null && (q.Id==null || s.Snapshot==q.Id),"NO_SNAPSHOT");
                return Packet.Ok(s.Tree);
            case CommandKind.DropSnapshot or CommandKind.ClearSnapshots:
                return Packet.Ok(trees.Remove(registry.Require(caller,q.Session,now),q));
            case CommandKind.Results:
                return Format(caller,q,cache.List(caller,now));
            case CommandKind.DropResult or CommandKind.ClearResults:
                return Packet.Ok(cache.Remove(caller,q.Id,now));
            case CommandKind.Tasks:
                return Format(caller,q,History(caller,q));
            case CommandKind.Config:
                Require(actor,Rights.Runtime);
                if(actor.Items.Length!=0)
                {
                    // Never put a delegated value into a result page that outlives the grant.
                    Protocol.Require(!q.Paged,"SETTING_DENIED");
                    return Packet.Ok(SettingsPolicy.Sources(savedSettings,Effective,
                        f=>SettingsPolicy.CanRead(f.Key) && actor.HasItem("read."+f.Key,Now)));
                }
                return Format(caller,q,SettingsPolicy.Sources(savedSettings,Effective,f=>SettingsPolicy.CanRead(f.Key)));
            case CommandKind.Task when q.Cancel:
                var state = queue.Cancel(caller, q.Id!);
                journal.Write(new(now, "Cancel", state, caller.Id, Reference: q.Id));
                SweepJobs();
                Pump();
                return Packet.Ok(new { taskId = q.Id, state });
            case CommandKind.Task:
                return queue.Query(caller, q.Id!);
            case CommandKind.Pause or CommandKind.Resume or CommandKind.ClearQueue:
                return ManageQueue(caller,q);
            case CommandKind.Stop:
                return StopPlan(caller,q);
            case CommandKind.Requests:
                return Packet.Ok(approvals.List(caller, now, false));
            case CommandKind.Revoke:
                return Revoke(caller,q);
            case CommandKind.Notifications:
                return Notices(caller,q);
            case CommandKind.Relinquish:
                Protocol.Require(actor.Assigned,"CONTROL_REQUIRED");
                SetAccess(caller,Rights.None);
                return Packet.Ok(Status(caller));
            case CommandKind.Takeover:
                var old=registry.Actors.FirstOrDefault(a=>a.Has(Rights.Runtime,now));
                Protocol.Require(registry.First(actor,cfg.AutoAssign,now,cfg.Management,true,groups.Current),"CONTROL_BUSY");
                if(old!=null) journal.Write(new(now,"Assignment","Replaced",old.Id,Source:"Policy"));
                journal.Write(new(now,"Assignment","Takeover",actor.Id,Source:"Policy"));
                approvals.Signal();
                Sweep();
                return Packet.Ok(Status(caller));
            default: throw new ProtocolException("METHOD_NOT_ALLOWED");
        }
    }

    private object Status(Caller caller,bool diagnostic=false) => new
    {
        diagnostic = diagnostic ? new {
            mode = worker.Simulated ? "simulation" : "desktop",
            next = queue.Stopped ? "inspectStop" : worker.Simulated ? "configureDriver" :
                worker.Generation==null ? "wake" : "ready",
            history = caller.InspectOnly ? null : queue.History(caller,new(CommandKind.History,Count:3))
        } : null,
        online = !closing, running = !closing, simulated = worker.Simulated, managerReady = !closing, executorReady = worker.Generation != null,
        driverReady = !worker.Simulated && worker.Generation!=null, generation = worker.Generation, caller.Id, caller.Actor.Name, caller.Context,
        gui=gui.Describe(PendingReviews),brokerOnline=Online,brokerUntil,brokerStarting=launch!=null,brokerClosing,
        elevatedListenerReady=listeners?.ElevatedReady==true,emergencyStop=listeners?.Describe(!worker.Simulated),
        stop=StopStatus(),execution=execution.Describe(),elevatedExecutorReady=Online && elevatedReady,
        access = caller.Actor.Access.Rights.ToString(), accessUntil=caller.Actor.Access.Until,
        review=caller.Actor.Reviews(Now,null,true),reviewSession=caller.Actor.ReviewDelegation?.ManagedSession,
        assignmentVersion=caller.Actor.Access.Version, sessions = registry.Count, queue.Active,
        minePaused=caller.Actor.Individual.Paused,mineRejectNew=caller.Actor.Individual.Reject,
        shutdownPlan=PlanStatus(),queued = queue.Pending, queue.Paused, queue.Stopped, queue.Epoch, queue.Locked, life.Pinned,
        life.ShutdownAt, life.WhenNoSessions, life.IdlePlan, life.IdleDeadline, cfg.IdleSeconds, cfg.ExecutorIdleSeconds, cfg.IdleAction, cfg.StartupSeconds, auditHealthy = journal.Healthy
    };

    private Packet Format(Caller c, ClientCommand q, object value) =>
        q.Paged ? new(cache.Store(c, Wire.Value(value).GetRawText(), Now, cfg.Results, q.Action==CommandKind.Gui)) : Packet.Ok(value);

    private async Task<Packet> WaitForReviewAsync(Caller caller, CancellationToken token)
    {
        int epoch=queue.Epoch;
        while (true)
        {
            Task signal;
            lock (sync)
            {
                Protocol.Require(!closing && epoch==queue.Epoch && !queue.Stopped, "STOPPED");
                Protocol.Require(caller.Actor.Reviews(Now,null,true), "REVIEW_DENIED");
                var list = approvals.List(caller, Now, true);
                if (list.Length != 0) return Packet.Ok(list);
                signal = approvals.Changed;
            }
            await signal.WaitAsync(token);
        }
    }
}
