using CuaMux.Platform;
using CuaMux.Platform.Windows;
using System.IO.Pipes;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

internal sealed class Server : IDisposable
{
    private static NamedPipeServerStream Listener(bool first) => new(Endpoint.Name, PipeDirection.InOut, 64,
        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly |
        (first ? PipeOptions.FirstPipeInstance : 0), 16384, 16384);

    // Reserve the endpoint until the retiring services have all been disposed.
    private NamedPipeServerStream listener = Listener(true);
    public bool ReopenPanel {get;private set;}=true;
    public void Dispose() => listener.Dispose();

    public async Task<bool> RunAsync(Settings settings, bool reopen,bool replacement=false)
    {
        using var lifetime = new CancellationTokenSource();
        string id = Protocol.NewId();
        var scope = new Scope(id, Protocol.NewId());
        var store=new SettingsStore(Endpoint.Root,Endpoint.Name,WindowsProcesses.IsTransientReplace);
        var desktop=WindowsDesktop.Instance;
        var journal=new FileAudit(store.Logs(settings),settings.Audit);
        var backend = new WorkerProcess(id, settings.Desktop.Library == null ? Endpoint.Mock : Endpoint.Desktop,
            settings.Desktop.Library,desktop,()=>new LocalPipes());
        using var listeners=backend.Simulated ? null : new StopListeners(settings.EmergencyStop,
            (options,action)=>new WindowsStopListener(options,action),desktop);
        await using var sounds=new SoundQueue(WindowsAudio.CanNotify,
            (cue,preview)=>WindowsAudio.Play(SoundQueue.Clip(cue),preview || cue is SoundCue.EmergencyStop or SoundCue.Resume));
        await using var state = new Coordinator(backend, settings, journal,
            store:store,applications:new WindowsApplicationLauncher(),stopListeners:listeners,broker:backend.Simulated?null:
                new BrokerLink(id,new(settings.Desktop.Library!,settings.EmergencyStop),listeners))
            { PostSound=sounds.Post, PreviewSound=sounds.Preview };
        var clients = new List<Task>();
        if (replacement || reopen) state.OpenAfterRestart(reopen);
        if (!backend.Simulated) state.Desktop(!desktop.InputAccessible());
        var panel=new PanelHost(state,id,()=>new LocalPipes(),PanelLauncher.Start).RunAsync(lifetime.Token);
        var tick = MonitorAsync(state, desktop, !backend.Simulated, lifetime.Token);
        try
        {
            while (!state.Exiting.IsCompleted)
            {
                var accept = listener.WaitForConnectionAsync(lifetime.Token);
                if (replacement || reopen)
                {
                    // Only the replacement process has a waiting parent.
                    await Console.Out.WriteLineAsync("READY");
                    await Console.Out.FlushAsync();
                    reopen = replacement = false;
                }
                var done = await Task.WhenAny(accept, state.Exiting, tick);
                if (done == tick) { await tick; break; }
                if (done != accept) break;
                await accept;
                clients.RemoveAll(t => t.IsCompleted);
                if (clients.Count >= 60)
                {
                    listener.Disconnect();
                    continue;
                }
                var connected = listener;
                listener = Listener(false);
                clients.Add(Task.Run(() => HandleAsync(connected, state, scope, lifetime.Token)));
            }
        }
        finally
        {
            if (!state.RestartRequested) listener.Dispose();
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
        ReopenPanel=state.ReopenPanel;
        return state.RestartRequested;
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

    private static async Task HandleAsync(NamedPipeServerStream stream, Coordinator state, Scope scope, CancellationToken lifetime)
    {
        using var pipe = new MessageStream(stream);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(5000);
        var token = timeout.Token;
        try
        {
            Endpoint.CheckPeer(stream);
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
            or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
    }
}
