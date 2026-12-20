using CuaMux.Contracts;

namespace CuaMux.Transport;

public readonly record struct Deadline
{
    public long ExpiresAtMs { get; }
    public int RemainingMs => (int)Math.Clamp(ExpiresAtMs - Environment.TickCount64, 0, Protocol.MaxTimeoutMs);

    public Deadline(int timeoutMs) : this(timeoutMs, Protocol.MaxTimeoutMs) { }

    // A queue lease can outlast the per-call wire cap. Never reset its original end time.
    public static Deadline ForQueue(int ttlMs) => new(ttlMs, 3600000);

    private Deadline(int timeoutMs, int maximum)
    {
        Protocol.Require(timeoutMs > 0 && timeoutMs <= maximum, "INVALID_TIMEOUT");
        ExpiresAtMs = Environment.TickCount64 + timeoutMs;
    }
}

public sealed record Reply(ExecutionResult Result, ReadOnlyMemory<byte> Content = default);

public sealed record Operation(string RequestId, Scope Scope, int StopEpoch, Task<Reply> Completion);
