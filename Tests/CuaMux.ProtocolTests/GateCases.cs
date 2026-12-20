using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private static Scope SampleScope => new("manager-1", "worker-2");
    private static Capabilities Features => new(Support.Supported, Support.PermissionRequired,
        Support.Supported, Support.Unknown, Support.Unsupported);
    private static TargetRef Button(Scope scope) => new("window", scope.Generation, "snap", "button");
    private static Step Click => new(StepKind.Click);
    private static Step Delay(int ms) => new(StepKind.Wait, ms);
    private static Step Capture => new(StepKind.Capture);
    private static Execute SampleExecute() => new(SampleScope, 0, Button(SampleScope), [Click], 5000,
        new Deadline(5000).ExpiresAtMs);

    private static void GateCases()
    {
        Test("broker hotkey fences work locally before round trip and rejects delayed resume",()=>
        {
            var gate=new ExecutionGate(SampleScope,Features);
            using var work=gate.Admit("1",SampleExecute());
            gate.Latch();
            Check(work.Token.IsCancellationRequested);
            Check(gate.Apply(new(SampleScope,0,ControlKind.Resume)).State==ControlState.Stopped);
            Check(work.TryDispatch(0,true,()=>throw new Exception())==Failure.Stopped);
            Check(gate.Apply(new(SampleScope,1,ControlKind.Stop)).State==ControlState.Stopped);
            gate.Latch();
            Check(gate.Apply(new(SampleScope,1,ControlKind.Resume)).State==ControlState.Stopped);
            Check(gate.Apply(new(SampleScope,2,ControlKind.Stop)).State==ControlState.Stopped);
            Check(gate.Apply(new(SampleScope,2,ControlKind.Resume)).State==ControlState.Running);
            return Task.CompletedTask;
        });

        Test("early cancel, repeated cancel and replayed request cannot fire", () =>
        {
            var gate = new ExecutionGate(SampleScope, Features);
            var cancel = new Control(SampleScope, 0, ControlKind.Cancel, "1");
            Check(gate.Apply(cancel).State == ControlState.Accepted);
            Check(gate.Apply(cancel).State == ControlState.Accepted);
            int clicks = 0;
            using (var work = gate.Admit("1", SampleExecute()))
                Check(work.TryDispatch(0, true, () => clicks++) == Failure.Cancelled);
            Check(gate.Apply(cancel).State == ControlState.Finished && clicks == 0);
            Throws<ProtocolException>(() => gate.Admit("1", SampleExecute()), "REPLAY");
            Throws<ProtocolException>(() => gate.Admit("02", SampleExecute()));
            return Task.CompletedTask;
        });

        Test("stop epoch fences delayed work even after an explicit resume", () =>
        {
            var gate = new ExecutionGate(SampleScope, Features);
            using var current = gate.Admit("1", SampleExecute());
            var stop = new Control(SampleScope, 1, ControlKind.Stop);
            Check(gate.Apply(stop).State == ControlState.Stopped);
            Check(gate.Apply(stop).State == ControlState.Stopped);
            Check(gate.Apply(new(SampleScope, 0, ControlKind.Resume)).State == ControlState.Stale);
            Check(gate.Apply(new(SampleScope, 1, ControlKind.Resume)).State == ControlState.Running);
            using var late = gate.Admit("2", SampleExecute());
            int clicks = 0;
            Check(current.TryDispatch(0, true, () => clicks++) == Failure.Stopped);
            Check(late.TryDispatch(0, true, () => clicks++) == Failure.Stopped);
            using var fresh = gate.Admit("3", SampleExecute() with { StopEpoch = 1 });
            Check(fresh.TryDispatch(0, true, () => clicks++) == null && clicks == 1);
            return Task.CompletedTask;
        });

        Test("a step can be handed off at most once, even on a duplicate call", () =>
        {
            var gate = new ExecutionGate(SampleScope, Features);
            using var job = gate.Admit("1", SampleExecute() with { Steps = [Click, Click] });
            int count = 0;
            Throws<ProtocolException>(() => job.TryDispatch(1, true, () => count++), "STEP_ORDER");
            Check(job.TryDispatch(0, true, () => count++) == null);
            Throws<ProtocolException>(() => job.TryDispatch(0, true, () => count++), "STEP_ORDER");
            Check(job.TryDispatch(1, true, () => count++) == null && count == 2);
            return Task.CompletedTask;
        });

        Test("wrong generation and expired receiver deadline", () =>
        {
            var gate = new ExecutionGate(SampleScope, Features);
            var other = SampleScope with { Generation = "old" };
            Throws<ProtocolException>(() => gate.Apply(new(other, 0, ControlKind.Stop)), "STALE_GENERATION");
            Throws<ProtocolException>(() => gate.Admit("1", SampleExecute() with { Target = Button(other) }), "STALE_TARGET");
            using var expired = gate.Admit("1", SampleExecute() with { ExpiresAtMs = 1 });
            Check(expired.TryDispatch(0, true, () => throw new Exception()) == Failure.Deadline);
            return Task.CompletedTask;
        });

        Test("unsupported, unknown and permission-required capabilities reject dispatch", () =>
        {
            foreach (var state in new[] { Support.Unknown, Support.Unsupported, Support.PermissionRequired })
            {
                var gate = new ExecutionGate(SampleScope, Features with { BackgroundClick = state });
                using var work = gate.Admit("1", SampleExecute());
                var error = work.TryDispatch(0, true, () => throw new Exception());
                Check(error == state switch
                {
                    Support.Unknown => Failure.CapabilityUnknown,
                    Support.Unsupported => Failure.Unsupported,
                    _ => Failure.PermissionRequired
                });
            }
            return Task.CompletedTask;
        });
    }
}
