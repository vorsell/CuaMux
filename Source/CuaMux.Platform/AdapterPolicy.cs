using CuaMux.Contracts;

namespace CuaMux.Platform;

// Shared preflight for this adapter generation. Valid protocol messages can request
// combinations which cannot be delivered yet. Actual tool availability is negotiated separately.
public static class AdapterPolicy
{
    extension(ClientStep step)
    {
        public bool Unsupported =>
            step.Action is ActionKind.ScrollControl or ActionKind.KeyDown or ActionKind.KeyUp
                or ActionKind.MouseDown or ActionKind.MouseUp
            || step.Action==ActionKind.MovePointer && !step.Foreground
            || step.Action==ActionKind.DoubleClick && step.Modifiers!=null
            || step.Action==ActionKind.Click && step.Modifiers!=null &&
                (!step.Foreground || !step.Coordinate || step.Button is not (null or "left") ||
                    step.Modifiers is not ["ctrl"]);
    }
}
