using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.ExecutorTests;

internal sealed class ProbeTest : IExecutor, IAudit
{
    private readonly TaskCompletionSource begun=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource finish=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int probes;
    public bool Healthy=>true;
    public bool Simulated=>false;
    public string Generation=>"g";
    public IReadOnlyList<CuaMux.Manager.Window> Windows {get;}=[
        new("w","Editor",new("w","Editor",31,"Code",Privilege.Standard,new(1,2,100,100),96,"normal",false))];
    public Task EnsureAsync(CancellationToken token)=>Task.CompletedTask;
    public Task HaltAsync(bool resume)=>Task.CompletedTask;
    public Task RetireAsync()=>Task.CompletedTask;
    public ValueTask DisposeAsync() { finish.TrySetResult(); return ValueTask.CompletedTask; }
    public void Write(AuditEvent entry) { }

    public async Task<Reply> StepAsync(string generation,string window,ClientStep step,Deadline deadline,CancellationToken token)
    {
        bool probing=step.Action==ActionKind.Probe;
        if(probing)
        {
            Interlocked.Increment(ref probes);
            begun.TrySetResult();
            await finish.Task.WaitAsync(TimeSpan.FromSeconds(4),token);
        }
        var tree=new AxTree(probing?"probe":"full",[new("node","Button","Test",Enabled:true,Actionable:true)],true);
        var bytes=DesktopPayload.Encode(tree);
        return new(new(new("m",generation),0,[new(0,StepStatus.Completed,Dispatch.NotSent,Cleanup.NotRequired)],
            new("att","application/json",bytes.Length)),bytes);
    }

    internal static async Task CheckAsync()
    {
        var worker=new ProbeTest();
        await using var manager=new Coordinator(worker,new Settings { Desktop=new(ProbeWaitMs:50) },worker);
        var a=manager.Connect(new("a","one")).Caller;
        var b=manager.Connect(new("b","two")).Caller;
        var acquire=new ClientCommand(CommandKind.Acquire,"Editor");
        var first=manager.CommandAsync(a,acquire);
        await worker.begun.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var next=await manager.CommandAsync(b,acquire);
        static string State(Packet p)=>p.Reply.Data!.Value.GetProperty("accessibility").GetProperty("state").GetString()!;
        if(State(await first)!="pending" || State(next)!="pending" || worker.probes!=1)
            throw new Exception("Lost pending probe status");
        var read=manager.CommandAsync(a,new(CommandKind.Tree));
        if(read.IsCompleted) throw new Exception("Tree did not await probe");
        worker.finish.SetResult();
        var result=await read.WaitAsync(TimeSpan.FromSeconds(2));
        if(result.Reply.Data!.Value.GetProperty("snapshot").GetString()!="full" ||
            State(await manager.CommandAsync(b,new(CommandKind.Info)))!="available")
            throw new Exception("Late probe won");
        if((await manager.CommandAsync(b,new(CommandKind.Snapshot))).Reply.Ok)
            throw new Exception("Shared probe exposed another binding's snapshot");
    }
}
