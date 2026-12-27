using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;
namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void PanelCases()
    {
        static async Task<int> Open(Host host)
        {
            Data(await host.Run(host.A,new(Start,Gui:GuiMode.Window)));
            int generation=host.Manager.PanelPlan().Generation;
            host.Manager.AttachPanel(generation,70);
            return generation;
        }
        static async Task<string> Act(Host host,int gen,PanelCommand cmd)=>
            (await host.Manager.PanelActionAsync(gen,70,cmd,default)).Code;

        Test("panel group preview is read-only, scoped, versioned and expires with the actor",async ()=>
        {
            await using var h=new Host(new(){AutoAssign=false});
            int gen=await Open(h);
            Check(await Act(h,gen,new(PanelAction.Presence,Visible:true,Page:"settings",Notice:h.Manager.ReadPanel().Revision))=="OK");
            var view=h.Manager.ReadPanel().Groups!;
            Check(view.PreviewVersion==1);
            var actor=h.B.Actor;
            var cmd=new PanelCommand(PanelAction.Grant,actor.Id,actor.Access.Version,
                Selection:new(null,[new("observe",Seconds:1)]),GroupVersion:view.Document.Revision);
            Check(await Act(h,gen,cmd)=="OK");
            int version=actor.Access.Version;
            var next=GroupEdits.Move(view.Document,["read.gui.theme"],"observe");
            var preview=new PanelCommand(PanelAction.PreviewGroups,Groups:next);
            var result=await h.Manager.PanelActionAsync(gen,70,preview,default);
            var impact=result.Projection!.Single();
            Check(result.Code=="OK" && impact.Actor==actor.Id && impact.Version==version &&
                impact.Optional.Single().Key=="read.gui.theme" && impact.Optional.Single().Until==actor.Items.First().Until &&
                !actor.HasItem("read.gui.theme",h.Time.Now) && actor.Access.Version==version);
            Check(await Act(h,gen,preview with {Groups=next with {Revision=12}})=="GROUPS_CHANGED");
            Check(await Act(h,gen,preview with {Expand=[new(actor.Id,version)]})=="INVALID_PARAMS");
            await h.Tick(1200);
            Check(actor.Access.Version!=version && (await h.Manager.PanelActionAsync(gen,70,preview,default)).Projection!.Length==0);
            Check(await Act(h,gen,new(PanelAction.Unassign,actor.Id,version))=="ACCESS_CHANGED");
            Check(await Act(h,gen,new(PanelAction.Emergency))=="OK" && await Act(h,gen,preview)=="STOPPED");
        });
        Test("panel observations do not start worker, extend a binding or prevent standby",async ()=>
        {
            await using var h=new Host(new(){IdleSeconds=2,ExecutorIdleSeconds=2});
            var gen=await Open(h);
            Check(!h.Manager.ReadPanel().View.Runtime.Executor);
            Data(await h.Run(h.A,new(Acquire,"Editor",LeaseSeconds:1)));
            var original=h.Manager.ReadPanel().View.Sessions.Single();
            await h.Tick(800);
            Check(await Act(h,gen,new(PanelAction.Presence,Visible:true,Focused:true))=="OK");
            Check(original==h.Manager.ReadPanel().View.Sessions.Single());
            await h.Tick(300);
            Check(h.Manager.ReadPanel().View.Sessions.Length==0);
            await h.Tick(2100);
            Check(h.Worker.Generation==null && !h.Manager.Exiting.IsCompleted);
        });
        Test("panel restarts keep preferences, plan, pause and session ownership, reject old peers",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Check(await Act(h,gen,new(PanelAction.Preferences,Language:"en",Theme:"dark"))=="OK");
            Check(await Act(h,gen,new(PanelAction.Plan,Seconds:500))=="OK");
            Check(await Act(h,gen,new(PanelAction.Pause))=="OK");
            Data(await h.Run(h.A,new(Gui,"restart")));
            Check(await Act(h,gen,new(PanelAction.Resume))=="STALE_PANEL");
            h.Manager.DetachPanel(gen,null);
            h.Manager.AttachPanel(h.Manager.PanelPlan().Generation,71);
            var s=h.Manager.ReadPanel();
            Check(s.Theme=="dark" && s.Language=="en" && s.View.Runtime.Paused &&
                s.View.Runtime.ShutdownAt==h.Time.Now+500000);
        });
        Test("user panel restart preserves bindings and appearance and invalidates the previous panel",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Data(await h.Run(h.A,new(Acquire,"Editor")));
            Check(await Act(h,gen,new(PanelAction.Presence,Visible:true,Page:"runtime",Notice:h.Manager.ReadPanel().Revision))=="OK");
            Check(await Act(h,gen,new(PanelAction.Preferences,Language:"en",Theme:"dark"))=="OK");
            Check(await Act(h,gen,new(PanelAction.Idle,Seconds:90))=="OK");
            var before=h.Manager.ReadPanel();
            Check(await Act(h,gen,new(PanelAction.RestartPanel))=="OK");
            Check(!h.Manager.Exiting.IsCompleted && h.Manager.PanelPlan().Generation==gen+1);
            Check(await Act(h,gen,new(PanelAction.RestartManager,Epoch:before.View.Runtime.Epoch))=="STALE_PANEL");
            h.Manager.DetachPanel(gen,null);
            h.Manager.AttachPanel(gen+1,71);
            var after=h.Manager.ReadPanel();
            Check(after is {Page:"runtime",Mode:GuiMode.Window,Focus:true,Theme:"dark",Language:"en"});
            Check(after.View.Runtime.IdlePlan==90 && after.View.Sessions.Single()==before.View.Sessions.Single());
            Check(h.Log.Events.Any(e=>e.Action=="PanelRestartPanel" && e.Outcome=="OK"));
        });
        Test("manager restart preflights configuration and cannot clear an emergency or accept stale confirmation",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            var restart=new PanelCommand(PanelAction.RestartManager,Epoch:h.Manager.ReadPanel().View.Runtime.Epoch);
            h.Options=new(){IdleSeconds=0};
            Check(await Act(h,gen,restart)=="INVALID_CONFIG");
            h.Options=new();
            Check(await Act(h,gen,new(PanelAction.Emergency))=="OK");
            Check(await Act(h,gen,restart)=="STOPPED");
            int epoch=h.Manager.ReadPanel().View.Runtime.Epoch;
            Check(await Act(h,gen,new(PanelAction.Recover,Epoch:epoch))=="OK");
            Check(await Act(h,gen,restart)=="STALE_STOP");
            Check(!h.Manager.RestartRequested && !h.Manager.Exiting.IsCompleted);
        });
        Test("manager restart ends the current instance and opens a clean runtime page",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Data(await h.Run(h.A,new(Acquire,"Editor")));
            Check(await Act(h,gen,new(PanelAction.Plan,Seconds:60))=="OK");
            var restart=new PanelCommand(PanelAction.RestartManager,Epoch:h.Manager.ReadPanel().View.Runtime.Epoch);
            Check(await Act(h,gen,restart)=="OK");
            Check(h.Manager.Exiting.IsCompleted && h.Manager.RestartRequested && !h.Manager.PanelPlan().Wanted);
            Check(h.Log.Events.Any(e=>e.Action=="PanelRestartManager" && e.Source=="User" && e.Outcome=="OK"));
            Check(await Act(h,gen,restart)=="STALE_PANEL");
            await using var next=new Coordinator(new Fake(),new(),new Journal());
            next.OpenAfterRestart();
            var view=next.ReadPanel();
            Check(view is {Page:"runtime",Mode:GuiMode.Window,Focus:true} && view.View.Actors.Length==0 &&
                view.View.Sessions.Length==0 && view.View.Runtime.ShutdownAt==null && !view.View.Runtime.Executor);
            Throws<ProtocolException>(()=>next.Connect(new("label","main",Credential:h.Ticket)),"STALE_CREDENTIAL");
        });
        Test("unresponsive panel retries are bounded and explicit show restores availability",async ()=>
        {
            await using var h=new Host(new(){Gui=new(GuiMode.Tray,RestartLimit:1)});
            Data(await h.Run(h.A,new(Start)));
            Check(h.Manager.ReadPanel().Mode==GuiMode.Tray);
            int gen=h.Manager.PanelPlan().Generation;
            h.Manager.DetachPanel(gen,"PANEL_DISCONNECTED");
            Check(h.Manager.PanelPlan().Wanted);
            h.Manager.DetachPanel(gen,"PANEL_DISCONNECTED");
            Check(!h.Manager.PanelPlan().Wanted);
            Data(await h.Run(h.A,new(Gui,"show")));
            Check(h.Manager.PanelPlan().Wanted && h.Manager.ReadPanel().Focus);
            Data(await h.Run(h.A,new(Gui,"exit")));
            Check(!h.Manager.PanelPlan().Wanted && !h.Manager.Exiting.IsCompleted);
        });
        Test("agent view respects session scope, cannot become the panel, revocation is immediate",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            string first=Field(await h.Run(h.A,new(Acquire,"window")),"session");
            Data(await h.Run(h.A2,new(Acquire,"second")));
            Code(await h.Run(h.B,new(Gui,"view")),"GUI_DENIED");
            var who=h.Manager.ReadPanel().View.Actors.Single(a=>a.Id==h.B.Id);
            var grant=new PanelCommand(PanelAction.Grant,who.Id,who.Version,first,Rights:["Read","Gui"]);
            Check(await Act(h,gen,grant)=="OK");
            Check(Data(await h.Run(h.B,new(Gui,"view"))).GetProperty("sessions").GetArrayLength()==1);
            var page=Field(await h.Run(h.B,new(Gui,"view",Paged:true)),"resultId");
            Check(await Act(h,gen,grant)=="ACCESS_CHANGED");
            int v=h.Manager.ReadPanel().View.Actors.Single(a=>a.Id==h.B.Id).Version;
            Check(await Act(h,gen,grant with {Version=v})=="REVOKE_FIRST");
            Check(await Act(h,gen,new(PanelAction.Unassign,who.Id,v))=="OK");
            var revoked=Data(await h.Run(h.B,new(Status)));
            Check(revoked.GetProperty("access").GetString()=="None" && revoked.GetProperty("accessUntil").GetInt64()==0 &&
                revoked.GetProperty("assignmentVersion").GetInt32()>v && h.B.Actor.Access.Session==null);
            Code(await h.Run(h.B,new(Result,Id:page)),"RESULT_NOT_FOUND");
            Code(await h.Run(h.B,new(Gui,"view")),"GUI_DENIED");
        });
        Test("one user decision, no replay after withdrawal or expiry, only narrower grants",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Data(await h.Run(h.B,new(Acquire,"window")));
            var ask=new ClientCommand(Request,Kind:ApprovalKind.Elevation);
            Data(await h.Run(h.B,ask));
            var t=h.Manager.ReadPanel().View.Tickets.Single();
            var cmd=new PanelCommand(PanelAction.Approve,t.Id,t.Version,Seconds:30,Operations:1);
            Check(await Act(h,gen,cmd with {Version=t.Version+1})=="STALE_REQUEST");
            Check(await Act(h,gen,cmd with {Operations=t.Operations+1})=="SCOPE_DENIED");
            Data(await h.Run(h.B,new(Withdraw,Id:t.Id)));
            Check(await Act(h,gen,cmd)=="REQUEST_CLOSED");
            Data(await h.Run(h.B,ask));
            var expired=h.Manager.ReadPanel().View.Tickets.Single();
            await h.Tick(120000);
            Check(await Act(h,gen,cmd with {Id=expired.Id,Version=expired.Version})=="REQUEST_CLOSED");
            Data(await h.Run(h.B,ask));
            var current=h.Manager.ReadPanel().View.Tickets.Single();
            var decision=cmd with {Id=current.Id,Version=current.Version};
            Check(await Act(h,gen,decision)=="OK");
            Check(h.Manager.ReadPanel().View.Tickets.Single() is {Duration:30,Remaining:1});
            Check(await Act(h,gen,decision)=="REQUEST_CLOSED");
            Check(h.Log.Events.Any(x=>x.Source=="User"));
        });
        Test("cold notification opens only a live request once and never approves it",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog)});
            Data(await h.Run(h.A,new(Start,Gui:GuiMode.Off)));
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            var g=h.Manager.PanelPlan();
            Check(g.Wanted);
            h.Manager.AttachPanel(g.Generation,70);
            var n=h.Manager.ReadPanel().Notice!;
            Check(await Act(h,g.Generation,new(PanelAction.Pause))=="PANEL_HIDDEN");
            var click=new PanelCommand(PanelAction.Notification,Notice:n.Serial);
            Check(await Act(h,g.Generation,click)=="OK");
            Check(await Act(h,g.Generation,click)=="STALE_NOTIFICATION");
            var after=h.Manager.ReadPanel();
            Check(after.Page=="permissions" && after.Focus && after.View.Tickets.Single().State=="Pending");
        });
        Test("silent tray opens pending reviews and ignores a withdrawn request",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog),
                ApprovalNotification=new(Windows:false,Sound:false)});
            var gen=await Open(h);
            Check(await Act(h,gen,new(PanelAction.Hide))=="OK");
            var id=Field(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)),"requestId");
            Check(h.Manager.ReadPanel().Notice==null);
            Check(Data(await h.Run(h.A,new(Gui,"status"))).GetProperty("pending").GetInt32()==1);
            Check(await Act(h,gen,new(PanelAction.Show))=="OK");
            Check(h.Manager.ReadPanel().Page=="permissions");
            Data(await h.Run(h.B,new(Withdraw,Id:id)));
            Check(Data(await h.Run(h.A,new(Gui,"status"))).GetProperty("pending").GetInt32()==0);
            Code(await h.Run(h.B,new(Gui,"requests",Id:id)),"REQUEST_CLOSED");
        });
        Test("focused panel clears notices and blocks stale notification clicks",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog)});
            var gen=await Open(h);
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            var n=h.Manager.ReadPanel().Notice!;
            Check(n.Count==1);
            Check(await Act(h,gen,new(PanelAction.Presence,Visible:true,Focused:true))=="OK");
            Check(h.Manager.ReadPanel().Notice==null);
            Check(await Act(h,gen,new(PanelAction.Notification,Notice:n.Serial))=="STALE_NOTIFICATION");
            await h.Tick(12000);
            Check(h.Manager.ReadPanel().Notice==null);
        });
        Test("sound-only approval respects the batch timer without starting a panel",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog),
                ApprovalNotification=new(Windows:false)});
            Data(await h.Run(h.A,new(Start)));
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            Check(!h.Manager.PanelPlan().Wanted && h.Manager.ReadPanel().Notice==null);
            Check(h.Sounds.SequenceEqual([SoundCue.Notification]));
            await h.Tick(2100);
            Data(await h.Run(h.Manager.Connect(new("other","default")).Caller,new(Request,Kind:ApprovalKind.Management)));
            await h.Tick(7800);
            Check(h.Sounds.Count==1);
            await h.Tick(100);
            Check(h.Sounds.SequenceEqual([SoundCue.Notification,SoundCue.Notification]));
            await h.Tick(15000);
            Check(h.Sounds.Count==2 && !h.Manager.PanelPlan().Wanted);
        });
        Test("panel delivery, restart and focused requests cannot replay the approval tone",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog)});
            int gen=await Open(h);
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            var n=h.Manager.ReadPanel().Notice!;
            Check(await Act(h,gen,new(PanelAction.Delivered,Notice:n.Serial))=="OK");
            h.Manager.DetachPanel(gen,"PANEL_DISCONNECTED");
            h.Manager.AttachPanel(gen,70);
            Check(h.Manager.ReadPanel().Notice==n && h.Sounds.SequenceEqual([SoundCue.Notification]));
            Check(await Act(h,gen,new(PanelAction.Presence,Visible:true,Focused:true))=="OK");
            Check(await Act(h,gen,new(PanelAction.Delivered,Notice:n.Serial))=="STALE_NOTIFICATION");
            await h.Tick(12000);
            Data(await h.Run(h.Manager.Connect(new("other","default")).Caller,new(Request,Kind:ApprovalKind.Management)));
            Check(h.Sounds.Count==1 && h.Manager.ReadPanel().Notice==null);
        });
        Test("tray sleepers refresh on expiry and automatic retirement without taking a lease",async ()=>
        {
            await using var h=new Host(new(){IdleSeconds=3,ExecutorIdleSeconds=3});
            Data(await h.Run(h.A,new(Start,Gui:GuiMode.Tray)));
            h.Manager.AttachPanel(h.Manager.PanelPlan().Generation,70);
            Data(await h.Run(h.A,new(Acquire,"Editor",LeaseSeconds:1)));
            await h.Tick(100);
            var sleeping=h.Manager.PanelPlan().Changed;
            await h.Tick(500);
            Check(!sleeping.IsCompleted);
            await h.Tick(501);
            Check(sleeping.IsCompleted && h.Manager.ReadPanel().View.Sessions.Length==0);
            sleeping=h.Manager.PanelPlan().Changed;
            await h.Tick(3100);
            Check(sleeping.IsCompleted && !h.Manager.ReadPanel().View.Runtime.Executor && h.Sounds.Count==0);
        });
        Test("warning sounds once per fault interval, quiet switches reload and never affect banners",async ()=>
        {
            await using var h=new Host(new(){Requests=new(Management:ReviewMode.Dialog)});
            Data(await h.Run(h.A,new(Start)));
            h.Log.Healthy=false;
            await h.Tick(100);await h.Tick(100);
            Check(h.Sounds.SequenceEqual([SoundCue.Warning]));
            h.Log.Healthy=true;await h.Tick(100);
            h.Log.Healthy=false;await h.Tick(100);
            Check(h.Sounds.Count==2);
            h.Log.Healthy=true;await h.Tick(100);
            h.Options=h.Options with {Sounds=new(Enabled:false)};
            Data(await h.Run(h.A,new(Reload)));
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Management)));
            Check(h.Manager.ReadPanel().Notice!=null);
            Data(await h.Run(h.A,new(Emergency)));
            Check(h.Sounds.Count==2);
        });
        Test("pause is silent, repeated stops do not ring, failed recovery is not a resume",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Check(await Act(h,gen,new(PanelAction.Pause))=="OK");
            Check(await Act(h,gen,new(PanelAction.Resume))=="OK" && h.Sounds.Count==0);
            Check(await Act(h,gen,new(PanelAction.Emergency))=="OK");
            Check(await Act(h,gen,new(PanelAction.Emergency))=="OK");
            Check(h.Sounds.SequenceEqual([SoundCue.EmergencyStop]));
            var epoch=h.Manager.ReadPanel().View.Runtime.Epoch;
            h.Worker.Control=_=>System.Threading.Tasks.Task.FromException(new IOException());
            Check(await Act(h,gen,new(PanelAction.Recover,Epoch:epoch))!="OK");
            Check(h.Manager.ReadPanel().View.Runtime is {StopFault:true,Stopped:true});
            await h.Tick(100);
            Check(h.Sounds.SequenceEqual([SoundCue.EmergencyStop,SoundCue.Warning]));
            h.Worker.Control=null;
            Check(await Act(h,gen,new(PanelAction.Recover,Epoch:epoch))=="OK");
            Check(!h.Manager.ReadPanel().View.Runtime.StopFault);
            Check(h.Sounds.SequenceEqual([SoundCue.EmergencyStop,SoundCue.Warning,SoundCue.Resume]));
        });
        Test("user stop and recovery require the current epoch",async ()=>
        {
            await using var h=new Host();
            int gen=await Open(h);
            Check(await Act(h,gen,new(PanelAction.Emergency))=="OK");
            var stop=h.Manager.ReadPanel().View.Runtime;
            Check(stop.Stopped && stop.Confirmed);
            Check(await Act(h,gen,new(PanelAction.Wake))=="STOPPED");
            Check(await Act(h,gen,new(PanelAction.Recover,Epoch:stop.Epoch+1))!="OK");
            Check(await Act(h,gen,new(PanelAction.Recover,Epoch:stop.Epoch))=="OK");
            Check(!h.Manager.ReadPanel().View.Runtime.Stopped);
        });
    }
}
