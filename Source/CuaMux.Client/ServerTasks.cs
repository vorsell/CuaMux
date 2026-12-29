using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

internal sealed partial class Server
{
    private static async Task DrainAsync(Coordinator state, List<Task> clients, Task tick, Task panel,
        CancellationTokenSource lifetime)
    {
        // Give a stop command a chance to send its receipt before ending other connections.
        await Task.WhenAny(Task.WhenAll(clients), Task.Delay(300));
        // The outgoing panel must have actually exited before its successor is launched.
        try
        {
            if (state.RestartRequested) await panel.WaitAsync(TimeSpan.FromSeconds(6));
        }
        finally { await lifetime.CancelAsync(); }
        try { await Task.WhenAll(clients.Append(tick).Append(panel)).WaitAsync(TimeSpan.FromSeconds(4)); }
        catch (OperationCanceledException) { }
        catch (TimeoutException) when (!state.RestartRequested) { }
    }

    private static async Task MonitorAsync(Coordinator manager, IDesktopState desktop, bool live, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        long last = Environment.TickCount64;
        while (await timer.WaitForNextTickAsync(token))
        {
            if (live)
            {
                long now = Environment.TickCount64;
                // A long gap may represent sleep. Never replay inputs from before an unobserved interval.
                if (now-last>5000) manager.Desktop(true);
                last=now;
                manager.Desktop(!desktop.InputAccessible());
            }
            await manager.MaintainAsync();
        }
    }

    private static async Task HandleAsync<T>(T stream, Coordinator state, Scope scope, CancellationToken lifetime,
        Action<T> checkPeer) where T : Stream
    {
        using var pipe = new MessageStream(stream);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(5000);
        var token = timeout.Token;
        try
        {
            checkPeer(stream);
            var greeting = await pipe.ReceiveAsync<RpcRequest>(token);
            var hello = (Hello)greeting.Bind(ChannelKind.Client, true);
            var version = hello.Negotiate(ChannelKind.Client, null);
            await pipe.SendAsync(Wire.Success(greeting.Id, new Welcome(ChannelKind.Client, version, scope,
                Privilege.Standard, new(Support.Unknown, Support.Unknown, Support.Unknown, state.HotkeySupport, state.HotkeySupport))), token);
            var auth = await pipe.ReceiveAsync<RpcRequest>(token);
            Caller caller;
            try
            {
                if (auth.Bind(ChannelKind.Client) is not ClientOpen open) throw new ProtocolException("IDENTITY_REQUIRED");
                var connection = state.Connect(open);
                caller = connection.Caller;
                await pipe.SendAsync(Wire.Success(auth.Id, connection.Ready), token);
            }
            catch (ProtocolException e)
            {
                await pipe.SendAsync(new RpcResponse("2.0", auth.Id, Error: new(-32002, e.Message)), token);
                return;
            }
            var request = await pipe.ReceiveAsync<RpcRequest>(token);
            if (request.Bind(ChannelKind.Client) is not ClientCommand command) throw new ProtocolException("METHOD_NOT_ALLOWED");
            timeout.CancelAfter(command.TimeoutMs + 3000);
            // A client sends exactly one command per connection. Disconnect cancels synchronous work.
            using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(token);
            var eof = stream.ReadAsync(new byte[1], token).AsTask();
            var task = state.CommandAsync(caller, command, abandoned.Token);
            if (await Task.WhenAny(eof, task) == eof) await abandoned.CancelAsync();
            var packet = await task;
            var reply=packet.Bytes is {Length:>0} ? packet.Reply with {ScreenshotFolder=state.ScreenshotFolder} : packet.Reply;
            if (!eof.IsCompleted)
                await pipe.SendAsync(Wire.Success(request.Id, reply), token, packet.Bytes);
            await timeout.CancelAsync();
            try { await eof; } catch (OperationCanceledException) { }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException
            or ArgumentException or System.Net.Sockets.SocketException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }
}
