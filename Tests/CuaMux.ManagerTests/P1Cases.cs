using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;
namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void P1Cases()
    {
        Test("reservation cannot dispatch, binds exactly once and rebind rotates identity",async()=>
        {
            await using var h=new Host();
            var first=Field(await h.Run(h.A,new(Reserve)),"session");
            Check(!Data(await h.Run(h.A,new(Info))).GetProperty("bound").GetBoolean());
            Code(await h.Run(h.A,new(Click)),"SESSION_EXPIRED");
            var bind=new ClientCommand(Bind,Session:first,WindowId:"window");
            Code(await h.Run(h.B,bind),"SESSION_EXPIRED");
            Code(await h.Run(h.A,bind with {WindowId="none"}),"WINDOW_NOT_FOUND");
            Check(Field(await h.Run(h.A,bind),"session")==first);
            Code(await h.Run(h.A,bind),"SESSION_EXPIRED");
            var page=Field(await h.Run(h.A,new(Windows,Paged:true)),"resultId");
            Data(await h.Run(h.A,new(Tree)));
            Code(await h.Run(h.A,new(Rebind,Session:first,WindowId:"second")),"CONFIRM_REQUIRED");
            var other=Field(await h.Run(h.A,new(Rebind,Session:first,WindowId:"second",ConfirmAction:true)),"session");
            Check(other!=first);
            Code(await h.Run(h.A,new(Info,Session:first)),"SESSION_EXPIRED");
            Code(await h.Run(h.A,new(Snapshot)),"NO_SNAPSHOT");
            Code(await h.Run(h.A,new(Result,Id:page)),"RESULT_NOT_FOUND");
            Check(Data(await h.Run(h.A,new(Owner))).GetProperty("owners").GetArrayLength()==1);
        });
        Test("wrong privilege and unknown window do not detach a working session",async()=>
        {
            await using var h=new Lab();
            var id=await h.Open("normal");
            Code(await h.Send(new(Rebind,Session:id,WindowId:"admin",ConfirmAction:true)),"PERMISSION_REQUIRED");
            Check(Field(await h.Send(new(Info)),"session")==id);
        });
        Test("reservations count toward final exit and follow heartbeat expiration",async()=>
        {
            await using var h=new Host();
            Data(await h.Run(h.A,new(Reserve,LeaseSeconds:1)));
            Data(await h.Run(h.A,new(Stop,WhenNoSessions:true,IncludeSelf:true)));
            Data(await h.Run(h.A,new(Heartbeat,LeaseSeconds:3)));
            await h.Tick(1500);
            Check(Data(await h.Run(h.A,new(Status))).GetProperty("whenNoSessions").GetBoolean());
            Code(await h.Run(h.A,new(Standby)),"BUSY");
            await h.Tick(1600);
            Code(await h.Run(h.A,new(Status)),"SHUTTING_DOWN");
        });
        Test("session-free idle countdown restarts after a new session and ignores standby",()=>
        {
            var policy=new ClientCommand(Stop,WhenNoSessions:true,IdleSeconds:5);
            policy.Validate();
            var life=new Lifecycle(0){Pinned=true};
            life.Plan(policy,0);
            var cfg=new Settings{ExecutorIdleSeconds=1};
            Disposition Tick(long now,bool bound=false,bool ready=false)=>life.Evaluate(now,cfg,false,false,bound,false,ready);
            Check(Tick(2100,ready:true)==Disposition.Standby);
            Check(Tick(8000,true)==Disposition.None && life.IdleDeadline==null);
            Check(Tick(9000)==Disposition.None && life.IdleDeadline==14000);
            Check(Tick(13999)==Disposition.None && Tick(14000)==Disposition.Exit);
            return System.Threading.Tasks.Task.CompletedTask;
        });
        Test("input guard consistently distinguishes the deadline from caller disconnect",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            var guarded=new ClientCommand(Run,TimeoutMs:55,Steps:[new(ActionKind.Type,Foreground:true,Text:"never")]);
            for(int i=0;i<6;i++) Code(await h.Send(guarded),"DEADLINE_EXPIRED");
            using var abort=new CancellationTokenSource();
            abort.Cancel();
            Code(await h.Manager.CommandAsync(h.A,guarded,abort.Token),"CANCELLED");
            Check(h.Low.Count==0);
        });
        Test("closing a mismatched window or process cannot dispatch",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            var command=new ClientCommand(Run,Steps:[new(ActionKind.Close)],WindowId:"normal",ProcessId:10);
            Code(await h.Send(command with {WindowId="admin"}),"STALE_TARGET");
            Code(await h.Send(command with {ProcessId=11}),"STALE_TARGET");
            Check(h.Low.Count==0);
            var request=await h.Send(command);
            Code(request,"APPROVAL_REQUIRED");
            var id=request.Reply.Data!.Value.GetProperty("requestId").GetString()!;
            Data(await h.Send(new(Confirm,Id:id)));
            Code(await h.Send(command with {Approval=id,Queue=true}),"APPROVAL_INVALID");
            Data(await h.Send(command with {Approval=id}));
            Code(await h.Send(command with {Approval=id}),"APPROVAL_INVALID");
            Check(h.Low.Count==1);
        });
        Test("list and remove pages by actor and context without reusing IDs",async()=>
        {
            await using var h=new Host();
            var a=Field(await h.Run(h.A,new(Windows,Paged:true)),"resultId");
            var b=Field(await h.Run(h.A2,new(Windows,Paged:true)),"resultId");
            Check(Data(await h.Run(h.A,new(CommandKind.Results))).GetArrayLength()==1);
            Code(await h.Run(h.A2,new(DropResult,Id:a)),"RESULT_NOT_FOUND");
            Data(await h.Run(h.A,new(DropResult,Id:a)));
            Check(Field(await h.Run(h.A,new(Windows,Paged:true)),"resultId")!=a);
            Data(await h.Run(h.A,new(ClearResults)));
            Data(await h.Run(h.A2,new(Result,Id:b)));
            Check(Data(await h.Run(h.A,new(CommandKind.Results))).GetArrayLength()==0);
        });
        Test("latest snapshot is protected, historical expiry is lazy and removals stay isolated",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            await h.Open("normal",h.B);
            var a=Field(await h.Send(new(Tree)),"snapshot");
            var b=Field(await h.Send(new(Tree)),"snapshot");
            Code(await h.Send(new(DropSnapshot,Id:a),h.B),"NO_SNAPSHOT");
            Code(await h.Send(new(DropSnapshot,Id:b)),"CURRENT_SNAPSHOT");
            await h.Tick(301000);
            Code(await h.Send(new(Snapshot,Id:a)),"NO_SNAPSHOT");
            Data(await h.Send(new(Snapshot,Id:b)));
            var c=Field(await h.Send(new(Tree)),"snapshot");
            Data(await h.Send(new(DropSnapshot,Id:b)));
            Data(await h.Send(new(ClearSnapshots)));
            Data(await h.Send(new(Snapshot,Id:c)));
            Data(await h.Send(new(ClearSnapshots,IncludeCurrent:true)));
            Code(await h.Send(new(Snapshot)),"NO_SNAPSHOT");
            Check(Field(await h.Send(new(Tree)),"snapshot")!=c);
        });
        Test("paused queue policies scope cancellation, reject new tasks, hide other owners",async()=>
        {
            await using var h=new Host();
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.A,new(Pause)));
            var item=Field(await h.Run(h.A,new(Click,Queue:true)),"taskId");
            Check(Data(await h.Run(h.A,new(CommandKind.Tasks))).GetProperty("total").GetInt32()==1);
            Check(Data(await h.Run(h.B,new(CommandKind.Tasks))).GetProperty("total").GetInt32()==0);
            Data(await h.Run(h.A,new(Pause,Pending:"reject")));
            Code(await h.Run(h.A,new(Click,Queue:true)),"PAUSED");
            Data(await h.Run(h.A,new(Pause,Pending:"cancel")));
            Code(await h.Run(h.A,new(CommandKind.Task,Id:item)),"CANCELLED");
            Check(Data(await h.Run(h.A,new(CommandKind.Tasks))).GetProperty("total").GetInt32()==0);
        });
        foreach(string policy in new[]{"step","finish","cancel"})
        {
            Test("in-flight pause policy "+policy+" leaves dispatched work accounted for",async()=>
            {
                await using var h=new Host();
                var s=Field(await h.Run(h.A,new(Acquire,"window")),"session");
                h.Worker.BlockAt=1;
                var batch=h.Run(h.A,new(Run,Steps:[new(ActionKind.Click),new(ActionKind.Click)]));
                await h.Worker.Entered.Task;
                Code(await h.Run(h.A,new(Rebind,WindowId:"second",Session:s,ConfirmAction:true)),"BUSY");
                Data(await h.Run(h.A,new(Pause,InFlight:policy)));
                h.Worker.Finish.TrySetResult();
                Code(await batch,policy=="finish"?"OK":policy=="cancel"?"CANCELLED":"PAUSED");
                Data(await h.Run(h.A,new(Resume)));
            });
        }
        Test("CLI restart needs runtime right, explicit confirmation, matching epoch and no work",async()=>
        {
            await using var h=new Host();
            Data(await h.Run(h.A,new(Start)));
            var r=new ClientCommand(Restart,Epoch:0,ConfirmAction:true);
            Code(await h.Run(h.A,r with {ConfirmAction=null}),"CONFIRM_REQUIRED");
            Code(await h.Run(h.B,r),"CONTROL_REQUIRED");
            Code(await h.Run(h.A,r with {Epoch=1}),"STALE_STOP");
            Check(!h.Manager.RestartRequested);
            Data(await h.Run(h.A,r));
            Check(h.Manager.RestartRequested && !h.Manager.ReopenPanel);
        });
        Test("configuration hides paths and live diagnosis has a separate permission check",async()=>
        {
            await using var h=new Host();
            Data(await h.Run(h.A,new(Start)));
            Code(await h.Run(h.B,new(Config)),"CONTROL_REQUIRED");
            var list=Data(await h.Run(h.A,new(Config)));
            Check(!list.GetRawText().Contains("Screenshots") && list.EnumerateArray().Any(x=>x.GetProperty("key").GetString()=="desktop.snapshotIdleSeconds"));
            Code(await h.Run(h.B,new(Doctor,Live:true)),"CONTROL_REQUIRED");
            Check(Data(await h.Run(h.A,new(Doctor,Live:true))).GetProperty("live").GetBoolean());
            Code(await h.Run(h.A,new(Launch,"test",ConfirmAction:true)),"UNSUPPORTED");
            Throws<ProtocolException>(()=>new ClientCommand(Launch,"../file",ConfirmAction:true).Validate());
            Throws<ProtocolException>(()=>new ClientCommand(Launch,"test",Elevated:true,ConfirmAction:true).Validate());
            Throws<ProtocolException>(()=>new ClientCommand(Stop,WhenNoSessions:true,AfterSeconds:5).Validate());
        });
    }
}
