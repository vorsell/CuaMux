using CuaMux.Platform;
using CuaMux.Platform.Windows;
using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;
using Async=System.Threading.Tasks.Task;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private sealed class TestListener(Action<StopPress> notify,string? failure=null) : IStopListener
    {
        public Task<bool> WaitForReleaseAsync(EmergencyStopSettings previous, EmergencyStopSettings next) =>
            System.Threading.Tasks.Task.FromResult(!Held);
        public bool Held {get;set;}
        public bool Ready {get;private set;}=failure==null;
        public string? Error=>failure;
        public void Fire() { if(Ready) notify(new(100,42)); }
        public void Dispose()=>Ready=false;
    }

    private static void EmergencyCases()
    {
        Test("hotkey grammar, defaults and invalid combinations",()=>
        {
            Check(!new Settings().EmergencyStop.Enabled && new Settings().EmergencyStop.Hotkey=="Ctrl+F10");
            Check(StopKey.Parse("ctrl + F10")==new StopKey(121,2));
            Check(StopKey.Parse("Win+Shift+Alt+Ctrl+Q")==new StopKey(81,15));
            foreach(string key in new[]{"Ctrl+Ctrl+A","A","1","F12","F0","F25","Ctrl+","Fn+F10","Ctrl++F10"})
                Throws<ProtocolException>(()=>StopKey.Parse(key),"INVALID_HOTKEY");
            return Async.CompletedTask;
        });

        Test("only physical edges count, both Ctrl keys, repeats, matching up, pass-through and held handoff",()=>
        {
            foreach(bool consume in new[]{true,false})
            {
                var c=new StopChord(StopKey.Parse("Ctrl+F10"),consume);
                bool Edge(int vk,int flags=0,bool fires=false)
                {
                    bool eat=c.Handle(vk,flags,out bool actual);
                    Check(fires==actual);
                    return eat;
                }
                foreach(int injected in new[]{2,16,18})
                {
                    Check(!Edge(162,injected) && !Edge(121,injected) && !Edge(121,128|injected));
                    Check(!Edge(121) && !Edge(121,128)); // injected Ctrl + real F10
                    Edge(162);
                    Check(!Edge(121,injected) && !Edge(121,128|injected)); // real Ctrl + injected F10
                    Edge(163); Edge(162,128); Edge(163,144);
                    Check(Edge(121,0,true)==consume);
                    for(int n=0;n<50;n++) Check(Edge(121)==consume);
                    Edge(163,128);
                    Check(Edge(121,128)==consume);
                }
                Edge(162); Edge(160); Check(!Edge(121)); Edge(121,128);
                var held=new StopChord(StopKey.Parse("F10"),consume,true);
                Check(!held.Handle(121,0,out bool press) && !press);
                held.Handle(121,128,out _);
                Check(held.Handle(121,0,out press)==consume && press);
            }
            return Async.CompletedTask;
        });

        Test("strict signal envelope round trips idle, armed, ready and matched messages",()=>
        {
            var scope=new Scope("manager","generation");
            foreach(var cmd in new[]{new ArmStop(scope),new ArmStop(scope,new(true))})
                Check(Wire.Decode<ArmStop>(Wire.Encode(cmd))==cmd);
            foreach(var evt in new[]{new StopSignal(scope,true),new StopSignal(scope,false,"HOOK_FAILED"),
                new StopSignal(scope,true,Press:new(45,123)),new StopSignal(scope,true,ForegroundPid:42,Foreground:Privilege.Elevated)})
                Check(Wire.Decode<StopSignal>(Wire.Encode(evt))==evt);
            return Async.CompletedTask;
        });

        Test("listener handoff joins first, rejects stale source and restores on loss or negative ack",()=>
        {
            int calls=0;
            TestListener? local=null;
            using var l=new StopListeners(new(true),(_,a)=>local=new(a));
            l.Fired+=(_,_)=>calls++;
            var current=new Scope("test","current");
            var stale=new Scope("test","stale");
            l.Start();
            var first=local!;
            Check(l.Handoff(current).Settings!=null && !first.Ready && !l.ElevatedReady);
            l.Signal(new(stale,true,null,new(10,42)));
            l.Signal(new(current,true,null));
            Check(l.ElevatedReady && calls==0);
            l.Signal(new(current,true,null,new(12,42)));
            l.Restore(stale,"unexpected");
            Check(l.ElevatedReady && calls==1);
            l.Detaching(current);
            Check(!l.ElevatedReady && !local!.Ready);
            l.Restore(current,"BROKER_EXITED");
            Check(local!.Ready && first!=local);
            l.Handoff(stale);
            l.Signal(new(stale,false,"HOOK_FAILED"));
            Check(local.Ready && !l.ElevatedReady);
            using var off=new StopListeners(new(),(_,_)=>throw new Exception());
            off.Start();
            Check(off.Handoff(current).Settings==null);
            using var fixedLocal=new StopListeners(new(true,FollowElevation:false),(_,a)=>local=new(a));
            fixedLocal.Start();
            Check(fixedLocal.Handoff(current).Settings==null && local.Ready);
            return Async.CompletedTask;
        });

        Test("a held physical key vetoes rebinding before the active listener is removed",async()=>
        {
            var original=new EmergencyStopSettings(true);
            var next=original with {Hotkey="F8"};
            TestListener? local=null;
            using var l=new StopListeners(original,(_,f)=>local=new(f));
            l.Start();
            var first=local!;
            first.Held=true;
            await Reject<ProtocolException>(()=>l.ChangeAsync(next),"HOTKEY_HELD");
            Check(first==local && first.Ready && l.Current==original);
            first.Held=false;
            await l.ChangeAsync(next);
            Check(first!=local && !first.Ready && local!.Ready && l.Current==next);
        });

        Test("switching listener owner, rollback after conflict and disarming without starting a broker",async()=>
        {
            var original=new EmergencyStopSettings(true);
            var scope=new Scope("local","gen");
            TestListener? local=null;
            using var l=new StopListeners(original,(cfg,f)=>local=new(f,cfg.Hotkey=="F9"?"HOTKEY_CONFLICT":null));
            l.Start();
            int calls=0;
            Task<StopSignal> Arm(ArmStop command)
            {
                Check(command.Scope==scope && command.Request!=null && local?.Ready!=true);
                calls++;
                bool busy=command.Settings?.Hotkey=="F9";
                return Async.FromResult(new StopSignal(scope,command.Settings!=null && !busy,
                    busy?"HOTKEY_CONFLICT":null,Receipt:command.Request));
            }
            await Reject<ProtocolException>(()=>l.ChangeAsync(original with {Hotkey="F9"}),"HOTKEY_CONFLICT");
            Check(l.Current==original && local!.Ready);
            var next=original with {Hotkey="F8",Consume=false};
            await l.ChangeAsync(next,scope,Arm);
            Check(l.Current==next && calls==1 && l.ElevatedReady && !local!.Ready);
            await Reject<ProtocolException>(()=>l.ChangeAsync(next with {Hotkey="F9"},scope,Arm),"HOTKEY_CONFLICT");
            Check(l.Current==next && calls==3 && l.ElevatedReady);
            await l.ChangeAsync(next with {FollowElevation=false},scope,Arm);
            Check(!l.ElevatedReady && local!.Ready && calls==4);
            await l.ChangeAsync(next with {Enabled=false},scope,Arm);
            Check(!l.ElevatedReady && !local!.Ready && calls==4);
            await l.ChangeAsync(original);
            Check(local!.Ready && l.Current==original);
        });
        Test("a failed hook switch preserves the entire run, a failed rollback fences it",async()=>
        {
            var options=new EmergencyStopSettings(true);
            int starts=0;
            using var listeners=new StopListeners(options,(opt,f)=>new TestListener(f,
                ++starts>3 || opt.Hotkey=="F9"?"LISTENER_BUSY":null));
            await using var m=new Coordinator(new Fake(),new(){EmergencyStop=options},new Journal(),stopListeners:listeners);
            var user=m.Connect(new("local","test")).Caller;
            Data(await m.CommandAsync(user,new(Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,20);
            await m.PanelActionAsync(gen,20,new(PanelAction.Presence,Page:"settings",Visible:true,
                Notice:m.ReadPanel().Revision),default);
            async Task<string> Apply()=> (await m.PanelActionAsync(gen,20,new(PanelAction.ApplySettings,
                Version:m.ReadPanel().Settings!.Version,Changes:[new("idleSeconds","500"),new("emergencyStop.hotkey","F9")]),default)).Code;
            Check(await Apply()=="LISTENER_BUSY");
            Check(m.ReadPanel().View.Runtime is {Hook:true,IdleSeconds:60,StopHotkey:"Ctrl+F10",Stopped:false});
            Check(await Apply()=="LISTENER_LOST");
            Check(m.ReadPanel().View.Runtime is {Hook:false,Stopped:true,StopFault:true});
        });

        Test("stop during rebind remains latched and rejects uncommitted settings",async()=>
        {
            var old=new EmergencyStopSettings(true);
            var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var proceed=new ManualResetEventSlim();
            using var listeners=new StopListeners(old,(cfg,fire)=>
            {
                if(cfg.Hotkey=="F9")
                {
                    started.TrySetResult();
                    if(!proceed.Wait(5000)) throw new TimeoutException();
                }
                return new TestListener(fire);
            });
            await using var m=new Coordinator(new Fake(),new(){EmergencyStop=old},new Journal(),stopListeners:listeners);
            var caller=m.Connect(new("test","thread")).Caller;
            Data(await m.CommandAsync(caller,new(Start,Gui:GuiMode.Window)));
            int gen=m.PanelPlan().Generation;
            m.AttachPanel(gen,42);
            await m.PanelActionAsync(gen,42,new(PanelAction.Presence,Page:"settings",Visible:true,
                Notice:m.ReadPanel().Revision),default);
            var version=m.ReadPanel().Settings!.Version;
            var edit=m.PanelActionAsync(gen,42,new(PanelAction.ApplySettings,Version:version,
                Changes:[new("emergencyStop.hotkey","F9")]),default);
            try
            {
                await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(m.ReadPanel().View.Runtime.HotkeySwitching);
                Check((await m.PanelActionAsync(gen,42,new(PanelAction.Emergency),default)).Code=="OK");
            }
            finally {proceed.Set();}
            Check((await edit).Code=="CONFIG_CHANGED");
            Check(m.ReadPanel().View.Runtime is {HotkeySwitching:false,Stopped:true,Hook:true,StopHotkey:"Ctrl+F10"});
        });

        Test("wrong acknowledgements and lost signal channel never promote a new binding",async()=>
        {
            var before=new EmergencyStopSettings(true);
            var next=before with {Hotkey="F8"};
            var scope=new Scope("test","generation");
            foreach(string problem in new[]{"lost","stale","other","contradiction","press"})
            {
                using var l=new StopListeners(before,(_,fire)=>new TestListener(fire));
                l.Start();
                Task<StopSignal> Exchange(ArmStop cmd)
                {
                    var receipt=new StopSignal(scope,true,Receipt:cmd.Request);
                    return problem switch
                    {
                        "lost"=>Async.FromException<StopSignal>(new EndOfStreamException()),
                        "stale"=>Async.FromResult(receipt with {Receipt="stale"}),
                        "other"=>Async.FromResult(receipt with {Scope=new("test","stale")}),
                        "contradiction"=>Async.FromResult(receipt with {Error="HOOK_FAILED"}),
                        _=>Async.FromResult(receipt with {Press=new(10,1)})
                    };
                }
                await Reject<ProtocolException>(()=>l.ChangeAsync(next,scope,Exchange),"LISTENER_LOST");
                Check(l.Current==before && !l.ElevatedReady);
                Check(!Wire.Value(l.Describe(false)).GetProperty("hookReady").GetBoolean());
                l.Restore(scope,"BROKER_EXITED");
                Check(Wire.Value(l.Describe(false)).GetProperty("hookReady").GetBoolean());
            }
        });

        Test("in-flight press survives handback but not broker retirement",async()=>
        {
            var current=new EmergencyStopSettings(true);
            var scope=new Scope("test","old");
            int presses=0;
            using var l=new StopListeners(current,(_,fire)=>new TestListener(fire));
            l.Fired+=(_,_)=>presses++;
            l.Start();
            l.Handoff(scope);
            l.Signal(new(scope,true));
            await l.ChangeAsync(current with {FollowElevation=false},scope,cmd=>
                Async.FromResult(new StopSignal(scope,false,Receipt:cmd.Request)));
            var press=new StopSignal(scope,true,Press:new(101,42));
            l.Signal(press);
            Check(presses==1 && !l.ElevatedReady);
            l.Restore(scope,"BROKER_CLOSED");
            l.Signal(press);
            Check(presses==1 && !l.ElevatedReady);
        });

        Test("policy-only edit keeps the active hook, startup exception restores it",async()=>
        {
            var original=new EmergencyStopSettings(true);
            int created=0;
            using var l=new StopListeners(original,(cfg,fire)=>
            {
                if(cfg.Hotkey=="F9") throw new InvalidOperationException();
                created++;
                return new TestListener(fire);
            });
            l.Start();
            var policy=original with {RequireManualResume=false};
            await l.ChangeAsync(policy);
            Check(created==1 && l.Current==policy);
            await Reject<ProtocolException>(()=>l.ChangeAsync(policy with {Hotkey="F9"}),"HOOK_FAILED");
            Check(created==2 && l.Current==policy && Wire.Value(l.Describe(false)).GetProperty("hookReady").GetBoolean());
        });

        Test("hook readiness does not imply foreground or secure desktop coverage",()=>
        {
            Check(StopListeners.Coverage(true,false,true,Privilege.Standard)=="sufficient");
            Check(StopListeners.Coverage(true,false,true,Privilege.Elevated)=="insufficient");
            Check(StopListeners.Coverage(true,true,true,Privilege.Elevated)=="sufficient");
            Check(StopListeners.Coverage(true,true,true,Privilege.Unknown)=="unknown");
            Check(StopListeners.Coverage(true,true,false,Privilege.Standard)=="secureDesktop");
            Check(StopListeners.Coverage(false,true,true,Privilege.Standard)=="inactive");
            return Async.CompletedTask;
        });

        Test("physical and panel stops share the fence, client cannot downgrade or resume them",async()=>
        {
            TestListener? key=null;
            var config=new EmergencyStopSettings(true);
            using var l=new StopListeners(config,(_,a)=>key=new(a));
            await using var h=new Host(new(){EmergencyStop=config},l);
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.B,new(Acquire,"second")));
            Data(await h.Run(h.A,new(Tree)));
            Data(await h.Run(h.A,new(Pause)));
            Data(await h.Run(h.B,new(Click,Queue:true)));
            key!.Fire();
            var state=Data(await h.Run(h.A,new(Status)));
            Check(state.GetProperty("stop").GetProperty("origin").GetString()=="local");
            Check(state.GetProperty("queued").GetInt32()==0);
            Check(state.GetProperty("execution").GetProperty("cancelled").GetInt64()==1);
            Code(await h.Run(h.B,Lab.Ask()),"STOPPED");
            Code(await h.Run(h.B,new(Shot)),"STOPPED");
            Data(await h.Run(h.A,new(Emergency)));
            Code(await h.Run(h.A,new(Resume,Epoch:2)),"USER_RESUME_REQUIRED");
            h.Manager.Panel(true,true);
            Data(await h.Manager.PanelEmergencyAsync());
            await Reject<ProtocolException>(()=>h.Manager.PanelEmergencyAsync(2),"STALE_STOP");
            Data(await h.Manager.PanelEmergencyAsync(3));
            Code(await h.Run(h.A,new(Resume,Epoch:3)),"STALE_STOP");
            Check(Data(await h.Run(h.A,new(Status))).GetProperty("paused").GetBoolean());
            Code(await h.Run(h.A,new(Snapshot)),"NO_SNAPSHOT");
            Data(await h.Run(h.A,new(Resume,IncludeInput:true)));
            Check(h.Worker.Writes==0);
        });

        Test("global stop and resume may be delegated separately to a scoped session manager",async()=>
        {
            await using var h=new Host(new(){Management=new(SessionStop:true)});
            var sid=Field(await h.Run(h.A,new(Acquire,"window")),"session");
            h.Manager.SetAccess(h.B,Rights.Sessions,sid);
            Code(await h.Run(h.B,new(Pause)),"CONTROL_REQUIRED");
            Data(await h.Run(h.B,new(Emergency)));
            Code(await h.Run(h.B,new(Resume,Epoch:1)),"CONTROL_REQUIRED");
            Data(await h.Run(h.A,new(Resume,Epoch:1)));
            h.Manager.SetAccess(h.B,Rights.Stop);
            Data(await h.Run(h.B,new(Emergency)));
            Code(await h.Run(h.B,new(Resume,Epoch:2)),"CONTROL_REQUIRED");
            h.Manager.SetAccess(h.B,Rights.Resume);
            Data(await h.Run(h.B,new(Resume,Epoch:2)));
            Code(await h.Run(h.B,new(Emergency)),"CONTROL_REQUIRED");
        });

        Test("retained permit keeps quota, accepts revocation while stopped, no old results",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            string grant=await h.Allow(3);
            Data(await h.Send(new(Tree)));
            Data(await h.Send(new(Emergency)));
            Code(await h.Send(new(Tree)),"STOPPED");
            Data(await h.Send(new(Resume,Epoch:1)));
            Data(await h.Send(new(Tree)));
            Data(await h.Send(new(Emergency)));
            Data(await h.Send(new(Revoke,Id:grant)));
            Data(await h.Send(new(Resume,Epoch:2)));
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Check(h.Broker.Inner.Count==2);
        });

        Test("a newer physical stop survives an in-flight client resume and a stale acknowledgement",async()=>
        {
            TestListener? key=null;
            var settings=new EmergencyStopSettings(true);
            using var listeners=new StopListeners(settings,(_,action)=>key=new(action));
            await using var h=new Host(new(){EmergencyStop=settings},listeners);
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.A,new(Emergency)));
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Worker.Control=async resume=>
            {
                if(resume) {entered.SetResult();await release.Task;}
            };
            var resuming=h.Run(h.A,new(Resume,Epoch:1));
            await entered.Task;
            key!.Fire();
            release.SetResult();
            Code(await resuming,"STALE_STOP");
            Code(await h.Run(h.A,new(Click)),"STOPPED");
            Code(await h.Run(h.A,new(Resume,Epoch:2)),"USER_RESUME_REQUIRED");
            Check(h.Worker.Writes==0);
        });

        Test("a failed stop ACK stays fenced and reports the failure until explicitly reconciled",async()=>
        {
            await using var h=new Host(new(){EmergencyStop=new(RequireManualResume:false)});
            Data(await h.Run(h.A,new(Acquire,"window")));
            h.Worker.Control=_=>throw new IOException("lost ack");
            Code(await h.Run(h.A,new(Emergency)),"BACKEND_UNAVAILABLE");
            await h.Tick(2000);
            var status=Data(await h.Run(h.A,new(Status)));
            Check(status.GetProperty("stop").GetProperty("stopError").GetString()=="STOP_UNCONFIRMED");
            Code(await h.Run(h.A,new(Click)),"STOPPED");
            Code(await h.Run(h.A,new(Resume,Epoch:1)),"STALE_STOP");
            h.Worker.Control=null;
            Data(await h.Run(h.A,new(Emergency)));
            Data(await h.Run(h.A,new(Resume,Epoch:2)));
        });

        Test("an outstanding UAC decision cannot re-enable stopped work",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            h.Broker.Prompt=new(TaskCreationOptions.RunContinuationsAsynchronously);
            h.Broker.Approval=new(TaskCreationOptions.RunContinuationsAsynchronously);
            string ticket=Field(await h.Send(Lab.Ask()),"requestId");
            var decision=h.Send(new(Confirm,Id:ticket));
            await h.Broker.Prompt.Task;
            Data(await h.Send(new(Emergency)));
            h.Broker.Approval.SetResult();
            Check(!(await decision).Reply.Ok);
            Data(await h.Send(new(Resume,Epoch:1)));
            Data(await h.Send(new(BrokerStop)));
            Check(h.Broker.Generation==null && h.Broker.Inner.Count==0);
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
        });

        Test("stopped in-flight elevated read accounts once and drops late data across resume",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Allow(3);
            h.Broker.Inner.Block=true;
            var batch=h.Send(new(Run,Steps:[new(ActionKind.Tree),new(ActionKind.Tree)]));
            await h.Broker.Inner.Entered.Task;
            Data(await h.Send(new(Emergency)));
            Data(await h.Send(new(Resume,Epoch:1)));
            h.Broker.Inner.Continue.SetResult();
            Code(await batch,"STOPPED");
            Check(h.Broker.Inner.Count==1 && h.Log.Events.Count(x=>x.Action=="ElevatedStep")==1);
            Check(Data(await h.Send(new(Info))).GetProperty("remaining").GetInt32()==2);
            Data(await h.Send(new(Tree)));
        });

        Test("optional auto resume waits for cleanup, never restarts interrupted input",async()=>
        {
            await using var h=new Host(new(){EmergencyStop=new(RequireManualResume:false)});
            Data(await h.Run(h.A,new(Acquire,"window")));
            h.Worker.BlockAt=1;
            var batch=h.Run(h.A,new(Run,Steps:[new(ActionKind.Click),new(ActionKind.Click)]));
            await h.Worker.Entered.Task;
            Data(await h.Run(h.A,new(Emergency)));
            await h.Tick(1200);
            Code(await h.Run(h.A,new(Shot)),"STOPPED");
            h.Worker.Finish.SetResult();
            Code(await batch,"STOPPED");
            await h.Tick(1);
            for(int i=0;i<100 && Data(await h.Run(h.A,new(Status))).GetProperty("stopped").GetBoolean();i++)
                await Async.Delay(5);
            Data(await h.Run(h.A,new(Shot)));
            Check(h.Worker.Writes==1);
        });
    }
}
