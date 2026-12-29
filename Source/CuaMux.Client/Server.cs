using CuaMux.Platform;
using CuaMux.Platform.Windows;
using System.IO.Pipes;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

internal sealed partial class Server : IDisposable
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
                clients.Add(Task.Run(() => HandleAsync(connected, state, scope, lifetime.Token, Endpoint.CheckPeer)));
            }
        }
        finally
        {
            if (!state.RestartRequested) listener.Dispose();
            await DrainAsync(state, clients, tick, panel, lifetime);
        }
        ReopenPanel=state.ReopenPanel;
        return state.RestartRequested;
    }
}
