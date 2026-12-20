using System.Text;
using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static JsonElement Data(Packet packet)
    {
        Check(packet.Reply.Ok, packet.Reply.Code);
        return packet.Reply.Data!.Value;
    }

    private static string Field(Packet packet, string name) => Data(packet).GetProperty(name).GetString()!;
    private static void Code(Packet packet, string code) => Check(packet.Reply.Code == code, packet.Reply.Code + " expected " + code);

    private static void ManagerCases()
    {
        Test("credentials distinguish identical labels and survive reconnect only on the same manager", async () =>
        {
            await using var h = new Host();
            var s = Field(await h.Run(h.A, new(Acquire,"Editor")), "session");
            var same = h.Manager.Connect(new("label", "main", "changed", h.Ticket));
            Check(same.Ready.Credential == null && same.Caller.Id == h.A.Id && h.A.Id != h.B.Id);
            Check(Field(await h.Run(same.Caller, new(Info)), "session") == s);
            Code(await h.Run(h.B, new(Info, Session:s)), "SESSION_EXPIRED");
            Code(await h.Run(h.B, new(Heartbeat, Session:s)), "SESSION_EXPIRED");
            Throws<ProtocolException>(() => h.Manager.Connect(new("spoof", "main", Credential:h.Ticket)), "STALE_CREDENTIAL");
            await using var h2 = new Host();
            Throws<ProtocolException>(() => h2.Manager.Connect(new("label", "main", Credential:h.Ticket)), "STALE_CREDENTIAL");
            Code(await h.Run(h.A, new(Acquire,"Editor")), "CONTEXT_BUSY");
            Check(h.Log.Events.All(e => !e.ToString().Contains(h.Ticket) && !e.ToString().Contains("label")));
        });
        Test("lease override, heartbeat, target loss and lazy restart", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Doctor)));
            Check(h.Worker.Generation == null);
            var b = await h.Run(h.A,new(Acquire,"window",LeaseSeconds:2));
            await h.Tick(1000);
            Data(await h.Run(h.A,new(Heartbeat,LeaseSeconds:3)));
            await h.Tick(2999);
            Data(await h.Run(h.A,new(Info)));
            await h.Tick(1);
            Code(await h.Run(h.A,new(Info)),"SESSION_EXPIRED");
            Data(await h.Run(h.A,new(Acquire,"window")));
            await h.Worker.RetireAsync();
            Code(await h.Run(h.A,new(Click)),"SESSION_EXPIRED");
            Check(h.Worker.Generation == null);
            Check(Field(await h.Run(h.A,new(Acquire,"window")),"generation") != Field(b,"generation"));
        });
        Test("whole batch and foreground lock, reads run concurrently, same actor extends chain", async () =>
        {
            await using var h = new Host();
            foreach (var c in new[] { h.A, h.B, h.A2 }) Data(await h.Run(c,new(Acquire,"window")));
            var third = h.Manager.Connect(new("third","main")).Caller;
            Data(await h.Run(third,new(Acquire,"second")));
            Data(await h.Run(h.B,new(Tree)));
            h.Worker.BlockAt = 1;
            var batch = h.Run(h.A,new(Run, Steps:[new(ActionKind.Click,Foreground:true),new(ActionKind.Click)]));
            await h.Worker.Entered.Task;
            Code(await h.Run(h.B,new(Click)),"BUSY");
            Code(await h.Run(third,new(Click,Foreground:true)),"BUSY");
            Data(await h.Run(third,new(Click)));
            Data(await h.Run(h.B,new(Shot)));
            h.Worker.Finish.SetResult();
            Data(await batch);
            Data(await h.Run(h.A2,new(Click)));
            Code(await h.Run(h.B,new(Tree)),"CHAIN_BUSY");
            Code(await h.Run(h.B,new(Click, Queue:true)),"CHAIN_BUSY");
            Data(await h.Run(h.B,new(Snapshot)));
            Data(await h.Run(h.B,new(Shot)));
            await h.Tick(5000);
            Data(await h.Run(h.B,new(Tree)));
        });
        Test("bounded queue, expiration frees space and paused input needs explicit resume", async () =>
        {
            await using var h = new Host(new() { Queue = new(MaxTotal:1) });
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.A,new(Pause)));
            string id = Field(await h.Run(h.A,new(Click,Queue:true,TtlSeconds:1)),"taskId");
            Code(await h.Run(h.A,new(Click,Queue:true)),"QUEUE_FULL");
            await h.Tick(1000);
            Code(await h.Run(h.A,new(CommandKind.Task,Id:id)),"DEADLINE_EXPIRED");
            var next = Field(await h.Run(h.A,new(Click,Queue:true)),"taskId");
            Data(await h.Run(h.A,new(Resume)));
            Check(Field(await h.Run(h.A,new(CommandKind.Task,Id:next)), "state") == "queued");
            Code(await h.Run(h.B,new(CommandKind.Task,Id:next)),"TASK_NOT_FOUND");
            Data(await h.Run(h.A,new(Resume, IncludeInput:true)));
            for (int i=0; i<100; i++)
            {
                if (Data(await h.Run(h.A,new(CommandKind.Task,Id:next))).TryGetProperty("steps",out _)) break;
                await System.Threading.Tasks.Task.Delay(10);
            }
            Check(h.Worker.Writes == 1);
        });
        Test("access revision prevents remaining steps after revoke and regrant", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Acquire,"window")));
            h.Worker.BlockAt = 2;
            var batch = h.Run(h.A,new(Run,Steps:[new(ActionKind.Click),new(ActionKind.Click),new(ActionKind.Click)]));
            await h.Worker.Entered.Task;
            h.Manager.SetAccess(h.A,Rights.None);
            h.Manager.SetAccess(h.A,Rights.Runtime);
            h.Worker.Finish.SetResult();
            Code(await batch,"ACCESS_CHANGED");
            Check(h.Worker.Writes == 2);
        });
        Test("stop, stale resume, retention and late input never continue", async () =>
        {
            await using var h = new Host(new() { Requests = new(Elevation:ReviewMode.Direct) });
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.B,new(Acquire,"second")));
            Data(await h.Run(h.B,new(Request,Kind:ApprovalKind.Elevation,DurationSeconds:3)));
            h.Worker.BlockAt = 1;
            var batch = h.Run(h.A,new(Run,Steps:[new(ActionKind.Click),new(ActionKind.Click)]));
            await h.Worker.Entered.Task;
            Data(await h.Run(h.A,new(Emergency)));
            Code(await h.Run(h.B,new(Shot)), "STOPPED");
            Code(await h.Run(h.B,new(Click,Queue:true)), "STOPPED");
            Data(await h.Run(h.A,new(Emergency)));
            Code(await h.Run(h.A,new(Resume,Epoch:1)), "STALE_STOP");
            Data(await h.Run(h.A,new(Resume,Epoch:2)));
            h.Worker.Finish.SetResult();
            Code(await batch,"STOPPED");
            Check(h.Worker.Writes == 1);
            Check(Data(await h.Run(h.B,new(Requests)))[0].GetProperty("state").GetString()=="active");
            Data(await h.Run(h.A,new(Emergency)));
            await h.Tick(3000);
            Data(await h.Run(h.A,new(Resume,Epoch:3)));
            Check(Data(await h.Run(h.B,new(Requests)))[0].GetProperty("state").GetString()=="expired");
        });
        Test("desktop switch cancels waits, invalidates snapshots and cannot undo stop", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Acquire,"window")));
            Data(await h.Run(h.A,new(Tree)));
            var run = h.Run(h.A,new(Run,Steps:[new(ActionKind.Wait,500),new(ActionKind.Click)]));
            await h.Worker.Entered.Task;
            h.Manager.Desktop(true);
            Check(!(await run).Reply.Ok);
            Code(await h.Run(h.A,new(Click)), "STOPPED");
            Data(await h.Run(h.A,new(Emergency)));
            h.Manager.Desktop(false);
            Code(await h.Run(h.A,new(Snapshot)), "STOPPED");
            Check(h.Worker.Writes == 0);
        });
        Test("idle standby, manual wake, timer cancellation and absolute shutdown", async () =>
        {
            await using var h = new Host(new(){IdleSeconds=2,ExecutorIdleSeconds=2});
            Data(await h.Run(h.A,new(Windows)));
            h.Manager.Panel(true,false);
            await h.Tick(2001);
            Check(h.Worker.Generation == null && !h.Manager.Exiting.IsCompleted);
            Data(await h.Run(h.A,new(Wake)));
            Check(h.Worker.Generation != null);
            Data(await h.Run(h.A,new(Stop,AfterSeconds:1)));
            Data(await h.Run(h.A,new(Stop,Cancel:true)));
            await h.Tick(1100);
            Check(!h.Manager.Exiting.IsCompleted);
            Data(await h.Run(h.A,new(Stop,At:h.Time.GetUtcNow().AddSeconds(1))));
            await h.Tick(1000);
            Check(h.Manager.Exiting.IsCompleted);
        });
        Test("manual idle plan, pinned manager and status do not renew", async () =>
        {
            await using var h = new Host(new(){IdleSeconds=1});
            Data(await h.Run(h.A,new(Start)));
            await h.Tick(1001);
            Check(!h.Manager.Exiting.IsCompleted);
            Data(await h.Run(h.A,new(Stop,IdleSeconds:3)));
            await h.Tick(2000);
            Data(await h.Run(h.A,new(Status)));
            await h.Tick(1000);
            Check(h.Manager.Exiting.IsCompleted);
        });
        Test("passive health checks allocate no credentials or executable sessions", async () =>
        {
            await using var h = new Host();
            for (int i = 0; i < 520; i++)
            {
                var guest = h.Manager.Connect(new("visitor", "check", InspectOnly:true));
                Check(guest.Ready.Credential == null);
                if (i == 0) Code(await h.Run(guest.Caller,new(Acquire,"window")), "IDENTITY_REQUIRED");
            }
            Check(h.Worker.Generation == null);
            Data(await h.Run(h.A,new(Acquire,"window")));
        });
        Test("success renews lease, cached tree belongs to its binding and never triggers a probe", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Acquire,"Editor", LeaseSeconds:2)));
            Data(await h.Run(h.B,new(Acquire,"Editor")));
            await h.Tick(1500);
            string id = Field(await h.Run(h.A,new(Tree)),"snapshot");
            await h.Tick(501);
            Check(Field(await h.Run(h.A,new(Snapshot,Id:id)),"id")==id && h.Worker.Reads==1);
            Code(await h.Run(h.B,new(Snapshot,Id:id)), "NO_SNAPSHOT");
            Data(await h.Run(h.A,new(Tree)));
            Code(await h.Run(h.A,new(Snapshot,Id:id)), "NO_SNAPSHOT");
            await h.Tick(2000);
            Code(await h.Run(h.A,new(Info)), "SESSION_EXPIRED");
        });
        Test("scoped session rights and release-all cannot affect another owner", async () =>
        {
            await using var h = new Host();
            var main = Field(await h.Run(h.A,new(Acquire,"Editor")),"session");
            var aux = Field(await h.Run(h.A2,new(Acquire,"Notes")),"session");
            Data(await h.Run(h.B,new(Acquire,"Editor")));
            h.Manager.SetAccess(h.B,Rights.Read|Rights.Sessions,main);
            Data(await h.Run(h.B,new(Pause,Session:main)));
            Code(await h.Run(h.B,new(Pause,Session:aux)), "CONTROL_REQUIRED");
            Code(await h.Run(h.B,new(Emergency)),"CONTROL_REQUIRED");
            Check(Data(await h.Run(h.B,new(Sessions,All:true))).GetArrayLength()==2);
            Data(await h.Run(h.A,new(Release,All:true)));
            Check(Data(await h.Run(h.B,new(Sessions))).GetArrayLength()==1);
            Code(await h.Run(h.B,new(Sessions,All:true)),"CONTROL_REQUIRED");
        });
        Test("queued deadline keeps full declared TTL, second actor cannot replay task ID", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Acquire,"Editor",LeaseSeconds:3600)));
            Data(await h.Run(h.A,new(Pause)));
            var item=Data(await h.Run(h.A,new(Click,Queue:true,TtlSeconds:1200)));
            var id=item.GetProperty("taskId").GetString();
            Check(item.GetProperty("expires").GetInt64()==h.Time.Now+1200000);
            await h.Tick(600000);
            Check(Field(await h.Run(h.A,new(CommandKind.Task,Id:id)),"state")=="queued");
            await h.Tick(600000);
            Code(await h.Run(h.A,new(CommandKind.Task,Id:id)),"DEADLINE_EXPIRED");
            Code(await h.Run(h.B,new(CommandKind.Task,Id:id)),"TASK_NOT_FOUND");
            Check(h.Worker.Writes==0);
        });
        Test("task cancellation releases capacity, rejects other identities and preserves sent steps", async () =>
        {
            await using var h = new Host(new() { Queue = new(MaxTotal:1) });
            Data(await h.Run(h.A,new(Acquire,"Editor")));
            Data(await h.Run(h.A,new(Pause)));
            var id = Field(await h.Run(h.A,new(Click,Queue:true)),"taskId");
            var cancel = new ClientCommand(CommandKind.Task, Id:id, Cancel:true);
            Code(await h.Run(h.B,cancel),"TASK_NOT_FOUND");
            Code(await h.Run(h.A2,cancel),"TASK_NOT_FOUND");
            Check(Field(await h.Run(h.A,cancel),"state") == "cancelled");
            Check(Field(await h.Run(h.A,cancel),"state") == "cancelled");
            Code(await h.Run(h.A,cancel with { Cancel=false }),"CANCELLED");
            var batch = new ClientCommand(Run, Queue:true, Steps:[new(ActionKind.Click),
                new(ActionKind.Wait,1000),new(ActionKind.Click)]);
            var active = Field(await h.Run(h.A,batch),"taskId");
            Data(await h.Run(h.A,new(Resume,IncludeInput:true)));
            await h.Worker.Entered.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Check(Field(await h.Run(h.A,cancel with { Id=active }),"state") == "cancelling");
            for (int i=0; i<100; i++)
            {
                var result = await h.Run(h.A,new(CommandKind.Task,Id:active));
                if (!result.Reply.Ok)
                {
                    Code(result,"CANCELLED");
                    var sent = result.Reply.Data!.Value.GetProperty("steps");
                    Check(sent.GetArrayLength()==1 && sent[0].GetProperty("dispatch").GetString()=="sent");
                    Check(h.Worker.Writes==1 && h.Log.Events.Any(e=>e.Reference==active &&
                        e.Step==0 && e.Outcome=="Sent" && e.Generation==h.Worker.Generation));
                    return;
                }
                await System.Threading.Tasks.Task.Delay(10);
            }
            throw new TimeoutException("Cancellation did not finish");
        });
        Test("cancellation during simulated focus wait prevents a following input", async () =>
        {
            await using var h = new Host();
            Data(await h.Run(h.A,new(Acquire,"Editor")));
            var job = h.Run(h.A,new(Run, Steps:[new(ActionKind.Wait,1000),new(ActionKind.Click,Foreground:true)]));
            await h.Worker.Entered.Task;
            h.Manager.SetAccess(h.A,Rights.Read);
            Code(await job,"ACCESS_CHANGED");
            Check(h.Worker.Writes==0);
        });
        ApprovalCases();
        StorageCases();
    }
}
