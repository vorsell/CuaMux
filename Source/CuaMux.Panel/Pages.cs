using CuaMux.Panel.Core;
using CuaMux.Contracts;
using System.Globalization;
using Control=System.Windows.Forms.Control;
using static CuaMux.Panel.Labels;

namespace CuaMux.Panel;

internal sealed partial class MainWindow
{
    private Grid sessions=null!,tickets=null!,actors=null!;
    private Label sessionSummary=null!,requestSummary=null!,actorSummary=null!;
    private Label health=null!,schedule=null!,scheduleHint=null!;
    private PanelCheckBox include=null!;
    private TextBox seconds=null!;
    private readonly Dictionary<string,Label> metrics=[];
    private PanelSession? Session=>latest!.View.Sessions.FirstOrDefault(x=>x.Id==sessions.Key);
    private PanelTicket? Ticket=>latest!.View.Tickets.FirstOrDefault(x=>x.Id==tickets.Key);
    private PanelActor? Actor=>latest!.View.Actors.FirstOrDefault(x=>x.Id==actors.Key);

    private Surface Sheet(TableLayoutPanel content)
    {
        content.BackColor=d.Card;
        content.Padding=new(d.U(16),0,d.U(16),0);
        return d.Frame(content);
    }
    private TableLayoutPanel Toolbar(Label title,params Control[] actions)
    {
        var row=d.Row(-100,0);
        row.Controls.Add(title,0,0);
        row.Controls.Add(ActionBar(actions),1,0);
        return row;
    }

    private FlowLayoutPanel ActionBar(params Control[] actions)
    {
        var bar=d.Bar(actions);
        bar.AutoScroll=false;
        bar.AutoSize=true;
        bar.AutoSizeMode=AutoSizeMode.GrowAndShrink;
        bar.Anchor=AnchorStyles.Right;
        bar.Dock=DockStyle.None;
        actions[^1].Margin=new(0,d.U(4),0,d.U(2));
        return bar;
    }

    private Surface TextField(TextBox box,int width)
    {
        var field=d.Frame(box);
        field.Dock=DockStyle.None;
        field.Size=new(d.U(width),d.U(36));
        field.Margin=new(0,d.U(4),d.U(8),0);
        field.Padding=new(d.U(9),Math.Max(1,(field.Height-box.PreferredHeight)/2),d.U(9),0);
        return field;
    }

    private Control SessionsPage()
    {
        var box=d.Stack(66,-100,48);
        sessionSummary=d.Label("SessionCount","",d.Section);
        box.Controls.Add(Toolbar(sessionSummary,
            B("sessionPause",()=>SessionPause(true)),B("sessionResume",()=>SessionPause(false)),
            B("release",()=>{if(Session is {} s && Confirm("release")) Send(new(PanelAction.Release,Session:s.Id));})));
        sessions=new(d,"SessionList",("owner",15),("context",12),("target",29),("access",13),("probe",19),("left",12));
        sessions.SelectionChanged+=(_,_)=>Selection();
        box.Controls.Add(sessions);
        include=new(){Name="IncludeInput",AccessibleName=T("input"),Text=T("input"),AutoSize=true,Font=d.Normal,
            ForeColor=d.Hint,Margin=Padding.Empty,Anchor=AnchorStyles.Left};
        box.Controls.Add(include);
        return Sheet(box);
    }
    private void SessionPause(bool pause)
    {
        if(Session is not {} s) return;
        bool release=!pause && include.Checked;
        include.Checked=false;
        Send(new(pause?PanelAction.Pause:PanelAction.Resume,Session:s.Id,IncludeInput:release));
    }
    private Control PermissionsPage()
    {
        var box=d.Stack(-53,16,-47);
        var review=d.Stack(60,-100,56);
        var rights=d.Stack(60,-100,44);
        box.Controls.Add(Sheet(review),0,0);
        box.Controls.Add(Sheet(rights),0,2);
        requestSummary=d.Label("RequestCount","",d.Section);
        review.Controls.Add(Toolbar(requestSummary,BrokerStart(),BrokerStop()));
        tickets=new(d,"RequestList",("owner",14),("kind",13),("target",17),("quota",19),("mode",12),("status",14),("left",11));
        tickets.SelectionChanged+=(_,_)=>Selection();
        review.Controls.Add(tickets);
        var actions=d.Bar(B("approve",Review,accent:true),
            B("deny",()=>{if(Ticket is {} t) Send(PanelDecisions.Deny(t));}),
            B("revoke",()=>{if(Ticket is {} t && Confirm("revoke")) Send(new(PanelAction.Revoke,t.Id,t.Version));}));
        actions.Padding=new(0,d.U(4),0,0);
        review.Controls.Add(actions);
        actorSummary=d.Label("ActorCount","",d.Section);
        rights.Controls.Add(Toolbar(actorSummary,B("stopAssist",()=>{if(Actor is {} a) Send(new(PanelAction.StopAssist,a.Id,a.Version));}),B("grant",Grant,accent:true),
            B("unassign",()=>{if(Actor is {} a && Confirm("unassign")) Send(new(PanelAction.Unassign,a.Id,a.Version));})));
        actors=new(d,"ActorList",("identity",30),("access",36),("scope",20),("left",14));
        actors.SelectionChanged+=(_,_)=>Selection();
        rights.Controls.Add(actors);
        actors.AccessibleDescription=T("gridExit");
        var grantHint=d.Label("GrantHint",T("gridExit"),d.Small,d.Hint);
        hints.SetToolTip(grantHint,T("grantTip"));
        rights.Controls.Add(grantHint);
        return box;
    }
    private Button BrokerStart()=>B("startBroker",()=>{ if(Confirm("startBroker"))Send(new(PanelAction.StartBroker)); });
    private Button BrokerStop()=>B("stopBroker",()=>{if(Confirm("stopBroker"))Send(new(PanelAction.StopBroker));});
    private void ValidatePlan()
    {
        bool valid=ScheduleInput.TrySeconds(seconds.Text,out int delay);
        scheduleHint.Text=T(valid?delay>0?"planHelp":"shutdownHelp":"secondsError");
        scheduleHint.ForeColor=valid?d.Hint:d.Danger;
        var quit=buttons["quit"];
        quit.Text=quit.AccessibleName=T(valid && delay>0?"setTimer":"quit");
        quit.Enabled=valid && (delay==0 || !R.Stopped);
    }

    private void ScheduleOrQuit()
    {
        if(!ScheduleInput.TrySeconds(seconds.Text,out int delay)) return;
        if(delay==0) Quit();
        else if(!R.Stopped) Send(new(scheduleMode.SelectedIndex==1?PanelAction.Idle:PanelAction.Plan,Seconds:delay));
    }

    private string LeftTime(long until)
    {
        if(until==long.MaxValue) return T("forever");
        if(until==0) return "—";
        var t=TimeSpan.FromMilliseconds(Math.Max(0,until-DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
    private void Render()
    {
        var view=latest!.View;
        string run=T(R.Stopped?"stopped":R.Locked?"locked":R.Paused?"paused":"running");
        state.Text="●  "+run;
        environment.Text=T(R.Simulated?"mock":"live");
        buttons["sessions"].Count=view.Sessions.Length;
        buttons["permissions"].Count=view.Tickets.Count(t=>t.State=="Pending" && t.Mode!="TwoStep");
        state.ForeColor=R.Stopped?d.Danger:R.Paused?d.Accent:R.Locked?d.Hint:d.Good;
        var p=buttons["pause"];
        p.Symbol=R.Paused?Symbol.Play:Symbol.Pause;
        p.AccessibleName=p.Text=pauseTray.Text=T(R.Paused?"resume":"pause");
        p.Enabled=pauseTray.Enabled=!R.Stopped;
        var stop=buttons["emergency"];
        stop.Symbol=R.Stopped?Symbol.Reset:Symbol.Stop;
        stop.AccessibleName=stop.Text=T(R.Stopped?"recover":"emergency");
        stop.Enabled=!R.Stopped || R.Confirmed && !R.Locked;
        stopTray.Enabled=!R.Stopped;
        string keyState=R.HotkeySwitching?"keySwitching":R.Simulated?"keySimulated":
            !R.HotkeyEnabled?"keyOff":!R.Hook?"keyUnavailable":"keyOn";
        hotkeyStatus.Text=T(keyState);
        hotkeyStatus.ForeColor=keyState=="keyUnavailable"?d.Danger:keyState=="keyOn"?d.Good:d.Hint;
        hotkeyLabel.Text=string.Join(" + ",R.StopHotkey.Split('+',StringSplitOptions.TrimEntries));
        hotkeyLabel.AccessibleName=R.StopHotkey;
        hotkeyLabel.ForeColor=keyState=="keyOn"?d.Selected:d.Ink;
        if(R.Stopped) CancelCapture();
        sessionSummary.Text=view.Sessions.Length==0?T("emptySessions"):T("activeSessions")+"    "+view.Sessions.Length;
        requestSummary.Text=view.Tickets.Length==0?T("emptyRequests"):T("requests")+"    "+view.Tickets.Length;
        actorSummary.Text=(view.Actors.Length==0?T("emptyActors"):T("actors")+"    "+view.Actors.Length)+
            "     ·     "+T(R.Exclusive?"exclusive":"shared");
        sessions.LoadRows(view.Sessions.Select(s=>(s.Id,new[]{s.Owner,s.Context,
            s.Pid>0?$"{s.Target}  ·  {s.Pid}":s.Target,T(s.Level)+(s.Granted?" ✓":"")+(s.Paused?" Ⅱ":""),
            s.Probe,LeftTime(s.Expires)})));
        tickets.LoadRows(view.Tickets.Select(t=>(t.Id,new[]{t.Owner,T(t.Kind),t.Target=="*"?T("global"):t.Target,
            t.Operations>0?string.Join(", ",t.Abilities.Select(a=>T(a.ToString())))+" × "+t.Remaining:t.Duration+" s",
            T(t.Mode=="Reviewer"?"reviewerMode":t.Mode),T(t.State),LeftTime(t.Until)})));
        actors.LoadRows(view.Actors.Select(a=>(a.Id,new[]{a.Name+"  ·  "+a.Id[..8],
            a.Items is {Length:>0} items?string.Join(" · ",items.Select(i=>PermissionName(i.Key))):
            a.Rights.Length==0 && !a.Reviewer?"—":string.Join(" · ",a.Rights.Select(T).Append(a.Reviewer?T("Review"):"")
                .Where(x=>x.Length>0).Distinct()),a.Session??(a.Rights.Length==0 && !a.Reviewer?"—":T("global")),LeftTime(a.Until)})));
        sessions.Badges("access",view.Sessions.Select(s=>s.Paused?Tone.Pending:
            s.Level=="elevated"?(s.Granted?Tone.Positive:Tone.Pending):Tone.Action));
        tickets.Badges("status",view.Tickets.Select(t=>t.State switch
        {
            "Pending"=>Tone.Pending,"Active"=>Tone.Positive,"Activating"=>Tone.Action,_=>Tone.Neutral
        }));
        string Service(bool ready)=>T(ready?"online":"offline");
        metrics["worker"].Text=Service(R.Executor);
        metrics["broker"].Text=R.Starting?T("busy"):Service(R.Broker);
        metrics["highWorker"].Text=Service(R.ElevatedExecutor);
        metrics["listener"].Text=R.Hook?T(R.Source=="elevated"?"brokerListener":R.Source):T("inactive");
        metrics["coverage"].Text=T(R.Coverage);
        metrics["queue"].Text=Labels.Format(T,"queueValue",R.Active,R.Queued);
        metrics["status"].Text=run;
        metrics["idleTime"].Text=R.IdleSeconds+" "+T("seconds");
        metrics["environment"].Text=environment.Text;
        state.AccessibleName=state.Text;
        environment.AccessibleName=environment.Text;
        if(compactRail)
        {
            hints.SetToolTip(state,state.Text);
            hints.SetToolTip(environment,environment.Text);
            state.Text="●";
            environment.Text=R.Simulated?"SIM":"ON";
            environment.Padding=Padding.Empty;
            environment.TextAlign=ContentAlignment.MiddleCenter;
        }
        else
        {
            hints.SetToolTip(state,null);
            hints.SetToolTip(environment,null);
        }
        metrics["status"].ForeColor=state.ForeColor;
        statusIcon.SetTone(R.Stopped?Tone.Critical:R.Locked?Tone.Neutral:R.Paused?Tone.Action:Tone.Positive);
        metrics["worker"].ForeColor=R.Executor?d.Good:d.Hint;
        metrics["broker"].ForeColor=R.Starting?d.Accent:R.Broker?d.Good:d.Hint;
        metrics["highWorker"].ForeColor=R.ElevatedExecutor?d.Good:d.Hint;
        metrics["listener"].ForeColor=R.Hook?d.Good:d.Hint;
        metrics["coverage"].ForeColor=R.Coverage=="sufficient"?d.Good:R.Coverage=="insufficient"?d.Danger:d.Hint;
        health.Text=!R.Audit?T("audit"):R.CheckTarget?T("uncertain"):R.StopFault?T("stopFault"):
            !tray.Ready?T("trayFailed"):T("safetyHint");
        health.ForeColor=!R.Audit || R.CheckTarget || R.StopFault?d.Danger:d.Hint;
        bool planned=R.IdlePlan!=null || R.ShutdownAt!=null || R.Preparing;
        var remaining=R.ShutdownAt??R.IdleDeadline;
        schedule.Text=R.ShutdownAt is long at?Labels.Format(T,"afterState",LeftTime(at)):
            R.IdleDeadline is long due?Labels.Format(T,"idleRemaining",LeftTime(due)):
            R.IdlePlan is int delay?Labels.Format(T,"idleState",delay):R.Preparing?T("preparing"):T("none");
        planStatus.Text=remaining is long end?Labels.Format(T,"railTimer",LeftTime(end)):R.Preparing?T("preparing"):T("idlePending");
        if(rail.RowStyles[11].Height!=(planned?d.U(24):0))
        {
            rail.RowStyles[11].Height=planned?d.U(24):0;
            planStatus.Visible=planned;
        }
        buttons["startBroker"].Enabled=!R.Stopped && !R.Broker && !R.Starting && R.CanStartBroker && R.Audit;
        buttons["stopBroker"].Enabled=R.Broker || R.Starting;
        bool wake=!R.Stopped && !R.Executor && !R.Locked;
        bool standby=!R.Stopped && R.Executor && R.Active+R.Queued+view.Sessions.Length==0;
        // WinForms otherwise tabs into the shutdown field as the focused button disables.
        // Move only the focus we own, before enabling/disabling either service action.
        if((!wake && buttons["wake"].Focused) || (!standby && buttons["standby"].Focused))
            buttons["runtime"].Focus();
        buttons["wake"].Enabled=wake;
        buttons["standby"].Enabled=standby;
        ValidatePlan();
        buttons["restartManager"].Enabled=!R.Stopped && !R.Locked && !R.Starting && R.Active==0;
        buttons["clearPlan"].Enabled=R.IdlePlan!=null || R.ShutdownAt!=null || R.Preparing;
        RenderSettings(latest.Settings);
        Selection();
    }
    private void Selection()
    {
        if(rebuilding || ending || latest==null || !buttons.ContainsKey("grant"))return;
        buttons["sessionPause"].Enabled=!R.Stopped && Session is {Paused:false};
        buttons["sessionResume"].Enabled=!R.Stopped && Session is {Paused:true};
        buttons["release"].Enabled=Session!=null;
        buttons["approve"].Enabled=!R.Stopped && R.Audit && Ticket is {State:"Pending"};
        buttons["deny"].Enabled=!R.Stopped && Ticket is {State:"Pending"};
        buttons["revoke"].Enabled=Ticket?.State is "Active" or "Activating";
        bool adjust=Actor?.Items is {Length:>0};
        var grant=buttons["grant"];
        grant.Text=grant.AccessibleName=T(adjust?"adjustGrant":"grant");
        grant.Enabled=!R.Stopped && R.Audit && (adjust || Actor is {Rights.Length:0,Items:null}) && latest?.Groups!=null;
        buttons["stopAssist"].Visible=latest?.View.Actors.Any(x=>x.Items?.Any(i=>i.Key=="Assist")==true)==true;
        buttons["stopAssist"].Enabled=Actor?.Items?.Any(i=>i.Key=="Assist")==true;
        buttons["unassign"].Enabled=Actor is {Rights.Length:>0} or {Reviewer:true} or {Items.Length:>0};
    }
}

internal static class ScheduleInput
{
    public static bool TrySeconds(string text,out int seconds)=>
        int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out seconds) && seconds is >=0 and <=2592000;
}
