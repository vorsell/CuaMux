using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void FollowUpCases()
    {
        Test("strict, custom and loose frame rules, age and latest inside a batch",async()=>
        {
            var clock=new Clock();
            var worker=new DesktopDouble();
            await using var m=new Coordinator(worker,new(){Input=new(){FrameMode=FrameMode.Strict}},new Journal(),clock);
            var a=m.Connect(new("a","first")).Caller;
            Data(await m.CommandAsync(a,new(Acquire,"normal",ProbeMode:ProbeMode.Off)));
            ClientStep point=new(ActionKind.Click,Space:"window",X:1,Y:2);
            Code(await m.CommandAsync(a,new(Run,Steps:[point])),"FRAME_REQUIRED");
            var shot=new ClientStep(ActionKind.Capture,FrameMaxAgeSeconds:1);
            var result=await m.CommandAsync(a,new(Run,Steps:[shot,point with {Frame="latest"},shot]));
            var bundle=Data(result).GetProperty("captures");
            Check(result.Bytes.Length==2 && bundle.GetArrayLength()==2 &&
                bundle[1].GetProperty("offset").GetInt32()==1 && !bundle[0].GetProperty("actionable").GetBoolean() &&
                bundle[1].GetProperty("actionable").GetBoolean());
            Check(bundle[0].GetProperty("actionableReason").GetString()=="FRAME_REPLACED" &&
                !bundle[1].TryGetProperty("actionableReason",out _) &&
                Data(result).GetProperty("frameToWindow").GetRawText()==bundle[1].GetProperty("frameToWindow").GetRawText());
            var id=bundle[1].GetProperty("frame").GetProperty("id").GetString();
            clock.Add(1001);
            Code(await m.CommandAsync(a,new(Run,Steps:[point with {Frame=id}])),"STALE_FRAME");
            Code(await m.CommandAsync(a,new(Run,Steps:[shot,point with {Frame="latest"},point with {Frame="latest"}])),"STALE_REFERENCE");
            Code(await m.CommandAsync(a,new(Run,Steps:[shot,shot,shot,shot,shot])),"BATCH_LIMIT");
            Check(worker.Count==3);
            var custom=new InputSettings{FrameMode=FrameMode.Custom,RequireFrame=new(Client:true)};
            Check(custom.Requires("client") && custom.Requires("screenshot") && !custom.Requires("screen"));
            Check(FrameGeometry.Resolve(new(-900,33,220,130),new(8,31,204,91),null,13,10,"client")== (21,41));
            Throws<ProtocolException>(()=>FrameGeometry.Resolve(new(-900,33,220,130),new(8,31,204,91),null,204,0,"client"),"OUTSIDE_FRAME");
        });
        Test("unmapped captures stay readable but have no mapping or permission to dispatch",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            h.Low.ImageBounds=new(0,0,0,0);
            var shot=await h.Send(new(Shot));
            var reply=Data(shot);
            Check(shot.Bytes.Length==1 && !reply.GetProperty("frameActionable").GetBoolean());
            Check(Field(shot,"frameActionableReason")=="UNMAPPED_IMAGE_BOUNDS" && !reply.TryGetProperty("frameToWindow",out _));
            Check(!reply.GetProperty("captures")[0].TryGetProperty("frameToWindow",out _) &&
                h.Log.Events.Any(e=>e.Action=="Frame" && e.Outcome=="UNMAPPED_IMAGE_BOUNDS"));
            var id=reply.GetProperty("frame").GetProperty("id").GetString();
            Code(await h.Send(new(Run,Steps:[new(ActionKind.Click,Frame:id,X:1,Y:1)])),"OUTSIDE_FRAME");
            Check(h.Low.Count==1);
        });
        Test("capture expiry and invalidation are distinct even when a later step clears the binding",()=>
        {
            var frame=new FrameInfo("f",20,20,new(0,0,20,20),new(0,0,20,20),96);
            var image=new CapturedImage(0,frame,new("a","image/png",1),new byte[]{1},0,10,false);
            Check(image.Describe(null,10,false).ActionableReason=="FRAME_EXPIRED");
            Check(image.Describe(null,9,false).ActionableReason=="FRAME_INVALIDATED");
            Check(image.Describe("f",9,false) is {Actionable:true,ActionableReason:null,FrameToWindow:not null});
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("dispatch audit distinguishes delivery from focus without retaining coordinates or text",async()=>
        {
            await using var h=new Lab();
            h.Low.Focused=true;
            await h.Open("normal");
            Data(await h.Send(new(Run,Steps:[new(ActionKind.Click,Space:"window",X:7,Y:8),
                new(ActionKind.Type,Text:"private-input"),new(ActionKind.Capture),
                new(ActionKind.Click,Foreground:true,Frame:"latest",X:1,Y:2)])));
            var steps=h.Log.Events.Where(e=>e.Outcome=="Dispatching").ToArray();
            Check(steps.Length==4 && steps[0] is {Delivery:"background",Space:"window"} &&
                steps[1] is {Delivery:"background",Space:null} && steps[2] is {Delivery:null,Space:null} &&
                steps[3] is {Delivery:"foreground",Space:"screenshot"});
            var text=System.Text.Json.JsonSerializer.Serialize(h.Log.Events);
            Check(!text.Contains("private-input") && !text.Contains("\"X\":") && !text.Contains("\"Y\":"));
        });
        Test("two user pauses never resume an administrative hold, drain and clear keep receipts",async()=>
        {
            await using var h=new Host();
            Data(await h.Run(h.A,new(Start)));
            string b=Field(await h.Run(h.B,new(Acquire,"Editor")),"session");
            Data(await h.Run(h.A,new(Pause)));
            Data(await h.Run(h.B,new(Pause,Mine:true)));
            Data(await h.Run(h.B,new(Pause,Session:b)));
            var id=Field(await h.Run(h.B,new(Click,Queue:true)),"taskId");
            Data(await h.Run(h.B,new(Resume,Session:b,IncludeInput:true)));
            Data(await h.Run(h.B,new(Resume,Mine:true,IncludeInput:true)));
            Check(Data(await h.Run(h.B,new(Status))).GetProperty("paused").GetBoolean());
            Code(await h.Run(h.B,new(ClearQueue,All:true)),"CONTROL_REQUIRED");
            Check(Data(await h.Run(h.A,new(ClearQueue))).GetProperty("cancelled").GetInt32()==0);
            Check(Data(await h.Run(h.A,new(History,All:true))).GetProperty("total").GetInt32()==1);
            Check(Data(await h.Run(h.B,new(ClearQueue,Mine:true))).GetProperty("cancelled").GetInt32()==1);
            Code(await h.Run(h.B,new(CommandKind.Task,Id:id)),"CANCELLED");
            Data(await h.Run(h.A,new(Resume,IncludeInput:true)));
            Data(await h.Run(h.B,new(Pause,Mine:true,Pending:"drain")));
            Code(await h.Run(h.B,new(Click,Queue:true)),"PAUSED");
            Data(await h.Run(h.B,new(Resume,Mine:true)));
            Data(await h.Run(h.B,new(Click)));
        });
        for(int mode=0;mode<8;mode++)
        {
            int flags=mode;
            Test($"stop flags {flags}, admission, new defaults after cancellation",async()=>
            {
                await using var h=new Host();
                Data(await h.Run(h.A,new(Acquire,"Editor")));
                Data(await h.Run(h.B,new(Acquire,"Editor")));
                Data(await h.Run(h.A,new(Pause)));
                Data(await h.Run(h.A,new(Click,Queue:true)));
                Data(await h.Run(h.B,new(Click,Queue:true)));
                Data(await h.Run(h.A,new(Stop,AfterSeconds:60,IncludeSelf:(flags&1)!=0,
                    NoWaitForOthers:(flags&2)!=0,RejectNewTasks:(flags&4)!=0)));
                var status=Data(await h.Run(h.A,new(Status))).GetProperty("shutdownPlan");
                Check(status.GetProperty("includeSelf").GetBoolean()==((flags&1)!=0));
                Check(status.GetProperty("waitForOthers").GetBoolean()==((flags&2)==0));
                Check(status.GetProperty("blockers").EnumerateArray().Any(x=>x.GetString()=="tasks")==((flags&3)!=2));
                var admission=await h.Run(h.B,new(Click,Queue:true));
                Code(admission,(flags&4)!=0?"SHUTDOWN_PENDING":"OK");
                if((flags&4)!=0) Check(admission.Reply.Data!.Value.GetProperty("planId").GetString()==status.GetProperty("planId").GetString());
                Data(await h.Run(h.A,new(Stop,Cancel:true)));
                Data(await h.Run(h.A,new(Stop)));
                Data(await h.Run(h.B,new(Click,Queue:true)));
                Data(await h.Run(h.B,new(ClearQueue,Mine:true)));
                await h.Tick(1);
                Check(h.Manager.Exiting.IsCompleted);
            });
        }
        Test("rule matrix round trips, stopNow inherits stop until overridden, invalid entries rejected",()=>
        {
            var settings=SettingsPolicy.Patch(new(),[new("operationRules","{\"windows\":\"deny\",\"stop\":\"dialog\",\"stopNow\":\"twoStep\"}")],true);
            var field=SettingsPolicy.Describe(settings,new()).Single(x=>x.Key=="operationRules");
            Check(field.Current=="{}" && field.Saved.Contains("stopNow") && field.Delegable && field.Category=="safety");
            Check(OperationPolicy.Pick(settings,[],true)==ActionPolicy.TwoStep && OperationPolicy.Pick(settings,[])==ActionPolicy.Dialog);
            Check(OperationPolicy.Pick(settings,[new(ActionKind.Close)])==ActionPolicy.Deny);
            Check(SettingsPolicy.Patch(settings,[new(field.Key,"{}")],false).OperationRules==null);
            Throws<ProtocolException>(()=>SettingsPolicy.Patch(settings,[new(field.Key,"{\"unknown\":\"deny\"}")],true),"INVALID_CONFIG");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("direct action override, category rejection and no automatic system approvals",async()=>
        {
            var options=new Settings {OperationRules=new(){["input"]=ActionPolicy.Deny,["click"]=ActionPolicy.TwoStep,["stop"]=ActionPolicy.Dialog}};
            await using var h=new Host(options);
            Data(await h.Run(h.A,new(Acquire,"Editor")));
            Check(OperationPolicy.Pick(options,[new(ActionKind.Press,Key:"A")])==ActionPolicy.Deny);
            var pending=await h.Run(h.A,new(Click));
            Code(pending,"APPROVAL_REQUIRED");
            var id=pending.Reply.Data!.Value.GetProperty("requestId").GetString();
            Code(await h.Run(h.B,new(Confirm,Id:id)),"REVIEW_DENIED");
            Data(await h.Run(h.A,new(Confirm,Id:id)));
            Data(await h.Run(h.A,new(Click,Approval:id)));
            Code(await h.Run(h.A,new(Click,Approval:id)),"APPROVAL_INVALID");
            var stop=await h.Run(h.A,new(Stop));
            Code(stop,"APPROVAL_REQUIRED");
            Code(await h.Run(h.A,new(Confirm,Id:stop.Reply.Data!.Value.GetProperty("requestId").GetString())),"REVIEW_DENIED");
            Check(!h.Manager.Exiting.IsCompleted);
        });
        Test("profile updates keep scope, expire separately, disable unknown and reject duplicate assignments",()=>
        {
            var initial=PermissionGroups.Defaults();
            PermissionGroups.Validate(initial);
            Check(PermissionGroups.Resolve(initial,new("viewer",[new("observe","id_a")]),1)
                .All(item=>item.Session=="id_a" && !item.Key.Contains('.')));
            Throws<ProtocolException>(()=>PermissionGroups.Validate(initial with {Disabled=["Read"]}),"INVALID_GROUPS");
            var a=new Actor("test");
            a.ReplaceItems(PermissionGroups.Resolve(initial,new("operator",[new("observe"),new("sessions","id_a",5)]),1000),"operator");
            Check(a.Has(Rights.Read,1100,"id_b") && !a.Has(Rights.Sessions,1100,"id_b") && a.Has(Rights.Sessions,1100,"id_a"));
            Check(a.Has(Rights.Read,6001,"id_b") && !a.Has(Rights.Sessions,6001,"id_a"));
            var profile=initial with {Profiles=initial.Profiles.Select(g=>g.Id=="operator"?
                g with {Members=[..g.Members,"review"]}:g).ToArray()};
            Check(!PermissionGroups.Reconcile(profile,a,false,2000,initial).Any(x=>x.Key=="Review"));
            Check(PermissionGroups.Reconcile(profile,a,true,2000,initial).Single(x=>x.Key=="Review")
                is {Session:"id_a",Until:6000});
            var revised=initial with {Groups=initial.Groups.Select(g=>g.Id=="observe"?g with {Members=["Read","Assist"]}:
                g.Id=="assist"?g with {Members=[]}:g).ToArray()};
            var conservative=PermissionGroups.Reconcile(revised,a,false,2000);
            Check(conservative.All(x=>x.Key!="Assist" && x.Key!="Gui"));
            Check(PermissionGroups.Reconcile(revised,a,true,2000).Any(x=>x.Key=="Assist"));
            Throws<ProtocolException>(()=>PermissionGroups.Resolve(initial,new(null,[new("runtime","id_a")]),0),"SCOPE_DENIED");
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("group grants separate read, apply, save, guidance and revoke immediately",async()=>
        {
            var store=Storage();
            await using var m=new Coordinator(new Fake(),new(),new Journal(),store:store);
            var admin=m.Connect(new("admin","test")).Caller;
            var actor=m.Connect(new("read","test")).Caller;
            Data(await m.CommandAsync(admin,new(Start,Gui:GuiMode.Window)));
            int generation=m.PanelPlan().Generation;
            m.AttachPanel(generation,70);
            async Task<string> Act(PanelCommand q)=>(await m.PanelActionAsync(generation,70,q,default)).Code;
            var doc=PermissionGroups.Defaults();
            Check(await Act(new(PanelAction.Grant,actor.Id,0,GroupVersion:1,
                Selection:new(null,[new("observe"),new("inspect"),new("tune"),new("assist")])))=="OK");
            string key="desktop.cacheMiB";
            var read=Data(await m.CommandAsync(actor,new(CommandKind.Settings,"read",Setting:key)));
            int version=read.GetProperty("version").GetInt32();
            var apply=new ClientCommand(CommandKind.Settings,"apply",Version:version,Changes:[new(key,"72")]);
            Code(await m.CommandAsync(actor,apply with {Target="save"}),"SETTING_DENIED");
            Code(await m.CommandAsync(actor,new(CommandKind.Settings,"read",Setting:"desktop.library")),"SETTING_DENIED");
            Data(await m.CommandAsync(actor,apply));
            Check(!File.Exists(store.FilePath));
            Code(await m.CommandAsync(actor,apply),"CONFIG_CHANGED");
            Data(await m.CommandAsync(actor,new(Assist,"settings",Setting:key)));
            Check(m.ReadPanel().Guide?.Setting==key);
            var next=doc with {Groups=doc.Groups.Select(g=>g.Id=="tune"?g with {Members=g.Members.Where(x=>x!="apply."+key).ToArray()}:g).ToArray()};
            Check(await Act(new(PanelAction.SaveGroups,Groups:next))=="OK");
            Check(new PermissionGroups(store).Current.Revision==2);
            Check(await Act(new(PanelAction.SaveGroups,Groups:next))=="GROUPS_CHANGED");
            Code(await m.CommandAsync(actor,apply with {Version=m.ReadPanel().Settings!.Version}),"SETTING_DENIED");
            var peer=m.Connect(new("peer","test")).Caller;
            Check(await Act(new(PanelAction.Grant,peer.Id,0,GroupVersion:2,Selection:new(null,[new("assist")])))=="OK");
            Check(await Act(new(PanelAction.StopAssist,actor.Id,0))=="ACCESS_CHANGED");
            Check(await Act(new(PanelAction.StopAssist,actor.Id,actor.Actor.Access.Version))=="OK");
            Data(await m.CommandAsync(peer,new(Assist,"settings")));
            Code(await m.CommandAsync(actor,new(Assist,"settings")),"ASSIST_DENIED");
            var noStop=next with {Revision=2,Groups=next.Groups.Select(g=>g.Id=="safety"?g with {Members=[]}:g).ToArray()};
            Check(await Act(new(PanelAction.SaveGroups,Groups:noStop))=="OK");
            Check(!admin.Actor.Has(Rights.Stop,0) && admin.Actor.Has(Rights.Runtime,0));
        });
        Test("handoff rotates the owner credential once, verifies binding and drops privileges by default",async()=>
        {
            foreach(bool revoke in new[]{true,false})
            {
                await using var h=new Host(new(){Identity=new(RevokePrivilegedOnResume:revoke)});
                var id=Field(await h.Run(h.A,new(Acquire,"Editor")),"session");
                var request=new ClientOpen("label","main",Credential:h.Ticket,ResumeKind:"automatic",ResumeSession:id);
                Throws<ProtocolException>(()=>h.Manager.Connect(request with {Context="another"}),"SESSION_EXPIRED");
                var resumed=h.Manager.Connect(request);
                Check(resumed.Ready.Credential!=h.Ticket);
                Check(Field(await h.Run(resumed.Caller,new(Info)),"session")==id);
                Code(await h.Run(h.A,new(Status)),"STALE_CREDENTIAL");
                Throws<ProtocolException>(()=>h.Manager.Connect(request),"STALE_CREDENTIAL");
                Code(await h.Run(resumed.Caller,new(Pause)),revoke?"CONTROL_REQUIRED":"OK");
            }
        });
        Test("shared owner joins only an ordinary binding without inheriting rights",async()=>
        {
            await using var h=new Host(new(){Identity=new(ResumeMode.Shared)});
            var id=Field(await h.Run(h.A,new(Acquire,"Editor")),"session");
            var other=h.Manager.Connect(new("label","main",ResumeKind:"shared",ResumeSession:id));
            Check(other.Caller.Id!=h.A.Id && Field(await h.Run(other.Caller,new(Info)),"session")!=id);
            Code(await h.Run(other.Caller,new(Pause)),"CONTROL_REQUIRED");
        });
        Test("diff limits changes to a subtree and refuses an unidentified root",()=>
        {
            var old=new AxTree("old",[new("a","panel","A",AutomationId:"panel"),new("child","button","Go",Parent:"a",Depth:1),
                new("b","label","X")],true);
            var next=new AxTree("new",[new("n","panel","A",AutomationId:"panel"),new("kid","button","Go",Parent:"n",Depth:1),
                new("c","label","Y")],true);
            var q=new ClientCommand(Diff,Against:"old",AgainstNode:"a");
            foreach(var item in new[]{q,q with {Node="n"}})
                Check(Wire.Value(SnapshotDiff.Compare(old,next,item)).GetProperty("total").GetInt32()==0);
            Check(Wire.Value(SnapshotDiff.Compare(old,new("empty",[],false),q)).GetProperty("ambiguous").GetBoolean());
            return System.Threading.Tasks.Task.CompletedTask;
        });
    }
}
