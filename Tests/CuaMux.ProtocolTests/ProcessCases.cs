using CuaMux.Platform.Windows;
using System.Runtime.InteropServices;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private static void ProcessCases()
    {
        Test("desktop requires an active unlocked session with a valid WTS header", () =>
        {
            var info=Marshal.AllocHGlobal(20);
            try
            {
                bool Accessible(int state,int flags,int level=1,uint bytes=20)
                {
                    Marshal.WriteInt32(info,0,level);
                    Marshal.WriteInt32(info,8,42);
                    Marshal.WriteInt32(info,12,state);
                    Marshal.WriteInt32(info,16,flags);
                    return WindowsDesktop.ActiveUnlockedSession(info,bytes);
                }
                Check(Accessible(0,1));
                Check(!Accessible(0,0) && !Accessible(0,-1) && !Accessible(4,1));
                Check(!Accessible(0,1,level:2) && !Accessible(0,1,bytes:19));
                Check(!WindowsDesktop.ActiveUnlockedSession(0,232));
            }
            finally { Marshal.FreeHGlobal(info); }
            return Task.CompletedTask;
        });

        Test("wrong pipe client PID is rejected before the protocol handshake", async () =>
        {
            using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var listener = new LocalPipes();
            var accept = listener.AcceptAsync(0, lifetime.Token);
            var connect = LocalPipes.ConnectAsync(listener.Name, Environment.ProcessId, lifetime.Token);
            try { using var pair = await connect; }
            catch (IOException) { /* The listener may have closed both handles first. */ }
            await Reject<ProtocolException>(() => accept, "WRONG_PEER");
        });

        Test("child rejects incompatible major version before work", async () =>
        {
            await using var f = await Fixture.StartAsync(raw: true, expectedExit: 3);
            await f.Channels.Data.SendAsync(Wire.Request("h", "hello",
                new Hello(ChannelKind.Executor, new(99, 0), f.Scope)), f.Token);
            var response = await f.Channels.Data.ReceiveAsync<RpcResponse>(f.Token);
            Check(response.Id == "h");
            Throws<ProtocolException>(() => response.Read<Welcome>(), "VERSION_CONFLICT");
        });

        Test("child rejects execution on control pipe", async () =>
        {
            await using var f = await Fixture.StartAsync(raw: true, expectedExit: 3);
            await f.Channels.ConnectAsync(f.Scope, LocalPipes.CurrentPrivilege(), f.Token);
            await f.Channels.Control.SendAsync(Request("Execute"), f.Token);
            await Reject<IOException>(() => f.Channels.Control.ReceiveAsync<RpcResponse>(f.Token).AsTask());
        });

        Test("real peer privilege and generation, changed window refuses the batch", async () =>
        {
            await using var f = await Fixture.StartAsync();
            Check(f.Link.Peer.Privilege == LocalPipes.CurrentPrivilege() && f.Link.Peer.Scope == f.Scope);
            var op = await f.Link.SubmitAsync(Button(f.Scope) with { WindowId = "gone" },
                [Click, Click], new Deadline(3000));
            var result = (await op.Completion).Result.Steps;
            Check(result[0].Error == Failure.TargetChanged && result[1].Error == Failure.Skipped);
            Check(result.All(x => x.Dispatch == Dispatch.NotSent));
        });

        Test("out-of-order replies correlate with the correct requests", async () =>
        {
            await using var f = await Fixture.StartAsync();
            var first = await f.StartWorkAsync(Delay(800));
            var second = await f.StartWorkAsync(Click);
            var sent = (await second.Completion).Result.Steps.Single();
            Check(!first.Completion.IsCompleted && sent.Dispatch == Dispatch.Sent && sent.Effect == null);
            Check((await first.Completion).Result.Steps.Single().Dispatch == Dispatch.NotSent);
        });

        Test("cancel a batch twice, preserve the dispatched step and skip the rest", async () =>
        {
            await using var f = await Fixture.StartAsync("signal");
            var op = await f.StartWorkAsync(Click, Delay(5000), Click);
            await f.WaitForClickAsync();
            Check((await f.Link.CancelAsync(op)).State == ControlState.Accepted);
            var result = (await op.Completion).Result.Steps;
            Check(result[0].Dispatch == Dispatch.Sent && result[1].Status == StepStatus.Cancelled);
            Check(result[2].Error == Failure.Skipped && result[2].Dispatch == Dispatch.NotSent);
            Check((await f.Link.CancelAsync(op)).State == ControlState.Finished);
            Check((await f.Link.HealthAsync()).Active == 0);
        });

        Test("in-flight cap and independent emergency stop, manual resume", async () =>
        {
            await using var f = await Fixture.StartAsync();
            var ops = await Task.WhenAll(Enumerable.Range(0, Protocol.MaxInFlight)
                .Select(_ => f.StartWorkAsync(Delay(5000), Click)));
            await Reject<ProtocolException>(() => f.StartWorkAsync(Click), "BUSY");
            var stop = await f.Link.StopAsync();
            Check(stop.State == ControlState.Stopped);
            Check((await f.Link.StopAsync()).StopEpoch == stop.StopEpoch);
            foreach (var op in ops)
            {
                var result = (await op.Completion).Result;
                Check(result.Steps.All(s => s.Dispatch == Dispatch.NotSent));
                Check(result.Steps[0].Error == Failure.Stopped);
            }
            await Reject<ProtocolException>(() => f.StartWorkAsync(Click), "STOPPED");
            Check((await f.Link.ResumeAsync()).State == ControlState.Running);
            var fresh = await f.StartWorkAsync(Click);
            Check(fresh.StopEpoch == stop.StopEpoch);
            Check((await fresh.Completion).Result.Steps.Single().Dispatch == Dispatch.Sent);
        });

        Test("multi-chunk reply and subsequent request share a clean stream", async () =>
        {
            await using var f = await Fixture.StartAsync();
            var reply = await (await f.StartWorkAsync(Capture)).Completion;
            CheckPayload(reply.Content.Span);
            Check((await (await f.StartWorkAsync(Click)).Completion).Result.Steps[0].Dispatch == Dispatch.Sent);
        });

        Test("stop ACK arrives while the 2 MiB data pipe is deliberately undrained", async () =>
        {
            await using var f = await Fixture.StartAsync(raw: true);
            await f.Channels.ConnectAsync(f.Scope, LocalPipes.CurrentPrivilege(), f.Token);
            var request = new Execute(f.Scope, 0, Button(f.Scope), [Capture], 6000, new Deadline(6000).ExpiresAtMs);
            await f.Channels.Data.SendAsync(Wire.Request("1", "execute", request), f.Token);
            var response = await f.Channels.Data.ReceiveAsync<RpcResponse>(f.Token);
            var result = response.Read<ExecutionResult>();
            result.Match(request);
            // Only the descriptor was read. The child cannot finish its payload write yet.
            await f.Channels.Control.SendAsync(Wire.Request("stop", "control",
                new Control(f.Scope, 1, ControlKind.Stop)), f.Token);
            var ack = await f.Channels.Control.ReceiveAsync<RpcResponse>(f.Token);
            Check(ack.Id == "stop" && ack.Read<Ack>() is { StopEpoch: 1, State: ControlState.Stopped });
            var bytes = await f.Channels.Data.ReceiveContentAsync(result.Attachment, f.Token);
            CheckPayload(bytes);
        });

        Test("exit after dispatch yields unknown, restart rejects old references and expired budget", async () =>
        {
            Scope previous;
            Operation lost;
            var budget = new Deadline(10);
            await using (var first = await Fixture.StartAsync("crash", expectedExit: 42))
            {
                previous = first.Scope;
                lost = await first.StartWorkAsync(Click);
                Check((await lost.Completion).Result.Steps.Single() is
                    { Dispatch: Dispatch.Unknown, Cleanup: Cleanup.Unconfirmed, Error: Failure.Disconnected });
            }
            await using var next = await Fixture.StartAsync(instance: previous.InstanceId);
            Check(next.Scope.Generation != previous.Generation);
            await Reject<ProtocolException>(() => next.Link.CancelAsync(lost), "STALE_GENERATION");
            await Reject<ProtocolException>(() => next.Link.SubmitAsync(Button(previous), [Click], new Deadline(3000)),
                "STALE_TARGET");
            await Reject<ProtocolException>(() => next.Link.SubmitAsync(Button(next.Scope), [Click], budget),
                "DEADLINE_EXPIRED");
            var fresh = await next.StartWorkAsync(Click);
            Check((await fresh.Completion).Result.Steps.Single().Dispatch == Dispatch.Sent);
        });

        Test("forged late generation with the same id cannot complete a new request", async () =>
        {
            await using var f = await Fixture.StartAsync("stale");
            var op = await f.StartWorkAsync(Click);
            var result = (await op.Completion).Result;
            Check(result.Scope == f.Scope && result.Steps.Single().Dispatch == Dispatch.Sent);
        });

        Test("acknowledged cancellation without a final result closes the abandoned connection", async () =>
        {
            await using var f = await Fixture.StartAsync("orphan");
            using var cancel = new CancellationTokenSource();
            var op = await f.Link.SubmitAsync(Button(f.Scope), [Click], new Deadline(8000), cancel.Token);
            cancel.Cancel();
            var reply = await op.Completion;
            Check(reply.Result.Steps[0] is { Error: Failure.Cancelled, Dispatch: Dispatch.Unknown });
            await f.Link.Disconnected.WaitAsync(TimeSpan.FromSeconds(7));
            await Reject<ProtocolException>(() => f.StartWorkAsync(Click), "DISCONNECTED");
        });

        Test("deadline after dispatch cannot trigger replay or consume the next response", async () =>
        {
            await using var f = await Fixture.StartAsync("late");
            var op = await f.Link.SubmitAsync(Button(f.Scope), [Click], new Deadline(180));
            var expired = await op.Completion;
            Check(expired.Result.Steps[0] is { Dispatch: Dispatch.Unknown, Error: Failure.Deadline });
            var next = await f.StartWorkAsync(Delay(850));
            Check((await next.Completion).Result.Steps[0] is
                { Dispatch: Dispatch.NotSent, Status: StepStatus.Completed });
            Check((await f.Link.HealthAsync()).Active == 0);
        });
    }

    private static void CheckPayload(ReadOnlySpan<byte> bytes)
    {
        Check(bytes.Length == 2 * 1024 * 1024 + 17);
        for (int i = 0; i < bytes.Length; i++) Check(bytes[i] == i % 251);
    }
}
