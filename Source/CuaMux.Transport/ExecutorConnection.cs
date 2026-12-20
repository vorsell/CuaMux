using System.Globalization;
using CuaMux.Contracts;

namespace CuaMux.Transport;

// Manager side of one executor generation. A broken connection is terminal.
public sealed class ExecutorConnection : IAsyncDisposable
{
    private sealed record Pending(Execute Request)
    {
        public TaskCompletionSource<Reply> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly ChannelPair pipes;
    private readonly object sync = new();
    private readonly Dictionary<string, Pending> pending = [];
    private readonly SemaphoreSlim dataWriter = new(1);
    private readonly SemaphoreSlim controlCalls = new(1);
    private readonly SemaphoreSlim slots = new(Protocol.MaxInFlight);
    private readonly CancellationTokenSource closing = new();
    private readonly Task reader;
    private long sequence;
    private int epoch;
    private bool stopped;
    private bool closed;
    public Welcome Peer { get; }
    public Task Disconnected => reader;

    private ExecutorConnection(ChannelPair pipes, Welcome peer)
    {
        this.pipes = pipes;
        Peer = peer;
        reader = ReceiveAsync();
    }

    public static async Task<ExecutorConnection> ConnectAsync(ChannelPair pipes, Scope scope,
        Privilege expectedPrivilege, CancellationToken token)
    {
        try { return new(pipes, await pipes.ConnectAsync(scope, expectedPrivilege, token)); }
        catch { pipes.Dispose(); throw; }
    }

    public async Task<Operation> SubmitAsync(TargetRef target, IReadOnlyList<Step> steps,
        Deadline deadline, CancellationToken token = default)
    {
        Protocol.Require(steps.Count is > 0 and <= Protocol.MaxSteps);
        var snapshot = steps.ToArray();
        int submittedEpoch;
        lock (sync)
        {
            Protocol.Require(!closed, "DISCONNECTED");
            Protocol.Require(!stopped, "STOPPED");
            submittedEpoch = epoch;
        }
        Protocol.Require(slots.Wait(0), "BUSY");
        bool registered = false;
        try
        {
            using var write = CancellationTokenSource.CreateLinkedTokenSource(token, closing.Token);
            write.CancelAfter(deadline.RemainingMs);
            if (deadline.RemainingMs == 0) throw new ProtocolException("DEADLINE_EXPIRED");
            await dataWriter.WaitAsync(write.Token);
            try
            {
                var id = checked(++sequence).ToString(CultureInfo.InvariantCulture);
                int remaining = deadline.RemainingMs;
                Protocol.Require(remaining > 0, "DEADLINE_EXPIRED");
                var request = new Execute(Peer.Scope, submittedEpoch, target, snapshot,
                    remaining, deadline.ExpiresAtMs);
                var frame = Wire.Request(id, "execute", request);
                var entry = new Pending(request);
                lock (sync)
                {
                    Protocol.Require(!closed, "DISCONNECTED");
                    Protocol.Require(!stopped && epoch == submittedEpoch, "STOPPED");
                    write.Token.ThrowIfCancellationRequested();
                    pending.Add(id, entry);
                    registered = true;
                }
                try { await pipes.Data.SendAsync(frame, write.Token); }
                catch (Exception e) when (IsLinkError(e)) { Close(Failure.Disconnected); }
                return new(id, Peer.Scope, submittedEpoch, AwaitReplyAsync(id, entry, deadline, token));
            }
            finally { dataWriter.Release(); }
        }
        finally { if (!registered) slots.Release(); }
    }

    private async Task<Reply> AwaitReplyAsync(string id, Pending item, Deadline deadline, CancellationToken token)
    {
        Failure failure;
        try { return await item.Completion.Task.WaitAsync(TimeSpan.FromMilliseconds(deadline.RemainingMs), token); }
        catch (TimeoutException) { failure = Failure.Deadline; }
        catch (OperationCanceledException) { failure = Failure.Cancelled; }

        // Keep the slot until the peer finishes or disconnects. Never replay an uncertain input.
        _ = CancelExpiredAsync(id, item);
        return new(ExecutionResult.Interrupted(item.Request, failure, uncertain: true));
    }

    private async Task CancelExpiredAsync(string id, Pending item)
    {
        try
        {
            await ControlAsync(ControlKind.Cancel, id, item.Request.StopEpoch);
            // Bound abandoned slots even if a peer acknowledges cancellation but never finishes.
            // This drain period is separate from the caller's already exhausted budget.
            await item.Completion.Task.WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception e) when (e is TimeoutException || IsLinkError(e)) { Close(Failure.Disconnected); }
    }

    private async Task ReceiveAsync()
    {
        try
        {
            while (!closing.IsCancellationRequested)
            {
                var response = await pipes.Data.ReceiveAsync<RpcResponse>(closing.Token);
                var result = response.Read<ExecutionResult>();
                var content = await pipes.Data.ReceiveContentAsync(result.Attachment, closing.Token);
                if (result.Scope != Peer.Scope) continue;
                lock (sync)
                {
                    if (!pending.TryGetValue(response.Id, out var entry)) continue;
                    if (entry.Request.StopEpoch != result.StopEpoch) continue;
                    result.Match(entry.Request);
                    pending.Remove(response.Id);
                    slots.Release();
                    entry.Completion.TrySetResult(new(result, content));
                }
            }
        }
        catch (Exception e) when (IsLinkError(e))
        {
            Close(e is ProtocolException ? Failure.InvalidReply : Failure.Disconnected);
        }
        finally { Close(Failure.Disconnected); }
    }

    public Task<Ack> CancelAsync(Operation operation)
    {
        Protocol.Require(operation.Scope == Peer.Scope, "STALE_GENERATION");
        Protocol.Sequence(operation.RequestId);
        return ControlAsync(ControlKind.Cancel, operation.RequestId, operation.StopEpoch);
    }

    public Task<Ack> StopAsync(bool newBoundary=false) => ControlAsync(ControlKind.Stop,newBoundary:newBoundary);
    public Task<Ack> ResumeAsync() => ControlAsync(ControlKind.Resume);
    public Task<Ack> HealthAsync() => ControlAsync(ControlKind.Health);

    private async Task<Ack> ControlAsync(ControlKind action, string? target = null, int? requestEpoch = null,bool newBoundary=false)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var token = timeout.Token;
        bool entered = false;
        try
        {
            await controlCalls.WaitAsync(token);
            entered = true;
            lock (sync)
            {
                Protocol.Require(!closed, "DISCONNECTED");
                if (action == ControlKind.Stop && (!stopped || newBoundary))
                {
                    stopped = true;
                    epoch = checked(epoch + 1);
                }
            }
            var request = Wire.Request(Protocol.NewId(), "control",
                new Control(Peer.Scope, requestEpoch ?? epoch, action, target));
            await pipes.Control.SendAsync(request, token);
            var response = await pipes.Control.ReceiveAsync<RpcResponse>(token);
            var ack = response.Read<Ack>();
            Protocol.Require(response.Id == request.Id && ack.Scope == Peer.Scope &&
                ack.StopEpoch == epoch, "WRONG_ACK");
            if (action == ControlKind.Cancel)
                Protocol.Require(ack.State is ControlState.Accepted or ControlState.Finished or ControlState.Stale,
                    "CANCEL_UNCONFIRMED");
            if (action == ControlKind.Stop) Protocol.Require(ack.State == ControlState.Stopped, "STOP_UNCONFIRMED");
            if (action == ControlKind.Resume)
            {
                Protocol.Require(ack.State == ControlState.Running, "RESUME_UNCONFIRMED");
                lock (sync) stopped = false;
            }
            return ack;
        }
        catch (Exception e) when (IsLinkError(e)) { Close(Failure.Disconnected); throw; }
        finally { if (entered) controlCalls.Release(); }
    }

    private static bool IsLinkError(Exception e) =>
        e is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException;

    private void Close(Failure failure)
    {
        lock (sync)
        {
            if (closed) return;
            closed = true;
            foreach (var item in pending.Values)
            {
                item.Completion.TrySetResult(new(ExecutionResult.Interrupted(item.Request, failure, uncertain: true)));
                slots.Release();
            }
            pending.Clear();
        }
        closing.Cancel();
        pipes.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Close(Failure.Disconnected);
        await reader;
    }
}
