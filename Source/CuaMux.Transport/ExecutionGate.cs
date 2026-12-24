using CuaMux.Contracts;

namespace CuaMux.Transport;

// Shared by the two receive loops, never held while reading or writing the pipes.
public sealed class ExecutionGate(Scope scope, Capabilities capabilities)
{
    private readonly object sync = new();
    private readonly Dictionary<long, Work> active = [];
    private readonly HashSet<long> earlyCancels = [];
    private int epoch;
    private bool stopped,latched;
    private long lastId;

    public Work Admit(string id, Execute request)
    {
        request.Validate();
        Protocol.Require(request.Scope == scope, "STALE_GENERATION");
        long number = Protocol.Sequence(id);
        lock (sync)
        {
            Protocol.Require(number > lastId, "REPLAY");
            Protocol.Require(active.Count < Protocol.MaxInFlight, "BUSY");
            lastId = number;
            var work = new Work(this, number, request);
            active.Add(number, work);
            if (earlyCancels.Remove(number)) work.Cancel();
            earlyCancels.RemoveWhere(n => n < number);
            if (stopped || epoch != request.StopEpoch) work.Cancel();
            return work;
        }
    }

    // A local physical stop must fence the broker before the manager round trip.
    // Only a newer manager Stop can reconcile the latch. An old Resume cannot clear it.
    public void Latch()
    {
        lock(sync)
        {
            stopped=latched=true;
            foreach(var work in active.Values) work.Cancel();
        }
    }

    public Ack Apply(Control command)
    {
        command.Validate();
        Protocol.Require(command.Scope == scope, "STALE_GENERATION");
        lock (sync)
        {
            Ack Reply(ControlState state) => new(scope, epoch, state, active.Count);
            if (command.Action == ControlKind.Stop && command.StopEpoch > epoch)
            {
                epoch = command.StopEpoch;
                latched=false;
                stopped = true;
                earlyCancels.Clear();
                foreach (var work in active.Values) work.Cancel();
            }
            if (command.StopEpoch != epoch) return Reply(ControlState.Stale);

            if (command.Action == ControlKind.Cancel)
            {
                long number = Protocol.Sequence(command.RequestId!);
                if (number <= lastId)
                {
                    if (!active.TryGetValue(number, out var work)) return Reply(ControlState.Finished);
                    work.Cancel();
                }
                else
                {
                    // A control packet can overtake the request on the data pipe.
                    Protocol.Require(earlyCancels.Contains(number) || earlyCancels.Count < Protocol.MaxInFlight, "BUSY");
                    earlyCancels.Add(number);
                }
                return Reply(ControlState.Accepted);
            }
            if (command.Action == ControlKind.Resume && !latched) stopped = false;
            return Reply(stopped ? ControlState.Stopped : ControlState.Running);
        }
    }

    public void Abort()
    {
        lock (sync)
        {
            stopped = true;
            foreach (var work in active.Values) work.Cancel();
        }
    }

    public sealed class Work : IDisposable
    {
        private readonly ExecutionGate gate;
        private readonly long id;
        private readonly long end;
        private int nextStep;
        private readonly CancellationTokenSource cancellation = new();
        public Execute Request { get; }
        public CancellationToken Token => cancellation.Token;

        internal Work(ExecutionGate gate, long id, Execute request)
        {
            this.gate = gate;
            this.id = id;
            Request = request;
            long now = Environment.TickCount64;
            end = Math.Min(now + request.RemainingMs, request.ExpiresAtMs);
            cancellation.CancelAfter((int)Math.Max(0, end - now));
        }

        internal void Cancel() => _ = cancellation.CancelAsync();

        // Only a short, nonblocking handoff belongs under the fence. Never wait for a driver here.
        public Failure? TryDispatch(int index, bool targetValid, Action handoff)
        {
            lock (gate.sync)
            {
                if (gate.stopped || gate.epoch != Request.StopEpoch) return Failure.Stopped;
                if (Environment.TickCount64 >= end) return Failure.Deadline;
                if (!gate.active.ContainsKey(id) || Token.IsCancellationRequested) return Failure.Cancelled;
                Protocol.Require(index == nextStep && index < Request.Steps.Length, "STEP_ORDER");
                if (!targetValid) return Failure.TargetChanged;
                var support = Request.Steps[index].Action switch
                {
                    StepKind.Click => gate.Features.BackgroundClick,
                    StepKind.Capture => gate.Features.Capture,
                    StepKind.Desktop when Request.Steps[index].Operation is {Action:ActionKind.Click,Foreground:false} => gate.Features.BackgroundClick,
                    StepKind.Desktop when Request.Steps[index].Operation is {Action:ActionKind.SetValue} => gate.Features.SetValue,
                    StepKind.Desktop when Request.Steps[index].Operation is {Action:ActionKind.Capture} => gate.Features.Capture,
                    StepKind.Wait or StepKind.ListWindows or StepKind.Desktop or StepKind.Authorize or StepKind.Revoke or StepKind.Retire => Support.Supported,
                    _ => Support.Unknown
                };
                if (support != Support.Supported)
                    return support switch
                    {
                        Support.Unsupported => Failure.Unsupported,
                        Support.PermissionRequired => Failure.PermissionRequired,
                        _ => Failure.CapabilityUnknown
                    };
                nextStep++;
                handoff();
                return null;
            }
        }

        public void Dispose()
        {
            lock (gate.sync)
                if (gate.active.Remove(id)) cancellation.Dispose();
        }
    }

    private Capabilities Features => capabilities;
}
