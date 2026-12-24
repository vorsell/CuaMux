using CuaMux.Platform.Windows;
using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal sealed class Fixture : IAsyncDisposable
{
    private readonly LocalPipes server = new();
    private readonly Process child = new();
    private readonly CancellationTokenSource setup = new(TimeSpan.FromSeconds(8));
    private readonly int expectedExit;
    public Scope Scope { get; }
    public ChannelPair Channels { get; private set; } = null!;
    public ExecutorConnection Link { get; private set; } = null!;
    public CancellationToken Token => setup.Token;

    private Fixture(string mode, string instance, int expectedExit)
    {
        Scope = new(instance, Protocol.NewId());
        this.expectedExit = expectedExit;
        string file = Path.Combine(AppContext.BaseDirectory, "CuaMux.MockExecutor.dll");
        if (!File.Exists(file)) throw new FileNotFoundException("Build the mock executor first");
        child.StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = AppContext.BaseDirectory
        };
        child.StartInfo.ArgumentList.Add(file);
        if (!child.Start()) throw new InvalidOperationException("Mock process did not start");
        child.StandardInput.WriteLine($"{server.Name} {Environment.ProcessId} {Scope.InstanceId} {Scope.Generation} {mode}");
        child.StandardInput.Close();
    }

    public static async Task<Fixture> StartAsync(string mode = "normal", bool raw = false,
        string instance = "manager-1", int expectedExit = 0)
    {
        var fixture = new Fixture(mode, instance, expectedExit);
        try
        {
            fixture.Channels = await fixture.server.AcceptAsync(fixture.child.Id, fixture.Token);
            if (!raw)
                fixture.Link = await ExecutorConnection.ConnectAsync(fixture.Channels, fixture.Scope,
                    LocalPipes.CurrentPrivilege(), fixture.Token);
            return fixture;
        }
        catch
        {
            await fixture.DisposeAsync();
            throw;
        }
    }

    public async Task WaitForClickAsync()
    {
        if (await child.StandardOutput.ReadLineAsync(Token) != "CLICKED")
            throw new InvalidOperationException("Mock did not observe click");
    }

    public Task<Operation> StartWorkAsync(params Step[] steps) =>
        Link.SubmitAsync(new("window", Scope.Generation, "snap", "button"), steps, new Deadline(6000));

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (Link != null) await Link.DisposeAsync();
            server.Dispose();
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            try { await child.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException)
            {
                if (!child.HasExited) child.Kill();
                await child.WaitForExitAsync();
                throw new InvalidOperationException("Mock did not exit on disconnect");
            }
            if (child.ExitCode != expectedExit)
                throw new InvalidOperationException($"Mock exit={child.ExitCode}, expected={expectedExit}: " +
                    await child.StandardError.ReadToEndAsync());
        }
        finally { child.Dispose(); server.Dispose(); setup.Dispose(); }
    }
}
