using CuaMux.Platform.Windows;
using CuaMux.Contracts;
using CuaMux.Transport;

// Test fixture only. No desktop calls and no shared instance discovery.
if (!Console.IsInputRedirected) return 2;
using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(35));
try
{
    var token = lifetime.Token;
    var fields = (await Console.In.ReadLineAsync(token))?.Split(' ');
    if (fields is not [var name, var parent, var instance, var generation, var mode]) return 2;
    if (mode == "manager") lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
    using var channels = await LocalPipes.ConnectAsync(name, int.Parse(parent), token);
    var scope = new Scope(instance, generation);
    var privilege = LocalPipes.CurrentPrivilege();
    var features = new Capabilities(Support.Supported, Support.PermissionRequired,
        Support.Supported, Support.Unknown, Support.Unsupported);

    if (mode == "orphan")
    {
        // A broken peer accepts cancellation, then sends no terminal result.
        await channels.AcceptAsync(scope, privilege, features, token);
        var work = await channels.Data.ReceiveAsync<RpcRequest>(token);
        var cancel = await channels.Control.ReceiveAsync<RpcRequest>(token);
        var command = (Control)cancel.Bind(ChannelKind.Control);
        Protocol.Require(command.Action == ControlKind.Cancel && command.RequestId == work.Id);
        await channels.Control.SendAsync(Wire.Success(cancel.Id, new Ack(scope, 0, ControlState.Accepted, 1)), token);
        await channels.Data.ReceiveAsync<RpcRequest>(token);
    }
    else if (mode == "stale")
    {
        await channels.AcceptAsync(scope, privilege, features, token);
        var envelope = await channels.Data.ReceiveAsync<RpcRequest>(token);
        var current = (Execute)envelope.Bind(ChannelKind.Executor);
        var stale = ExecutionResult.Interrupted(current, Failure.TargetChanged, false)
            with { Scope = scope with { Generation = "previous" } };
        await channels.Data.SendAsync(Wire.Success(envelope.Id, stale), token);
        var valid = new ExecutionResult(scope, current.StopEpoch,
            [new(0, StepStatus.Completed, Dispatch.Sent, Cleanup.NotRequired)]);
        await channels.Data.SendAsync(Wire.Success(envelope.Id, valid), token);
        await channels.Data.ReceiveAsync<RpcRequest>(token);
    }
    else
    {
        var mock = new MockTarget(mode);
        await ExecutorHost.RunAsync(channels, scope, privilege, features, mock.ExecuteAsync, token);
    }
    return 0;
}
catch (ProtocolException e) { Console.Error.WriteLine(e.Message); return 3; }
catch (Exception e) when (e is IOException or ObjectDisposedException) { return 0; }
catch (OperationCanceledException) { return lifetime.IsCancellationRequested ? 4 : 0; }
catch (Exception e) { Console.Error.WriteLine(e.GetType().Name); return 5; }
