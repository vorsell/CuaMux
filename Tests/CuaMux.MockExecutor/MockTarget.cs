using CuaMux.Contracts;
using CuaMux.Transport;

internal sealed class MockTarget(string mode)
{
    private int clicks;

    public async Task<Reply> ExecuteAsync(ExecutionGate.Work work)
    {
        var request = work.Request;
        var steps = new List<StepResult>();
        byte[] bytes = [];
        Attachment? attachment = null;
        bool failed = false;
        for (int i = 0; i < request.Steps.Length; i++)
        {
            if (failed)
            {
                steps.Add(new(i, StepStatus.Failed, Dispatch.NotSent, Cleanup.NotRequired, Failure.Skipped));
                continue;
            }

            var step = request.Steps[i];
            bool click = step.Action == StepKind.Click;
            bool valid = (request.Target.WindowId == "window" || mode == "manager" && request.Target.WindowId == "second") && (!click ||
                request.Target is { SnapshotId: "snap", ElementId: "button" });

            if (step.Action == StepKind.Wait)
            {
                try { await Task.Delay(step.DelayMs!.Value, work.Token); }
                catch (OperationCanceledException) when (work.Token.IsCancellationRequested) { }
            }

            int count = 0;
            var error = work.TryDispatch(i, valid, () => { if (click) count = Interlocked.Increment(ref clicks); });
            if (error.HasValue)
            {
                var status = error switch
                {
                    Failure.Deadline => StepStatus.Timeout,
                    Failure.Cancelled or Failure.Stopped => StepStatus.Cancelled,
                    _ => StepStatus.Failed
                };
                steps.Add(new(i, status, Dispatch.NotSent, Cleanup.NotRequired, error));
                failed = true;
                continue;
            }

            if (click && count == 1)
            {
                if (mode == "signal") Console.WriteLine("CLICKED");
                if (mode == "crash") Environment.Exit(42);
                if (mode == "late") await Task.Delay(650);
            }
            if (step.Action == StepKind.Capture)
            {
                bytes = new byte[2 * 1024 * 1024 + 17];
                for (int n = 0; n < bytes.Length; n++) bytes[n] = (byte)(n % 251);
                attachment = new(Protocol.NewId(), "application/octet-stream", bytes.Length);
            }
            steps.Add(new(i, StepStatus.Completed, click ? Dispatch.Sent : Dispatch.NotSent, Cleanup.NotRequired));
        }
        return new(new(request.Scope, request.StopEpoch, steps.ToArray(), attachment), bytes);
    }
}
