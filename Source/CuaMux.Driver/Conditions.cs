using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

// Keep at most one previous sample. A change is relative to the first sample,
// stability requires N consecutive identical samples, including the first.
internal sealed class ImageCondition(ActionKind action, int samples)
{
    private byte[]? previous;
    private int consecutive;

    public bool Observe(byte[] current)
    {
        bool equal = previous != null && previous.AsSpan().SequenceEqual(current);
        if (action == ActionKind.WaitChange && previous != null) return !equal;
        previous = current;
        consecutive = equal ? consecutive + 1 : 1;
        return consecutive >= samples;
    }
}

public sealed partial class DesktopAdapter
{
    internal static void CheckInputConditions(ClientStep step, WindowInfo info)
    {
        if ((step.Foreground || step.WaitForFocus) && !info.Focused)
            throw new DriverError(Failure.FocusRequired);
        if (step.WaitForPointerInside && !info.PointerInside)
            throw new DriverError(Failure.PointerRequired);
    }

    // One gate admission covers this read-only step. Yield the lane between samples so other
    // windows can make progress. Never publish frames or invalidate native trees.
    private async Task WaitForConditionAsync(ClientStep step, Target initial,
        Action<bool> ownership, CancellationToken token)
    {
        var condition = new ImageCondition(step.Action, step.Samples ?? 3);
        var capture = new ClientStep(ActionKind.Capture, Region: step.Region);
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var current = windows.Check(initial.Info.Id);
            if (step.VisualWait)
            {
                if (!Actions.SameView(initial.Info,current.Info) || current.Info.State == "minimized")
                    throw new DriverError(Failure.TargetChanged);
                var call = Actions.Map(current,capture,null,null);
                if (!driver.Supports(call.Name)) throw new DriverError(Failure.Unsupported);
                token.ThrowIfCancellationRequested();
                var raw = await driver.InvokeAsync(call.Name,call.Args,token);
                token.ThrowIfCancellationRequested();
                var data = raw["structuredContent"] as JsonObject ?? throw new DriverError(Failure.InvalidReply);
                if (data["window_id"]?.ToString()!=current.Key.DriverId.ToString() ||
                    data["pid"]?.ToString()!=current.Key.Pid.ToString() ||
                    !Actions.SameView(initial.Info,windows.Check(initial.Info.Id).Info))
                    throw new DriverError(Failure.TargetChanged);
                if (condition.Observe(system.Render(CaptureSource.Decode(raw),current.Info,capture,current.Key.DriverId).Data)) return;
            }
            else
            {
                token.ThrowIfCancellationRequested();
                if (step.Action == ActionKind.WaitFocus ? current.Info.Focused : current.Info.PointerInside) return;
            }
            lane.Release();
            ownership(false);
            await Task.Delay(step.IntervalMs ?? (step.VisualWait ? 250 : 80),token);
            await lane.WaitAsync(token);
            ownership(true);
        }
    }
}
