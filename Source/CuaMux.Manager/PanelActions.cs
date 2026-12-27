using CuaMux.Contracts;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    internal bool RestartRequested { get; private set; }

    private static string Display(Actor a)=>a.Name??(a.Owner.Length<=64?a.Owner:a.Owner[..64]);
    private static string TargetLabel(Binding b)=>b.Details is {} info
        ? $"{info.App}  ·  {info.Title[..Math.Min(150,info.Title.Length)]}" : b.Window;
    private PanelSession SessionRow(Binding b)=>new(b.Id,b.Caller.Id,Display(b.Caller.Actor),
        b.Caller.Context,TargetLabel(b),b.Details?.Pid??0,b.Elevated?"elevated":worker.Simulated?"mock":
        b.Details?.Privilege.ToString().ToLowerInvariant()??"unknown",b.Accessibility is {} a?
            $"{a.State} / {a.Coverage} · {a.Count}":"—",b.Expires,b.Paused,b.Grant?.State==Decision.Active);
    private PanelTicket TicketRow(Ticket t)=>new(t.Id,t.Owner.Id,Display(t.Owner.Actor),
        (t.Operation==null?"":t.Operation+" · ")+(t.Session is {} b?$"{TargetLabel(b)} · PID {b.Details?.Pid}":t.ManagedSession??"*"),
        t.Kind.ToString(),t.Mode.ToString(),t.State.ToString(),t.Version,t.Waiting?t.Deadline:t.Until,
        t.Seconds,t.Operations,t.Remaining,t.Abilities);

    // Read-only projection. No window discovery, activity, auto probe, or lease extension here.
    internal PanelState ReadPanel()
    {
        lock(sync)
        {
            var h=Wire.Value(listeners?.Describe(!worker.Simulated));
            string Read(string key)=>listeners==null?"inactive":h.GetProperty(key).GetString()!;
            var runtime=new PanelRuntime(worker.Simulated,worker.Generation!=null,Online,Online&&elevatedReady,
                launch!=null,listeners?.ElevatedReady==true,listeners!=null && h.GetProperty("hookReady").GetBoolean(),
                Read("source"),Read("coverage"),queue.Paused,queue.Stopped,stopConfirmed,queue.Epoch,queue.Locked,
                queue.Active,queue.Pending,cfg.IdleSeconds,cfg.Management.ExclusiveSessions,
                !worker.Simulated && cfg.Elevation.Enabled && cfg.Elevation.AllowPrestart && broker!=null,
                journal.Healthy,execution.Uncertain,life.ShutdownAt,life.IdlePlan,StopFault,life.IdleDeadline,cfg.ExecutorIdleSeconds,life.Pinned,
                cfg.EmergencyStop.Hotkey,cfg.EmergencyStop.Enabled,switchingHotkey ||
                listeners!=null && h.GetProperty("switching").GetBoolean(),life.Preparing!=null);
            var actors=registry.Actors.Select(a=>new PanelActor(a.Id,Display(a),
                Enum.GetValues<Rights>().Where(x=>x!=Rights.None && a.Access.Rights.HasFlag(x)).Select(x=>x.ToString()).ToArray(),
                a.Access.Version,!a.Assigned?a.ReviewDelegation?.Until??0:a.Access.Until,
                a.Reviews(Now,null,true),!a.Assigned?a.ReviewDelegation?.ManagedSession:a.Access.Session,
                a.Profile,a.Items.Length==0?null:a.Items)).ToArray();
            var view=new PanelView(registry.Sessions.Select(SessionRow).ToArray(),approvals.Entries
                .Where(t=>t.Waiting || t.State==Decision.Active).OrderBy(t=>!t.Waiting).Select(TicketRow).ToArray(),
                actors,runtime);
            return new(gui.Mode,gui.Revision,gui.Page,gui.Focus,gui.Language,gui.Theme,view,gui.Notice,gui.Request,
                gui.Page=="settings"?Configuration():null,gui.Page is "settings" or "permissions"?groups.View:null,CurrentGuide());
        }
    }

    internal async Task<PanelReceipt> PanelActionAsync(int generation,int pid,PanelCommand q,CancellationToken token)
    {
        string code="OK";
        GroupImpact[]? projection=null;
        try
        {
            q.Validate();
            // Check the next configuration without holding the stop/dispatch lock. Recheck
            // the originating panel and stop epoch after I/O, immediately before shutdown.
            if(q.Action==PanelAction.RestartManager) await ValidateRestartAsync(token);
            Task? work;
            lock(sync)
            {
                token.ThrowIfCancellationRequested();
                Protocol.Require(!closing && gui.Wanted && gui.Generation==generation && gui.Pid==pid,"STALE_PANEL");
                if(q.Action==PanelAction.Presence)
                {
                    gui.Presence(q);
                    if(q.Visible && q.Focused && !cfg.ApprovalNotification.NotifyWhenFocused) gui.ClearReminder();
                    Panel(gui.Mode!=GuiMode.Off,q.Focused && q.Visible);
                    return new("OK");
                }
                Protocol.Require(gui.Mode!=GuiMode.Off || q.Action is PanelAction.Show or PanelAction.Exit
                    or PanelAction.Delivered or PanelAction.Notification,"PANEL_HIDDEN");
                Sweep();
                if(q.Action==PanelAction.PreviewGroups)
                {
                    Protocol.Require(!queue.Stopped && !queue.Locked,"STOPPED");
                    var baseline=groups.Current;
                    var actors=registry.Actors.Select(a=>new GroupInput(a.Id,a.Access,a.Profile,a.Items)).ToArray();
                    var now=Now;
                    work=Task.Run(()=>projection=PreviewGroups(q.Groups!,baseline,actors,now,token),token);
                }
                else work=ApplyPanel(q,token);
            }
            if(work!=null) await work;
        }
        catch(ProtocolException e) {code=e.Message;}
        catch(OperationCanceledException) {code="CANCELLED";}
        catch(Exception) {code="PANEL_ACTION_FAILED";}
        lock(sync)
        {
            if(q.Action!=PanelAction.Presence)
                journal.Write(new(Now,"Panel"+q.Action,code,Session:q.Session,Reference:q.Id,
                    Source:q.Action==PanelAction.Delivered?"Panel":"User"));
            gui.Signal();
        }
        return new(code,code=="OK"?projection:null);
    }

    private Task? ApplyPanel(PanelCommand q,CancellationToken token)
    {
        if(queue.Stopped)
            Protocol.Require(q.Action is PanelAction.Delivered or PanelAction.Notification or PanelAction.Show or PanelAction.Hide or PanelAction.Exit or
                PanelAction.RestartPanel or PanelAction.Preferences or PanelAction.Emergency or PanelAction.Recover or PanelAction.Release or
                PanelAction.Unassign or PanelAction.Revoke or PanelAction.StopBroker or PanelAction.Shutdown or
                PanelAction.CancelPlan,"STOPPED");
        switch(q.Action)
        {
            case PanelAction.SaveGroups:
                return SaveGroupsAsync(q,token);
            case PanelAction.StopAssist:
                var subject=registry.Actors.SingleOrDefault(x=>x.Id==q.Id)??throw new ProtocolException("ACTOR_MISSING");
                Protocol.Require(subject.Access.Version==q.Version && subject.HasItem("Assist",Now),"ACCESS_CHANGED");
                subject.ReplaceItems(subject.Items.Where(x=>x.Key!="Assist").ToArray(),subject.Profile);
                if(guide?.Owner==subject) guide=null;
                journal.Write(new(Now,"Assignment","Reduced",subject.Id,Source:"StopAssist"));
                Sweep();
                break;
            case PanelAction.PreviewSound:
                Protocol.Require(PreviewSound!=null,"UNAVAILABLE");
                PreviewSound!(q.Id switch
                {
                    "notification"=>SoundCue.Notification, "emergencyStop"=>SoundCue.EmergencyStop,
                    "resume"=>SoundCue.Resume, "warning"=>SoundCue.Warning,
                    _=>throw new ProtocolException("INVALID_CUE")
                });
                break;
            case PanelAction.Delivered:
                Protocol.Require(q.Notice!=null && gui.Notice?.Serial==q.Notice,"STALE_NOTIFICATION");
                break;
            case PanelAction.Notification:
                Protocol.Require(approvals.Entries.Any(t=>t.State==Decision.Pending && t.Deadline>Now &&
                    t.Mode!=ReviewMode.TwoStep && t.Reminded!=null),"STALE_NOTIFICATION");
                gui.FollowNotification(q.Notice);
                break;
            case PanelAction.Show:
                // Double-clicking the tray is also the fallback if Windows silenced the banner.
                gui.RequestMode(GuiMode.Window,true,q.Page??(PendingReviews>0?"permissions":null));
                break;
            case PanelAction.Hide: gui.RequestMode(GuiMode.Tray); break;
            case PanelAction.Exit: gui.RequestMode(GuiMode.Off); break;
            case PanelAction.RestartPanel:
                gui.RequestMode(GuiMode.Window,true,restart:true,manual:true);
                break;
            case PanelAction.Preferences:
                gui.Language=q.Language!;gui.Theme=q.Theme!;
                SettingsChanged();
                break;
            case PanelAction.SaveSettings:
            case PanelAction.ApplySettings:
            case PanelAction.RefreshSettings:
                return Configure(q,token);
            case PanelAction.Emergency:return PanelEmergencyAsync();
            case PanelAction.Recover:return PanelEmergencyAsync(q.Epoch);
            case PanelAction.Pause:
            case PanelAction.Resume:
                queue.Pause(q.Action==PanelAction.Pause,q.IncludeInput,q.Session==null?null:PanelBinding(q.Session));
                Pump();
                break;
            case PanelAction.Release:Drop(PanelBinding(q.Session!),"PanelReleased");break;
            case PanelAction.Approve:
            case PanelAction.Deny:
                return DecideFromPanelAsync(new(CommandKind.Review,Id:q.Id,Version:q.Version,
                    Deny:q.Action==PanelAction.Deny,DurationSeconds:q.Seconds,MaxOperations:q.Operations,
                    Abilities:q.Abilities),token);
            case PanelAction.Revoke:
                var t=approvals.Get(q.Id!);
                Protocol.Require(q.Version==t.Version && (t.State==Decision.Active || t.Waiting),"REQUEST_CLOSED");
                if(t.Kind==ApprovalKind.Management && t.AssignmentVersion==t.Owner.Actor.Access.Version && t.State==Decision.Active)
                    registry.Assign(t.Owner.Actor,Rights.None,null,0);
                approvals.End(t,Now,Decision.Revoked);
                Sweep();
                break;
            case PanelAction.Grant:
            case PanelAction.Unassign:
                var a=registry.Actors.SingleOrDefault(a=>a.Id==q.Id)??throw new ProtocolException("ACTOR_MISSING");
                Protocol.Require(a.Access.Version==q.Version,"ACCESS_CHANGED");
                var caller=new Caller(a,"panel");
                if(q.Action==PanelAction.Unassign) SetAccess(caller,Rights.None);
                else
                {
                    bool adjust=q.Selection?.Adjust==true;
                    Protocol.Require(journal.Healthy && (adjust?a.Items.Length>0:!a.Assigned),
                        adjust?"ACCESS_CHANGED":"REVOKE_FIRST");
                    if(q.Selection!=null)
                    {
                        Protocol.Require(q.GroupVersion==groups.Current.Revision,"GROUPS_CHANGED");
                        var items=PermissionGroups.Resolve(groups.Current,q.Selection,Now,a.Items);
                        CheckAssignment(a,items);
                        // Commit one version under sync. Never clear a working grant on failed validation.
                        if(adjust && q.Selection.Profile==a.Profile &&
                            items.OrderBy(i=>i.Key).SequenceEqual(a.Items.OrderBy(i=>i.Key))) break;
                        a.ReplaceItems(items,q.Selection.Profile);
                        if(adjust) journal.Write(new(Now,"Assignment","Adjusted",a.Id,Source:"Panel"));
                        approvals.Signal();
                        Sweep();
                        break;
                    }
                    Protocol.Require(q.Rights!.All(k=>groups.Current.Groups.Any(g=>g.Members.Contains(k))),"PERMISSION_DISABLED");
                    var rights=q.Rights!.Aggregate(Rights.None,(v,s)=>v|Enum.Parse<Rights>(s));
                    Protocol.Require(q.Session==null || (rights&(Rights.Runtime|Rights.Stop|Rights.Resume))==0,
                        "SCOPE_DENIED");
                    if(q.Session!=null) PanelBinding(q.Session);
                    SetAccess(caller,rights,q.Session,q.Seconds==null?long.MaxValue:Now+q.Seconds.Value*1000L);
                }
                break;
            case PanelAction.StartBroker:
                Protocol.Require(cfg.Elevation.AllowPrestart && !queue.Locked,"ELEVATION_UNAVAILABLE");
                return EnsureBrokerAsync(panelUser,token);
            case PanelAction.StopBroker:return CloseBrokerAsync();
            case PanelAction.Standby:
                Protocol.Require(!retiring && waking==0 && !queue.Busy && registry.Count==0,"BUSY");
                retiring=true;
                return RetireAsync();
            case PanelAction.Wake:
                Protocol.Require(!retiring && !queue.Locked,"UNAVAILABLE");
                waking++;
                return PanelWakeAsync(token);
            case PanelAction.Plan:
            case PanelAction.Idle:
            case PanelAction.CancelPlan:
                life.Plan(new(CommandKind.Stop,AfterSeconds:q.Action==PanelAction.Plan?q.Seconds:null,
                    IdleSeconds:q.Action==PanelAction.Idle?q.Seconds:null,Cancel:q.Action==PanelAction.CancelPlan),Now);
                break;
            case PanelAction.RestartManager:
                BeginRestart(q.Epoch,true);
                break;
            case PanelAction.Shutdown:Shutdown();break;
            default:throw new ProtocolException("METHOD_NOT_ALLOWED");
        }
        return null;
    }

    private Binding PanelBinding(string id)=>registry.Sessions.SingleOrDefault(s=>s.Id==id && s.Expires>Now)
        ??throw new ProtocolException("SESSION_EXPIRED");
    private async Task PanelWakeAsync(CancellationToken token)
    {
        try {await worker.EnsureAsync(token);lock(sync) life.Activity(Now);}
        finally {lock(sync) waking--;}
    }
}
