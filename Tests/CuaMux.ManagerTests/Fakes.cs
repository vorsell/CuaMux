using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.ManagerTests;

internal sealed class Clock : TimeProvider
{
    public long Now { get; private set; } = 1_900_000_000_000;
    public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds(Now);
    public void Add(int ms) => Now += ms;
}

internal sealed class Journal : IAudit
{
    public bool Healthy { get; set; } = true;
    public List<AuditEvent> Events { get; } = [];
    public void Write(AuditEvent entry) => Events.Add(entry);
}

internal sealed class Fake : IExecutor
{
    public string? Generation { get; private set; }
    public IReadOnlyList<Window> Windows { get; } = [new("window", "Editor"), new("second", "Notes")];
    public int Writes;
    public int Reads;
    public int BlockAt;
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task EnsureAsync(CancellationToken token)
    {
        Generation ??= Protocol.NewId();
        return Task.CompletedTask;
    }
    public async Task<Reply> StepAsync(string generation, string window, ClientStep step, Deadline deadline, CancellationToken token)
    {
        bool click = step.Action == ActionKind.Click;
        if (click && Interlocked.Increment(ref Writes) == BlockAt)
        {
            Entered.TrySetResult();
            await Finish.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        if (!click) Interlocked.Increment(ref Reads);
        if (step.Action == ActionKind.Wait)
        {
            Entered.TrySetResult();
            await Finish.Task.WaitAsync(TimeSpan.FromSeconds(4), token);
        }
        return new(new(new("test", generation), 0,
            [new(0, StepStatus.Completed, click ? Dispatch.Sent : Dispatch.NotSent, Cleanup.NotRequired)]));
    }
    public Func<bool,Task>? Control {get;set;}
    public Task HaltAsync(bool resume) => Control?.Invoke(resume)??Task.CompletedTask;
    public Task RetireAsync() { Generation = null; return Task.CompletedTask; }
    public ValueTask DisposeAsync() { Finish.TrySetResult(); return ValueTask.CompletedTask; }
}

internal sealed class Host : IAsyncDisposable
{
    public readonly Clock Time = new();
    public readonly Journal Log = new();
    public readonly Fake Worker = new();
    public readonly List<Reminder> Events = [];
    public readonly List<SoundCue> Sounds = [];
    public readonly Coordinator Manager;
    public readonly Caller A, B, A2;
    public Settings Options = new();
    public readonly string Ticket;

    public Host(Settings? config = null,StopListeners? listeners=null)
    {
        Options = config ?? new();
        Manager = new(Worker, Options, Log, Time, Events.Add, () => Options,stopListeners:listeners)
            {PostSound=(cue,_)=>Sounds.Add(cue)};
        var a = Manager.Connect(new("label", "main", "same"));
        A = a.Caller;
        Ticket = a.Ready.Credential!;
        A2 = Manager.Connect(new("label", "another", Credential: Ticket)).Caller;
        B = Manager.Connect(new("label", "main", "same")).Caller;
    }
    public Task<Packet> Run(Caller c, ClientCommand cmd) => Manager.CommandAsync(c, cmd);
    public async Task Tick(int ms) { Time.Add(ms); await Manager.MaintainAsync(); }
    public ValueTask DisposeAsync() => Manager.DisposeAsync();
}
