using CuaMux.Contracts;

namespace CuaMux.Manager;

// This model is owned by the coordinator lock. No WinForms references, native handles,
// or credentials. Only the host knows how to launch and authenticate a panel process.
internal sealed class PanelLifecycle(GuiSettings config)
{
    private TaskCompletionSource changed=NewSignal();
    private static TaskCompletionSource NewSignal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long serial;
    private string? error;
    private int restarts;
    private bool exhausted;
    private bool tray;
    public bool Initialized { get; set; }
    public string Language { get; set; }=config.Language;
    public string Theme { get; set; }=config.Theme;
    public string Page { get; set; }="sessions";
    public string? Request { get; private set; }
    public bool Focus { get; private set; }
    public GuiMode Mode { get; private set; }
    public long Revision { get; private set; }
    public int Generation { get; private set; }
    public int? Pid { get; private set; }
    public PanelNotice? Notice { get; private set; }
    public bool Visible { get; private set; }
    public bool Wanted=>!exhausted && (Mode!=GuiMode.Off || Notice!=null);
    public Task Changed=>changed.Task;

    public void Signal()
    {
        changed.TrySetResult();
        changed=NewSignal();
    }

    public void RequestMode(GuiMode mode,bool focus=false,string? page=null,string? request=null,
        bool restart=false,bool manual=false)
    {
        Initialized=true;
        if(manual && (exhausted || restart) || mode==GuiMode.Off) { exhausted=false; error=null; restarts=0; }
        if(restart || mode==GuiMode.Off) Generation++;
        if(mode==GuiMode.Off) Notice=null;
        Mode=mode;
        Focus=focus && mode==GuiMode.Window;
        Page=page??Page;
        Request=request;
        Revision++;
        Signal();
    }

    public void Remind(Reminder reminder)
    {
        Notice=reminder.Count>0 && reminder.Windows ? new(++serial,reminder.Count) : null;
        if(reminder.Show && reminder.Count>0) RequestMode(GuiMode.Window,reminder.Focus,"permissions");
        else Signal();
    }

    public void ClearReminder()
    {
        if(Notice==null) return;
        Notice=null;
        Signal();
    }
    public void FollowNotification(long? notice)
    {
        Protocol.Require(notice!=null && Notice?.Serial==notice,"STALE_NOTIFICATION");
        Notice=null;
        RequestMode(GuiMode.Window,true,"permissions");
    }
    public void Connected(int pid)
    {
        Pid=pid;
        error=null;
        Visible=tray=false;
        Signal();
    }
    public void Presence(PanelCommand q)
    {
        if(!Visible && q.Visible) Signal();
        Visible=q.Visible;
        tray=q.TrayReady;
        if(q.Page!=null && q.Notice==Revision && Page!=q.Page) { Page=q.Page;Signal(); }
    }
    public void Disconnected(int generation,string? reason,int limit)
    {
        Pid=null;
        Visible=tray=false;
        if(reason!=null && generation==Generation && Wanted)
        {
            error=reason;
            if(reason is "PANEL_MISSING" or "DISPLAY_REQUIRED" || restarts>=limit) exhausted=true;
            else restarts++;
        }
        Signal();
    }
    public object Describe(int pending)=>new { mode=Mode,running=Pid!=null,pid=Pid,visible=Visible,tray,page=Page,
        language=Language,theme=Theme,restarts,exhausted,error,starting=Wanted && Pid==null,
        open="cu gui show",pending };
}

public sealed partial class Coordinator
{
    private int PendingReviews=>approvals.Entries.Count(t=>t.State==Decision.Pending &&
        t.Mode!=ReviewMode.TwoStep && t.Deadline>Now);
    private ITimer? reminderTimer;
    private void ScheduleReminder(long? due)
    {
        if(closing || clock!=TimeProvider.System) return;
        if(due==null) { reminderTimer?.Change(Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan); return; }
        reminderTimer??=clock.CreateTimer(_=>
        {
            lock(sync)
            {
                if(closing) return;
                approvals.Sweep(cfg,Now);
                // Timers may wake early, and a new request may have changed the due time.
                if(approvals.NextReminder is long next) ScheduleReminder(next);
            }
        },null,Timeout.InfiniteTimeSpan,Timeout.InfiniteTimeSpan);
        reminderTimer.Change(TimeSpan.FromMilliseconds(Math.Max(1,due.Value-Now)),Timeout.InfiniteTimeSpan);
    }

    private readonly PanelLifecycle gui;
    private readonly Caller panelUser=new(new Actor("panel"),"panel");

    // A new Manager starts with a fresh registry. Showing its panel creates no client identity.
    internal void OpenAfterRestart(bool reopen=true)
    {
        lock(sync)
        {
            life.Pinned=true;
            if(reopen) gui.RequestMode(GuiMode.Window,true,"runtime",manual:true);
            journal.Write(new(Now,"Manager","Restarted"));
        }
    }

    private void SetInitialMode(ClientCommand q,Actor actor)
    {
        if(!gui.Initialized) gui.RequestMode(q.Gui??cfg.Gui.Startup,q.Gui==GuiMode.Window);
        else if(q.Gui is {} mode && mode!=gui.Mode)
        {
            Require(actor,Rights.Runtime);
            gui.RequestMode(mode,mode==GuiMode.Window,manual:true);
        }
    }

    private Packet GuiCommand(Caller caller,ClientCommand q)
    {
        var actor=caller.Actor;
        string target=q.Target??"show";
        if(target=="view")
        {
            Protocol.Require(!queue.Stopped,"STOPPED");
            Protocol.Require(actor.Has(Rights.Gui,Now,actor.Access.Session),"GUI_DENIED");
            // A scoped projection, never a handle to the trusted UI. Mutations always use the
            // existing per-caller commands and the usual session, review and stop checks.
            var sessions=registry.Sessions.Where(s=>s.Caller.Id==actor.Id ||
                actor.Has(Rights.Read,Now,s.Id) || actor.Has(Rights.Sessions,Now,s.Id));
            var tickets=approvals.Entries.Where(t=>t.State==Decision.Pending &&
                (t.Owner.Id==actor.Id || Approvals.CanReview(actor,t,Now)));
            return Format(caller,q,new { actor=actor.Id,rights=actor.Access.Rights.ToString(),actor.Access.Version,
                sessions=sessions.Select(SessionRow).ToArray(),requests=tickets.Select(TicketRow).ToArray() });
        }
        if(target=="status") return Packet.Ok(gui.Describe(PendingReviews));
        if(target is "show" or "requests")
        {
            Protocol.Require(cfg.Gui.AllowShow || actor.Has(Rights.Runtime,Now) ||
                actor.Has(Rights.Gui,Now,actor.Access.Session),"GUI_DENIED");
            if(q.Id!=null)
            {
                var t=approvals.Get(q.Id);
                Protocol.Require(t.Owner.Id==actor.Id || actor.Has(Rights.Runtime,Now) ||
                    Approvals.CanReview(actor,t,Now),"REVIEW_DENIED");
                Protocol.Require(t.Waiting,"REQUEST_CLOSED");
            }
            gui.RequestMode(GuiMode.Window,true,target=="requests"?"permissions":null,q.Id,manual:true);
        }
        else
        {
            Require(actor,Rights.Runtime);
            Protocol.Require(!queue.Stopped,"STOPPED");
            gui.RequestMode(target switch { "exit"=>GuiMode.Off,"hide"=>GuiMode.Tray,
                "restart"=>gui.Mode==GuiMode.Off?GuiMode.Window:gui.Mode,
                _=>throw new ProtocolException("INVALID_PARAMS") },restart:target=="restart",manual:true);
        }
        return Packet.Ok(gui.Describe(PendingReviews));
    }

    internal (bool Wanted,int Generation,Task Changed,bool Visible) PanelPlan()
    {
        lock(sync) return (gui.Wanted && !closing,gui.Generation,gui.Changed,gui.Visible);
    }
    internal void AttachPanel(int version,int pid)
    {
        lock(sync)
        {
            Protocol.Require(!closing && gui.Wanted && version==gui.Generation && gui.Pid==null,"STALE_PANEL");
            gui.Connected(pid);
            Panel(gui.Mode!=GuiMode.Off,false);
            journal.Write(new(Now,"Panel","Connected"));
        }
    }
    internal void DetachPanel(int version,string? failure)
    {
        lock(sync)
        {
            Panel(false,false);
            gui.Disconnected(version,failure,cfg.Gui.RestartLimit);
            journal.Write(new(Now,"Panel",failure??"Closed"));
        }
    }
}
