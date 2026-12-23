using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;
using static CuaMux.Contracts.CommandKind;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private sealed class DesktopDouble(bool high=false):IExecutor
    {
        internal string Key=new('a',64);
        internal bool Block,Fail,Uncertain;
        internal Bounds? ImageBounds;
        internal volatile bool Focused, Inside, Missing;
        internal int Left;
        internal TaskCompletionSource Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<IReadOnlyList<Window>> ListAsync(Deadline deadline,CancellationToken token)
        {
            IReadOnlyList<Window> sample=Missing?[]:Windows;
            Sampled.TrySetResult();
            return System.Threading.Tasks.Task.FromResult(sample);
        }
        internal int Count;
        internal TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Continue=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Privilege Foreground {get;set;}=Privilege.Standard;
        public bool Simulated=>false;
        public string? Generation{get;private set;}
        public IReadOnlyList<Window> Windows=>[Window("normal",10,Privilege.Standard),Window("admin",11,
            high?Privilege.Elevated:Privilege.Unknown)];
        private Window Window(string name,int pid,Privilege level)
        {
            var id=(high?"broker_":"")+name;
            return new(id,"Editor",new(id,"Editor",pid,"Code",level,new(Left,0,20,20),96,"normal",Focused,Inside))
                {Match=name=="admin"?Key:new string('b',64)};
        }
        public Task EnsureAsync(CancellationToken token){Generation??=Protocol.NewId();return System.Threading.Tasks.Task.CompletedTask;}
        public Task RetireAsync(){Generation=null;return System.Threading.Tasks.Task.CompletedTask;}
        public Task HaltAsync(bool resume)=>System.Threading.Tasks.Task.CompletedTask;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public async Task<Reply> StepAsync(string generation,string window,ClientStep step,Deadline d,CancellationToken token)
        {
            Check(generation==Generation && Windows.Any(w=>w.Id==window));
            Count++;
            if(Block) {Entered.TrySetResult();await Continue.Task.WaitAsync(TimeSpan.FromSeconds(4));}
            var scope=new Scope("test",generation);
            if(Fail || Uncertain) return new(ExecutionResult.Interrupted(new(scope,0,new(window,generation),
                [new(StepKind.Desktop,Operation:step)],1000,d.ExpiresAtMs),Failure.ExecutionFailed,Uncertain));
            if(step.Action==ActionKind.Capture)
            {
                var frame=new FrameInfo(Protocol.NewId(),20,20,new(0,0,20,20),new(Left,0,20,20),96,ImageBounds);
                return new(new(scope,0,[new(0,StepStatus.Completed,Dispatch.NotSent,Cleanup.NotRequired)],
                    new("pixels","image/png",1),frame),new byte[]{1});
            }
            if(step.Action is ActionKind.Tree or ActionKind.Probe)
            {
                var data=DesktopPayload.Encode(new AxTree(Protocol.NewId(),[new("node","button","label")]));
                return new(new(scope,0,[new(0,StepStatus.Completed,Dispatch.NotSent,Cleanup.NotRequired)],
                    new("payload","application/json",data.Length)),data);
            }
            return new(new(scope,0,[new(0,StepStatus.Completed,step.Writes?Dispatch.Sent:Dispatch.NotSent,Cleanup.NotRequired)]));
        }
    }

    private sealed class BrokerDouble:IBroker
    {
        public readonly DesktopDouble Inner=new(true);
        public string? Generation{get;private set;}
        public int Starts;
        public bool Cancel;
        public TaskCompletionSource? Prompt,Approval;
        private BrokerRelay? relay;
        private ExecutionGate? gate;
        private int serial;
        public Task StartAsync(CancellationToken token)
        {
            Starts++;
            if(Prompt!=null)
            {
                Prompt.TrySetResult();
                return DelayedStartAsync();
            }
            if(Cancel)throw new ProtocolException("UAC_CANCELLED");
            Generation=Protocol.NewId();
            relay=new(Inner);
            gate=new(new("test",Generation),new(Support.Supported,Support.Supported,Support.Supported,Support.Unsupported,Support.Unsupported));
            return System.Threading.Tasks.Task.CompletedTask;
        }
        private async Task DelayedStartAsync()
        {
            await Approval!.Task;
            Generation=Protocol.NewId(); // emulate UAC completing even though cancellation was requested
        }
        public async Task<Reply> SendAsync(string generation,string window,Step step,Deadline budget,CancellationToken token)
        {
            var request=new Execute(new("test",generation),0,new(window,generation),[step],budget.RemainingMs,budget.ExpiresAtMs);
            using var work=gate!.Admit((++serial).ToString(),request);
            var result=await relay!.ExecuteAsync(work);
            result.Result.Match(request);
            return result;
        }
        public Task HaltAsync(bool resume)=>System.Threading.Tasks.Task.CompletedTask;
        public Task CloseAsync(){Generation=null;return Inner.RetireAsync();}
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
    }

    private sealed class Lab:IAsyncDisposable
    {
        public readonly Clock Time=new();
        public readonly Journal Log=new();
        public readonly BrokerDouble Broker=new();
        public readonly DesktopDouble Low=new();
        public readonly Coordinator Manager;
        public readonly Caller A,B;
        public readonly string Credential;
        public Lab(ReviewMode mode=ReviewMode.TwoStep,ElevationSettings? policy=null,StopPolicy stop=StopPolicy.Retain,
            ManagementSettings? management=null)
        {
            Manager=new(Low,new() {ChainSeconds=0,Requests=new(Elevation:mode),StopPolicy=stop,
                Elevation=policy??new(),Management=management??new()},Log,Time,broker:Broker);
            var owner=Manager.Connect(new("owner","test"));
            A=owner.Caller;
            Credential=owner.Ready.Credential!;
            B=Manager.Connect(new("other","test")).Caller;
        }
        public Task<Packet> Send(ClientCommand q,Caller? caller=null)=>Manager.CommandAsync(caller??A,q);
        public async Task Tick(int ms){Time.Add(ms);await Manager.MaintainAsync();}
        public async Task<string> Open(string window="admin",Caller? actor=null)=>
            Field(await Send(new(Acquire,window,Elevated:window=="admin",ProbeMode:ProbeMode.Off),actor),"session");
        public static ClientCommand Ask(int? count=null,int? seconds=null,Ability[]? abilities=null)=>
            new(Request,Kind:ApprovalKind.Elevation,Abilities:abilities,DurationSeconds:seconds,MaxOperations:count);
        public async Task<string> Allow(int? count=null,int? seconds=null,Ability[]? abilities=null)
        {
            var id=Field(await Send(Ask(count,seconds,abilities)),"requestId");
            Check(Field(await Send(new(Confirm,Id:id)),"state")=="active");
            return id;
        }
        public ValueTask DisposeAsync()=>Manager.DisposeAsync();
    }

    private static void BrokerCases()
    {
        var activate=new ClientCommand(Run,Steps:[new(ActionKind.Activate)]);
        Test("broker prestart is isolated, no permission, no automatic probe or elevated worker",async()=>
        {
            await using var h=new Lab();
            var s=Data(await h.Send(new(Start,Elevated:true)));
            Check(s.GetProperty("brokerOnline").GetBoolean() && !s.GetProperty("elevatedExecutorReady").GetBoolean());
            Code(await h.Send(new(Acquire,"admin")),"PERMISSION_REQUIRED");
            Data(await h.Send(new(Acquire,"admin",Elevated:true)));
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Code(await h.Send(new(BrokerStop),h.B),"CONTROL_REQUIRED");
            Check(h.Broker.Starts==1 && h.Broker.Inner.Generation==null && h.Low.Count==0);
        });
        Test("first direct launch requires confirmation again after UAC cancellation, ordinary side stays online",async()=>
        {
            await using var h=new Lab(ReviewMode.Direct);
            await h.Open();
            var first=Data(await h.Send(Lab.Ask()));
            Check(first.GetProperty("next").GetString()=="askUserThenConfirm");
            h.Broker.Cancel=true;
            Code(await h.Send(new(Confirm,Id:first.GetProperty("requestId").GetString())),"UAC_CANCELLED");
            for(int i=0;i<100 && Data(await h.Send(new(Status))).GetProperty("brokerClosing").GetBoolean();i++)
                await System.Threading.Tasks.Task.Delay(5);
            h.Broker.Cancel=false;
            string id=await h.Allow();
            Data(await h.Send(new(Revoke,Id:id)));
            Check(Field(await h.Send(Lab.Ask()),"state")=="active");
            Check(h.Broker.Starts==2 && h.Low.Generation!=null);
        });
        Test("two-step requires same actor and context, versioned consent cannot be replayed",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            string id=Field(await h.Send(Lab.Ask()),"requestId");
            var other=h.Manager.Connect(new("owner","another",Credential:h.Credential)).Caller;
            Code(await h.Send(new(Confirm,Id:id),other),"REVIEW_DENIED");
            Code(await h.Send(new(Confirm,Id:id),h.B),"REVIEW_DENIED");
            Code(await h.Send(new(Confirm,Id:id,Version:2)),"STALE_REQUEST");
            Data(await h.Send(new(Confirm,Id:id,Version:1)));
            Code(await h.Send(new(Confirm,Id:id)),"REQUEST_CLOSED");
            Code(await h.Send(activate),"SCOPE_DENIED");
            Check(h.Broker.Inner.Count==0);
        });
        Test("target mismatch between ordinary and elevated catalogs fails closed",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            h.Broker.Inner.Key=new string('c',64);
            var id=Field(await h.Send(Lab.Ask()),"requestId");
            Code(await h.Send(new(Confirm,Id:id)),"TargetChanged");
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
        });
        Test("foreground elevation or unknown requires activation grant even for normal target",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            Data(await h.Send(activate));
            h.Low.Foreground=Privilege.Unknown;
            Code(await h.Send(activate),"PERMISSION_REQUIRED");
            await h.Allow(2,abilities:[Ability.Activate]);
            Data(await h.Send(activate));
            h.Low.Foreground=Privilege.Elevated;
            Data(await h.Send(activate));
            Check(h.Low.Count==1 && h.Broker.Inner.Count==2);
            Code(await h.Send(activate),"PERMISSION_REQUIRED");
            h.Low.Foreground=Privilege.Standard;
            Data(await h.Send(activate));
        });
        Test("privileged quota: oversized batch, unsubmitted failure and unknown dispatch",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Allow(1,abilities:[Ability.Activate]);
            Code(await h.Send(activate with {Steps=[new(ActionKind.Activate),new(ActionKind.Activate)]}),"GRANT_QUOTA");
            Check(h.Broker.Inner.Count==0);
            h.Broker.Inner.Fail=true;
            Code(await h.Send(activate),"ExecutionFailed");
            h.Broker.Inner.Uncertain=true;
            Code(await h.Send(activate),"ExecutionFailed");
            Check(Data(await h.Send(new(Requests)))[0].GetProperty("state").GetString()=="exhausted");
            Code(await h.Send(activate),"PERMISSION_REQUIRED");
        });
        Test("revoke clears cached trees, result pages and waiting jobs only for its binding",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Open("normal",h.B);
            var id=await h.Allow();
            Data(await h.Send(new(Tree)));
            var page=Field(await h.Send(new(Snapshot,Paged:true)),"resultId");
            Data(await h.Send(new(Pause)));
            var job=Field(await h.Send(new(Tree,Queue:true)),"taskId");
            Data(await h.Send(new(Revoke,Id:id)));
            Code(await h.Send(new(Result,Id:page)),"RESULT_NOT_FOUND");
            Check(!(await h.Send(new(Snapshot))).Reply.Ok);
            Code(await h.Send(new(CommandKind.Task,Id:job)),"GRANT_EXPIRED");
            Data(await h.Send(new(Resume)));
            Data(await h.Send(activate,h.B));
            Check(h.Broker.Inner.Count==1);
        });
        Test("revocation while first operation runs discards the late result and stops next operation",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            string id=await h.Allow(3,abilities:[Ability.Activate]);
            h.Broker.Inner.Block=true;
            var running=h.Send(activate with {Steps=[new(ActionKind.Activate),new(ActionKind.Activate)]});
            await h.Broker.Inner.Entered.Task;
            Data(await h.Send(new(Revoke,Id:id)));
            h.Broker.Inner.Continue.TrySetResult();
            Check(!(await running).Reply.Ok && h.Broker.Inner.Count==1);
        });
        Test("last permitted screenshot keeps its pixels without advertising an actionable frame",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Allow(1,abilities:[Ability.Read]);
            var shot=await h.Send(new(Shot));
            Check(!Data(shot).GetProperty("frameActionable").GetBoolean() && shot.Bytes.Length==1);
            Check(Field(shot,"frameActionableReason")=="GRANT_EXHAUSTED");
            Code(await h.Send(new(Shot)),"PERMISSION_REQUIRED");
        });
        Test("the final queued result is readable after exhaustion, further reads require a new grant",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Allow(1);
            var id=Field(await h.Send(new(Tree,Queue:true)),"taskId");
            var get=new ClientCommand(CommandKind.Task,Id:id);
            for(int i=0;i<100 && Data(await h.Send(get)).TryGetProperty("state",out _);i++)
                await System.Threading.Tasks.Task.Delay(5);
            Check(Data(await h.Send(get)).TryGetProperty("tree",out _));
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Data(await h.Send(new(Release)));
            Code(await h.Send(get),"TASK_NOT_FOUND");
        });
        Test("session-only management is not approval, runtime or access to a different session",async()=>
        {
            await using var h=new Lab();
            var session=await h.Open("normal");
            var id=Field(await h.Send(new(Request,Kind:ApprovalKind.Management,Session:session),h.B),"requestId");
            Data(await h.Send(new(Confirm,Id:id),h.B));
            Data(await h.Send(new(Pause,Session:session),h.B));
            Code(await h.Send(new(Pause),h.B),"CONTROL_REQUIRED");
            Code(await h.Send(new(Requests,Wait:true),h.B),"REVIEW_DENIED");
            Data(await h.Send(new(Revoke,Id:id)));
            Code(await h.Send(new(Resume,Session:session),h.B),"CONTROL_REQUIRED");
        });
        Test("broker outage and idle expiry never reuse an earlier grant",async()=>
        {
            await using var h=new Lab(policy:new(){BrokerSeconds=4});
            await h.Open();
            await h.Allow();
            await h.Broker.CloseAsync();
            await h.Tick(1);
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Data(await h.Send(new(BrokerStop)));
            await h.Allow();
            await h.Tick(4000);
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Check(h.Broker.Starts==2);
        });
        Test("reconnected reviewer may narrow scope but cannot enlarge it or access future decisions",async()=>
        {
            await using var h=new Lab(ReviewMode.Reviewer);
            var session=await h.Open("admin",h.B);
            h.Manager.SetAccess(h.A,Rights.Review,session);
            var ticket=Field(await h.Send(Lab.Ask(5,30,[Ability.Read,Ability.Activate]),h.B),"requestId");
            var fresh=h.Manager.Connect(new("owner","test",Credential:h.Credential)).Caller;
            var review=new ClientCommand(Review,Id:ticket,Abilities:[Ability.Read],DurationSeconds:6,MaxOperations:6);
            Code(await h.Send(review,fresh),"SCOPE_DENIED");
            var decision=Data(await h.Send(review with {MaxOperations=2},fresh));
            Check(decision.GetProperty("remainingOperations").GetInt32()==2);
            Code(await h.Send(activate,h.B),"SCOPE_DENIED");
            h.Manager.SetAccess(fresh,Rights.None);
            Data(await h.Send(new(Revoke,Id:ticket),h.B));
            Check(Field(await h.Send(Lab.Ask(),h.B),"next")=="openPanel");
        });
        Test("trusted panel wins over reviewer, delayed duplicates cannot approve another ticket",async()=>
        {
            await using var h=new Lab(ReviewMode.Reviewer);
            await h.Open("admin",h.B);
            h.Manager.SetAccess(h.A,Rights.Review);
            h.Manager.Panel(true,true);
            string id=Field(await h.Send(Lab.Ask(),h.B),"requestId");
            var decision=new ClientCommand(Review,Id:id,Version:1,Deny:true);
            Check(Field(await h.Manager.DecideFromPanelAsync(decision),"state")=="denied");
            var second=Field(await h.Send(Lab.Ask(),h.B),"requestId");
            Code(await h.Send(decision with {Deny=false}),"REQUEST_CLOSED");
            Check(second!=id && h.Broker.Starts==0);
        });
        Test("minimum notification survives user overrides, audit independent, stop retains original expiry",async()=>
        {
            await using var h=new Lab(policy:new(){MinimumNotification=NoticeMode.Always,NotifyStartup=false});
            var session=await h.Open();
            Data(await h.Send(new(Notifications,Session:session,Notification:NoticeMode.Off)));
            await h.Allow(3,3);
            Data(await h.Send(new(Tree)));
            Data(await h.Send(new(Tree)));
            Check(Data(await h.Send(new(Notifications))).GetProperty("items").GetArrayLength()==2);
            Data(await h.Send(new(Emergency)));
            await h.Tick(3000);
            Data(await h.Send(new(Resume,Epoch:1)));
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            Check(h.Log.Events.Count(x=>x.Action=="ElevatedStep")==2);
        });
        Test("panel-only reviewer delegation is scoped, revocable and distinct from runtime rights",async()=>
        {
            await using var h=new Lab(ReviewMode.Reviewer);
            var scope=await h.Open("admin",h.B);
            Data(await h.Send(new(Start)));
            var id=Field(await h.Send(new(Request,Kind:ApprovalKind.Reviewer,Session:scope)),"requestId");
            Code(await h.Send(new(Confirm,Id:id)),"REVIEW_DENIED");
            Code(await h.Send(new(Review,Id:id),h.B),"REVIEW_DENIED");
            h.Manager.Panel(true,true);
            Data(await h.Manager.DecideFromPanelAsync(new(Review,Id:id,DurationSeconds:5)));
            Check(h.A.Actor.Reviews(h.Time.Now,scope) && !h.A.Actor.Reviews(h.Time.Now,"other"));
            var pending=Field(await h.Send(Lab.Ask(),h.B),"requestId");
            Data(await h.Send(new(Review,Id:pending,Deny:true)));
            Data(await h.Send(new(Revoke,Id:id)));
            Check(!h.A.Actor.Reviews(h.Time.Now,scope));
        });
        Test("revoke and shutdownBroker stop policies preserve the ordinary session and avoid duplicate close audits",async()=>
        {
            foreach(var stop in new[]{StopPolicy.Revoke,StopPolicy.ShutdownBroker})
            {
                await using var h=new Lab(stop:stop);
                await h.Open();
                await h.Allow();
                Data(await h.Send(new(Emergency)));
                Data(await h.Send(new(Resume,Epoch:1)));
                var status=Data(await h.Send(new(Status)));
                Check(status.GetProperty("brokerOnline").GetBoolean()==(stop==StopPolicy.Revoke));
                Check(status.GetProperty("executorReady").GetBoolean());
                Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
                Data(await h.Send(new(BrokerStop)));
                Data(await h.Send(new(BrokerStop)));
                Check(h.Log.Events.Count(x=>x.Action=="Broker" && x.Outcome=="Closed")==1);
            }
        });
        Test("idle elevated executor is released without dropping the Broker",async()=>
        {
            await using var h=new Lab(policy:new(){ExecutorIdleSeconds=1});
            await h.Open();
            var id=await h.Allow();
            Data(await h.Send(new(Revoke,Id:id)));
            await h.Tick(1000);
            var state=Data(await h.Send(new(Status)));
            Check(state.GetProperty("brokerOnline").GetBoolean() && !state.GetProperty("elevatedExecutorReady").GetBoolean());
            Check(h.Broker.Inner.Generation==null && h.Low.Generation!=null);
        });
        Test("automatic control lease renews on work, status cannot postpone takeover and old actor cannot reclaim",async()=>
        {
            await using var h=new Lab(management:new(LeaseSeconds:5,TakeoverIdleSeconds:3));
            Data(await h.Send(new(Start)));
            await h.Tick(2900);
            Data(await h.Send(new(Windows)));
            await h.Tick(2600);
            Data(await h.Send(new(Status)));
            Code(await h.Send(new(Takeover),h.B),"CONTROL_BUSY");
            await h.Tick(500);
            Data(await h.Send(new(Takeover),h.B));
            Code(await h.Send(new(Pause)),"CONTROL_REQUIRED");
            Data(await h.Send(new(Relinquish),h.B));
            Code(await h.Send(new(Takeover)),"CONTROL_BUSY");
        });
    }
}
