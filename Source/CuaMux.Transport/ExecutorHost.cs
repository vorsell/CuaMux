using CuaMux.Contracts;

namespace CuaMux.Transport;

public static class ExecutorHost
{
    public static async Task RunAsync(ChannelPair connection, Scope scope, Privilege privilege,
        Capabilities capabilities, Func<ExecutionGate.Work, Task<Reply>> execute, CancellationToken token,
        ExecutionGate? sharedGate=null,Func<bool,Task>? propagate=null)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = lifetime.Token;
        var gate = sharedGate ?? new ExecutionGate(scope, capabilities);
        var workers = new List<Task>();

        async Task ProcessAsync(string id, ExecutionGate.Work work)
        {
            try
            {
                Reply reply;
                // Retire admission before the client can observe the final response.
                using (work)
                {
                    reply = await execute(work);
                    reply.Result.Match(work.Request);
                    Protocol.Require((reply.Result.Attachment?.ByteLength ?? 0) == reply.Content.Length, "INVALID_SIZE");
                }
                await connection.Data.SendAsync(Wire.Success(id, reply.Result), running, reply.Content);
            }
            catch
            {
                gate.Abort();
                lifetime.Cancel();
                throw;
            }
        }

        async Task ReceiveWorkAsync()
        {
            while (true)
            {
                var rpc = await connection.Data.ReceiveAsync<RpcRequest>(running);
                var request = (Execute)rpc.Bind(ChannelKind.Executor);
                workers.RemoveAll(task => task.IsCompletedSuccessfully);
                // Also bound tasks holding completed payloads while the writer is blocked.
                if (workers.Count >= Protocol.MaxInFlight)
                {
                    var done = await Task.WhenAny(workers);
                    await done;
                    workers.Remove(done);
                }
                var work = gate.Admit(rpc.Id, request);
                workers.Add(Task.Run(() => ProcessAsync(rpc.Id, work)));
            }
        }

        async Task ReceiveControlAsync()
        {
            while (true)
            {
                var rpc = await connection.Control.ReceiveAsync<RpcRequest>(running);
                var control = (Control)rpc.Bind(ChannelKind.Control);
                var ack = gate.Apply(control);
                if(propagate!=null && (control.Action==ControlKind.Stop && ack.State==ControlState.Stopped ||
                    control.Action==ControlKind.Resume && ack.State==ControlState.Running))
                    await propagate(control.Action==ControlKind.Resume);
                await connection.Control.SendAsync(Wire.Success(rpc.Id, ack), running);
            }
        }

        using (connection)
        {
            await connection.AcceptAsync(scope, privilege, capabilities, running);
            var controlLoop = ReceiveControlAsync();
            var dataLoop = ReceiveWorkAsync();
            try
            {
                var first = await Task.WhenAny(controlLoop, dataLoop);
                await first;
            }
            finally
            {
                gate.Abort();
                lifetime.Cancel();
                connection.Dispose();
                try { await Task.WhenAll(controlLoop, dataLoop); }
                catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException) { }
                await Task.WhenAll(workers);
            }
        }
    }
}
