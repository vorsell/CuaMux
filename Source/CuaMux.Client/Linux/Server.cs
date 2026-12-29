using System.Diagnostics;
using System.Net.Sockets;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Platform;
using CuaMux.Platform.Linux;

namespace CuaMux.Client;

// The simulation and private X11 lab use the same authenticated host.
internal sealed partial class Server : IDisposable
{
    private readonly Socket listener = LinuxPeer.Listen(Endpoint.Address, 64);
    public bool ReopenPanel { get; private set; }
    public void Dispose() => listener.Dispose();

    private sealed class NoDesktop : IDesktopState
    {
        public bool InputAccessible() => false;
        public int ForegroundPid() => 0;
        public Privilege ForegroundPrivilege() => Privilege.Unknown;
    }

    private static Process LaunchPanel()
    {
        string folder = Path.GetDirectoryName(Endpoint.Panel)!;
        Protocol.Require(File.Exists(Endpoint.Panel) && File.Exists(Path.Combine(folder, "Languages", "En.json"))
            && File.Exists(Path.Combine(folder, "Assets", "Icons", "Idle.ico")), "PANEL_MISSING");
        Protocol.Require(Environment.GetEnvironmentVariable("QT_QPA_PLATFORM") == "offscreen" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")), "DISPLAY_REQUIRED");
        return Process.Start(new ProcessStartInfo(Endpoint.Panel, "--panel")
        {
            UseShellExecute = false, RedirectStandardInput = true, WorkingDirectory = folder
        }) ?? throw new ProtocolException("PANEL_FAILED");
    }

    public async Task<bool> RunAsync(Settings settings, bool reopen, bool replacement = false)
    {
        Endpoint.Validate(settings);
        using var lifetime = new CancellationTokenSource();
        var scope = new Scope(Protocol.NewId(), Protocol.NewId());
        var store = new SettingsStore(Endpoint.Root, Endpoint.Name, validateHost: Endpoint.ValidateSettings);
        var library=settings.Desktop.Library;
        using var x11=library==null ? null : new X11Desktop(manager:true);
        IDesktopState desktop=x11 is null ? new NoDesktop() : x11;
        var image=library==null ? Endpoint.Mock : Endpoint.Desktop;
        var backend = new WorkerProcess(scope.InstanceId, image, library, desktop, () => new UnixChannels(image));
        using var listeners=x11==null ? null : new StopListeners(settings.EmergencyStop,x11.Listen,desktop);
        await using var state = new Coordinator(backend, settings,
            new FileAudit(store.Logs(settings), settings.Audit), store: store,stopListeners:listeners);
        if(x11!=null) state.Desktop(!desktop.InputAccessible());
        if (replacement || reopen) state.OpenAfterRestart(reopen);

        var clients = new List<Task>();
        var panel = new PanelHost(state, scope.InstanceId, () => new UnixChannels(Endpoint.Panel), LaunchPanel)
            .RunAsync(lifetime.Token);
        var tick = MonitorAsync(state, desktop, !backend.Simulated, lifetime.Token);
        try
        {
            await Console.Out.WriteLineAsync("READY");
            await Console.Out.FlushAsync();
            while (!state.Exiting.IsCompleted)
            {
                var accept = listener.AcceptAsync(lifetime.Token).AsTask();
                var done = await Task.WhenAny(accept, state.Exiting, tick);
                if (done == tick) { await tick; break; }
                if (done != accept) break;
                var socket = await accept;
                clients.RemoveAll(task => task.IsCompleted);
                if (clients.Count >= 60) { socket.Dispose(); continue; }
                var stream = new NetworkStream(socket, ownsSocket: true);
                clients.Add(Task.Run(() => HandleAsync(stream, state, scope, lifetime.Token,
                    _ => LinuxPeer.Check(socket, Endpoint.Image))));
            }
        }
        finally
        {
            if (!state.RestartRequested) listener.Dispose();
            await DrainAsync(state, clients, tick, panel, lifetime);
        }
        ReopenPanel = state.ReopenPanel;
        return state.RestartRequested;
    }
}
