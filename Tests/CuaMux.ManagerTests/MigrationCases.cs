using CuaMux.Contracts;
using CuaMux.Manager;
using static CuaMux.Contracts.CommandKind;
using Tasks = System.Threading.Tasks.Task;

namespace CuaMux.ManagerTests;

internal static partial class Suite
{
    private static void MigrationCases()
    {
        var guarded=new ClientCommand(Run,Steps:[new(ActionKind.Type,Text:"sensitive-test-text",
            WaitForFocus:true,WaitForPointerInside:true,IntervalMs:20)]);
        Test("window wait requires a unique match and shares exact selectors with acquire",async()=>
        {
            await using var h=new Lab();
            Code(await h.Send(new(WaitWindow,Title:"Editor")),"AMBIGUOUS_WINDOW");
            Code(await h.Send(new(WaitWindow,Title:"Edit",TimeoutMs:80)),"DEADLINE_EXPIRED");
            h.Low.Missing=true;
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=h.Send(new(WaitWindow,Title:"Editor",ProcessId:10,IntervalMs:20));
            await h.Low.Sampled.Task;
            h.Low.Missing=false;
            Check(Field(await pending,"id")=="normal");
            Check(Field(await h.Send(new(Acquire,WindowId:"normal",Title:"Editor",ProbeMode:ProbeMode.Off)),"target")=="normal");
            Check(h.Low.Count==0);
        });
        Test("combined guard needs simultaneous focus and pointer and authorizes one delivery",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            h.Low.Focused=true;
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=h.Send(guarded);
            await h.Low.Sampled.Task;
            h.Low.Focused=false;
            h.Low.Inside=true;
            await Tasks.Delay(70);
            Check(h.Low.Count==0);
            h.Low.Focused=true;
            var id=Field(await pending,"taskId");
            var detail=Data(await h.Send(new(History,Id:id)));
            Check(h.Low.Count==1 && detail.GetProperty("next").GetString()=="verifyTarget" &&
                !detail.GetRawText().Contains("sensitive-test-text"));
            Code(await h.Send(new(History,Id:id),h.B),"TASK_NOT_FOUND");
            var other=h.Manager.Connect(new("owner","other",Credential:h.Credential)).Caller;
            Code(await h.Send(new(History,Id:id),other),"TASK_NOT_FOUND");
            await h.Tick(301000);
            Code(await h.Send(new(History,Id:id)),"TASK_NOT_FOUND");
        });
        Test("guard aborts on timeout, lost window, interrupted client and changed rights without input",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            Code(await h.Send(guarded with {TimeoutMs=120}),"DEADLINE_EXPIRED");
            h.Low.Missing=true;
            Code(await h.Send(guarded),"STALE_TARGET");
            h.Low.Missing=false;
            using var abort=new CancellationTokenSource();
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=h.Manager.CommandAsync(h.A,guarded,abort.Token);
            await h.Low.Sampled.Task;
            abort.Cancel();
            Code(await pending,"CANCELLED");
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            pending=h.Send(guarded);
            await h.Low.Sampled.Task;
            h.Manager.SetAccess(h.A,Rights.None);
            Code(await pending,"ACCESS_CHANGED");
            Check(h.Low.Count==0);
        });
        Test("queued wait spends original budget and stop keeps only a scoped history receipt",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            Data(await h.Send(new(Pause)));
            var id=Field(await h.Send(guarded with {Queue=true,TimeoutMs=200,TtlSeconds=15}),"taskId");
            await h.Tick(250);
            Code(await h.Send(new(CommandKind.Task,Id:id)),"DEADLINE_EXPIRED");
            Data(await h.Send(new(Resume,IncludeInput:true)));
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=h.Send(guarded);
            await h.Low.Sampled.Task;
            Data(await h.Send(new(Emergency)));
            var failed=await pending;
            Code(failed,"STOPPED");
            string cancelled=failed.Reply.Data!.Value.GetProperty("taskId").GetString()!;
            Check(Field(await h.Send(new(History,Id:cancelled)),"dispatch")=="notSent" && h.Low.Count==0);
        });
        Test("late receipt after disconnect never advances batch or retries, uncertainty is visible",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            h.Low.Block=true;
            using var abort=new CancellationTokenSource();
            var cmd=new ClientCommand(Run,Steps:[new(ActionKind.Type,Text:"private"),new(ActionKind.Press,Key:"A")]);
            var pending=h.Manager.CommandAsync(h.A,cmd,abort.Token);
            await h.Low.Entered.Task;
            var head=Data(await h.Send(new(History))).GetProperty("items")[0];
            string id=head.GetProperty("taskId").GetString()!;
            abort.Cancel();
            h.Low.Continue.TrySetResult();
            Code(await pending,"CANCELLED");
            var receipt=Data(await h.Send(new(History,Id:id)));
            Check(receipt.GetProperty("lastCompleted").GetInt32()==0 && h.Low.Count==1 &&
                receipt.GetProperty("dispatch").GetString()=="sent");
            h.Low.Uncertain=true;
            var lost=await h.Send(cmd);
            Code(lost,"ExecutionFailed");
            id=lost.Reply.Data!.Value.GetProperty("taskId").GetString()!;
            Check(Field(await h.Send(new(History,Id:id)),"dispatch")=="unknown" && h.Low.Count==2);
        });
        Test("privileged expiry keeps sanitized receipts without granting another read",async()=>
        {
            await using var h=new Lab();
            await h.Open();
            await h.Allow(3,2);
            string id=Field(await h.Send(new(Tree)),"taskId");
            await h.Tick(2500);
            Code(await h.Send(new(Tree)),"PERMISSION_REQUIRED");
            var receipt=Data(await h.Send(new(History,Id:id)));
            Check(receipt.GetProperty("lastCompleted").GetInt32()==0 &&
                !receipt.GetRawText().Contains("label") && !receipt.GetRawText().Contains("snapshot"));
        });
        Test("same-window explicit probe and geometry change invalidate actions without dropping cached reads",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            string first=Field(await h.Send(new(Tree)),"snapshot");
            await h.Open("normal",h.B);
            Code(await h.Send(new(Snapshot,Id:first),h.B),"NO_SNAPSHOT");
            Data(await h.Send(new(Run,Steps:[new(ActionKind.Probe)]),h.B));
            Check(!Data(await h.Send(new(Snapshot,Id:first))).GetProperty("actionable").GetBoolean());
            string second=Field(await h.Send(new(Tree)),"snapshot");
            h.Low.Left=5;
            Data(await h.Send(new(Info)));
            Check(!Data(await h.Send(new(Snapshot,Id:second))).GetProperty("actionable").GetBoolean());
            Check(h.Low.Count==3);
        });
        Test("waiting for permission to type cannot follow a window that moved during the wait",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            h.Low.Sampled=new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending=h.Send(guarded);
            await h.Low.Sampled.Task;
            h.Low.Left=80;
            h.Low.Inside=h.Low.Focused=true;
            Code(await pending,"TARGET_CHANGED");
            Check(h.Low.Count==0);
        });
        Test("same-window screenshots overlapping input stay readable but never authorize clicks",async()=>
        {
            foreach(bool shotFirst in new[]{true,false})
            {
                await using var h=new Lab();
                await h.Open("normal");
                await h.Open("normal",h.B);
                var shot=new ClientCommand(Shot);
                var write=new ClientCommand(Run,Steps:[new(ActionKind.Type,Text:"test")]);
                h.Low.Block=true;
                var first=shotFirst?h.Send(shot):h.Send(write,h.B);
                await h.Low.Entered.Task;
                h.Low.Block=false;
                var second=shotFirst?await h.Send(write,h.B):await h.Send(shot);
                h.Low.Continue.TrySetResult();
                var done=await first;
                var image=shotFirst?done:second;
                Data(shotFirst?second:done);
                Check(image.Bytes.Length==1);
                var id=Data(image).GetProperty("frame").GetProperty("id").GetString();
                Code(await h.Send(new(Run,Steps:[new(ActionKind.Click,Frame:id,X:1,Y:1)])),"STALE_FRAME");
                Check(h.Low.Count==2 && !Data(image).GetProperty("frameActionable").GetBoolean());
                Check(Field(image,"frameActionableReason")=="FRAME_INVALIDATED_DURING_CAPTURE");
                var fresh=Data(await h.Send(shot));
                Check(fresh.GetProperty("frameActionable").GetBoolean());
                Data(await h.Send(new(Run,Steps:[new(ActionKind.Click,
                    Frame:fresh.GetProperty("frame").GetProperty("id").GetString(),X:1,Y:1)])));
                Check(h.Low.Count==4);
            }
        });
        Test("capture then cached find and comparison perform no extra desktop reads",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            var old=Field(await h.Send(new(Tree)),"snapshot");
            var fresh=Field(await h.Send(new(Tree)),"snapshot");
            Check(old!=fresh);
            var hits=Data(await h.Send(new(Find,Id:fresh,ExactName:"label")));
            Check(hits.GetProperty("matches").GetInt32()==1);
            var delta=Data(await h.Send(new(Diff,Against:old,Id:fresh)));
            Check(delta.GetProperty("total").GetInt32()==0 && h.Low.Count==2);
            Check(Data(await h.Send(new(Snapshot,Id:fresh))).GetProperty("actionable").GetBoolean());
        });
        Test("reading historical nodes does not invalidate a current tree or trigger new capture",async()=>
        {
            await using var h=new Lab();
            await h.Open("normal");
            string old=Field(await h.Send(new(Tree)),"snapshot");
            string current=Field(await h.Send(new(Tree)),"snapshot");
            var original=Data(await h.Send(new(Element,Id:old,Element:"node")));
            Check(!original.GetProperty("actionable").GetBoolean());
            Check(Data(await h.Send(new(Snapshot,Id:current))).GetProperty("actionable").GetBoolean());
            Code(await h.Send(new(Run,Steps:[new(ActionKind.Click,Snapshot:old,Element:"node")])),"STALE_REFERENCE");
            Check(h.Low.Count==2);
        });
    }
}
