using System.Diagnostics;
using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed record Window(string Id, string Title, WindowInfo? Details = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string? Match { get; init; }
}
public sealed record Packet(ClientReply Reply, ReadOnlyMemory<byte> Bytes = default)
{
    public static Packet Ok<T>(T data) => new(ClientReply.Done(data));
    public static Packet Fail(string code) => new(ClientReply.Error(code));
}

public interface IExecutor : IAsyncDisposable
{
    string? Generation { get; }
    IReadOnlyList<Window> Windows { get; }
    bool Simulated => true;
    void ValidateStep(ClientStep step) { }
    Privilege Foreground => Privilege.Standard;
    Task<IReadOnlyList<Window>> ListAsync(Deadline deadline, CancellationToken token) => Task.FromResult(Windows);
    Task EnsureAsync(CancellationToken token);
    Task<Reply> StepAsync(string generation, string window, ClientStep step, Deadline deadline, CancellationToken token);
    Task HaltAsync(bool resume);
    Task RetireAsync();
}

// The installation selects one fixed executable. A real backend never falls back to a simulation.
public sealed class WorkerProcess(string instance, string executable, string? library,
    IDesktopState desktop, Func<IChildListener> listen, bool elevated = false) : IExecutor
{
    private readonly SemaphoreSlim lifecycle = new(1);
    private volatile ExecutorConnection? link;
    private Process? child;
    public string? Generation => link is { Disconnected.IsCompleted: false } active ? active.Peer.Scope.Generation : null;
    public bool Simulated => library == null;
    public void ValidateStep(ClientStep step) { if(!Simulated) desktop.ValidateStep(step); }
    public Privilege Foreground => Simulated ? Privilege.Standard : desktop.ForegroundPrivilege();
    public IReadOnlyList<Window> Windows { get; } = library==null ? [new("window", "Editor"), new("second", "Notes")] : [];

    public async Task<IReadOnlyList<Window>> ListAsync(Deadline deadline, CancellationToken token)
    {
        if (Simulated) return Windows;
        var active=link ?? throw new ProtocolException("DISCONNECTED");
        var operation=await active.SubmitAsync(new("catalog",active.Peer.Scope.Generation),
            [new Step(StepKind.ListWindows)],deadline,token);
        var response=await operation.Completion;
        if (response.Result.Steps[0].Error is {} error) throw new ProtocolException(error.ToString());
        return DesktopPayload.Decode<CatalogEntry[]>(response.Content)
            .Select(w=>new Window(w.Info.Id,w.Info.Title,w.Info) { Match=w.Match }).ToArray();
    }

    public async Task EnsureAsync(CancellationToken token)
    {
        await lifecycle.WaitAsync(token);
        try
        {
            if (Generation != null) return;
            await CloseAsync();
            var scope = new Scope(instance, Protocol.NewId());
            var start = new ProcessStartInfo(executable)
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardInput = true,
                WorkingDirectory = Path.GetDirectoryName(executable)!
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var pipes = listen();
            try
            {
                child = Process.Start(start) ?? throw new ProtocolException("WORKER_START_FAILED");
                string mode=Simulated?"manager":elevated?"elevated":"desktop";
                await child.StandardInput.WriteLineAsync($"{pipes.Name} {Environment.ProcessId} {instance} {scope.Generation} {mode}");
                if(library!=null) await child.StandardInput.WriteLineAsync(library);
                child.StandardInput.Close();
                var pair = await pipes.AcceptAsync(child.Id, timeout.Token);
                link = await ExecutorConnection.ConnectAsync(pair, scope, elevated?Privilege.Elevated:Privilege.Standard, timeout.Token);
                _=RetireDisconnectedAsync(link);
            }
            catch
            {
                pipes.Dispose();
                var failed=child;
                if (!Simulated && failed != null && !failed.HasExited)
                    await Task.WhenAny(failed.WaitForExitAsync(), Task.Delay(350));
                var exitCode=failed?.HasExited==true ? failed.ExitCode : -1;
                await CloseAsync();
                if(!Simulated && exitCode>=10)
                    throw new ProtocolException(exitCode switch
                    {
                        10=>"DRIVER_MISSING",11=>"DRIVER_ARCH",12=>"DRIVER_HASH",13=>"DRIVER_SYMBOL",
                        14=>"DRIVER_ABI",15=>"DRIVER_TOOLS",17=>"DRIVER_LOAD_FAILED",_=>"EXECUTOR_START_FAILED"
                    });
                throw;
            }
        }
        finally { lifecycle.Release(); }
    }

    public async Task<Reply> StepAsync(string generation, string window, ClientStep step, Deadline deadline, CancellationToken token)
    {
        var active = link;
        if (active == null || active.Peer.Scope.Generation != generation) throw new ProtocolException("STALE_TARGET");
        if (!Simulated)
        {
            ValidateStep(step);
            var call=await active.SubmitAsync(new(window,generation),
                [new Step(StepKind.Desktop,Operation:step)],deadline,token);
            return await call.Completion;
        }
        var operation = step.Action switch
        {
            ActionKind.Click => new Step(StepKind.Click),
            ActionKind.Capture => new Step(StepKind.Capture),
            _ => new Step(StepKind.Wait, step.DelayMs ?? 1)
        };
        var target = new TargetRef(window, generation, "snap", "button");
        var submitted = await active.SubmitAsync(target, [operation], deadline, token);
        return await submitted.Completion;
    }

    public async Task HaltAsync(bool resume)
    {
        var active = link;
        if (active != null)
        {
            if (resume) await active.ResumeAsync();
            else await active.StopAsync();
        }
    }

    private async Task RetireDisconnectedAsync(ExecutorConnection current)
    {
        await current.Disconnected;
        await lifecycle.WaitAsync();
        try { if(ReferenceEquals(link,current)) await CloseAsync(); }
        finally { lifecycle.Release(); }
    }

    private async Task CloseAsync()
    {
        var previous = link;
        link = null;
        if (previous != null) await previous.DisposeAsync();
        if (child == null) return;
        using var old = child;
        child = null;
        try { await old.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (TimeoutException)
        {
            if (!old.HasExited) old.Kill();
            await old.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    public async Task RetireAsync()
    {
        await lifecycle.WaitAsync();
        try { await CloseAsync(); }
        finally { lifecycle.Release(); }
    }
    public async ValueTask DisposeAsync() => await RetireAsync();
}
