namespace CuaMux.Contracts;

public enum StepKind { Click, Wait, Capture, ListWindows, Desktop, Authorize, Revoke, Retire }
public enum StepStatus { Completed, Failed, Cancelled, Timeout, Unknown }
public enum Dispatch { NotSent, Sent, Unknown }
public enum Cleanup { NotRequired, Released, Unconfirmed }
public enum Effect { Verified, Unverified }
public enum Evidence { ValueReadback, WindowState, TargetEvent }
public enum ScreenshotContextReason
{
    WindowNeverRead, NoScreenshot, WindowResized, CaptureFailed, OtherSession, AmbiguousWindow, Unspecified
}
public enum Failure
{
    Cancelled, Deadline, Stopped, TargetChanged, Unsupported, PermissionRequired,
    CapabilityUnknown, Disconnected, Skipped, Busy, InvalidReply, ExecutionFailed,
    StaleReference, FocusRequired, BackgroundUnavailable, OutsideFrame, AttachmentLimit, AccessDenied, DesktopLocked, PointerRequired,
    ScreenshotContextMissing
}

public sealed record TargetRef(string WindowId, string Generation,
    string? SnapshotId = null, string? ElementId = null) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(WindowId);
        Protocol.CheckId(Generation);
        Protocol.Require((SnapshotId == null) == (ElementId == null));
        if (SnapshotId is null) return;
        Protocol.CheckId(SnapshotId);
        Protocol.CheckId(ElementId);
    }
}

public sealed record Step(StepKind Action, int? DelayMs = null, ClientStep? Operation = null, string? Grant = null, Permit? Permit = null) : IBody
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Writes => Action == StepKind.Click || Operation?.Writes == true;

    public void Validate()
    {
        Protocol.Require(Action == StepKind.Wait ? DelayMs is > 0 and <= Protocol.MaxTimeoutMs : DelayMs is null);
        Protocol.Require((Action == StepKind.Desktop) == (Operation != null));
        if (Grant != null) Protocol.CheckId(Grant);
        Protocol.Require((Action==StepKind.Authorize)==(Permit!=null));
        Protocol.Require(Action==StepKind.Desktop || (Action is StepKind.Authorize or StepKind.Revoke)==(Grant!=null));
        Permit?.Validate();
        Operation?.Validate();
    }
}

// TickCount64 is a local, boot-relative clock. The wire also carries a residual budget.
public sealed record Execute(Scope Scope, int StopEpoch, TargetRef Target, Step[] Steps,
    int RemainingMs, long ExpiresAtMs) : IBody
{
    public void Validate()
    {
        Scope.Validate();
        Target.Validate();
        Protocol.Require(Target.Generation == Scope.Generation, "STALE_TARGET");
        Protocol.Require(StopEpoch >= 0 && RemainingMs is > 0 and <= Protocol.MaxTimeoutMs
            && ExpiresAtMs is > 0 and <= 9_007_199_254_740_991);
        Protocol.Require(Steps.Length is > 0 and <= Protocol.MaxSteps && Steps.All(s => s != null));
        foreach (var step in Steps)
        {
            step.Validate();
            if (step.Action == StepKind.Click) Protocol.Require(Target.ElementId != null);
        }
        if (Steps.Any(s => s.Action is StepKind.Desktop or StepKind.ListWindows or StepKind.Authorize or StepKind.Revoke or StepKind.Retire))
            Protocol.Require(Steps.Length == 1 && Target.ElementId == null);
        // A packet has at most one contiguous attachment.
        Protocol.Require(Steps.Count(s => s.Action == StepKind.Capture) <= 1);
    }
}

public sealed record StepResult(int Index, StepStatus Status, Dispatch Dispatch,
    Cleanup Cleanup, Failure? Error = null, Effect? Effect = null, Evidence? Evidence = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool ReadSubmitted = false, ScreenshotContextReason? ScreenshotReason = null) : IBody
{
    public void Validate()
    {
        Protocol.Require(Index is >= 0 and < Protocol.MaxSteps);
        Protocol.Require((Status == StepStatus.Completed) == (Error is null));
        Protocol.Require((Effect == Contracts.Effect.Verified) == (Evidence != null));
        Protocol.Require(Effect is null || Dispatch == Dispatch.Sent);
        Protocol.Require((Dispatch == Dispatch.Unknown) == (Status == StepStatus.Unknown));
        Protocol.Require((Error == Failure.ScreenshotContextMissing) == ScreenshotReason.HasValue);
        if (ScreenshotReason.HasValue)
            Protocol.Require(Status == StepStatus.Failed && Dispatch == Dispatch.NotSent && Cleanup == Cleanup.NotRequired);
        if (Status == StepStatus.Completed) Protocol.Require(Cleanup != Cleanup.Unconfirmed);
    }
}

public sealed record Attachment(string AttachmentId, string MediaType, int ByteLength) : IBody
{
    public void Validate()
    {
        Protocol.CheckId(AttachmentId);
        Protocol.Require(MediaType is "application/octet-stream" or "image/png" or "image/jpeg" or "application/json");
        Protocol.Require(ByteLength is > 0 and <= Protocol.MaxAttachment, "ATTACHMENT_LIMIT");
    }
}

public sealed record ExecutionResult(Scope Scope, int StopEpoch, StepResult[] Steps,
    Attachment? Attachment = null, FrameInfo? Frame = null, WindowInfo? Observed = null) : IBody
{
    public void Validate()
    {
        Scope.Validate();
        Protocol.Require(StopEpoch >= 0 && Steps.Length is > 0 and <= Protocol.MaxSteps);
        for (int i = 0; i < Steps.Length; i++)
        {
            Protocol.Require(Steps[i]?.Index == i);
            Steps[i].Validate();
        }
        Attachment?.Validate();
    }

    public void Match(Execute request)
    {
        Validate();
        Protocol.Require(Scope == request.Scope && StopEpoch == request.StopEpoch &&
            Steps.Length == request.Steps.Length, "MISMATCHED_REPLY");
        bool capture = false;
        for (int i = 0; i < Steps.Length; i++)
        {
            var action = request.Steps[i].Action;
            var step = Steps[i];
            var operation = request.Steps[i].Operation;
            if (step.Status == StepStatus.Completed && (action is StepKind.Capture or StepKind.ListWindows ||
                operation?.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe)) capture = true;
            if (request.Steps[i].Writes && step.Status == StepStatus.Completed)
                Protocol.Require(step.Dispatch == Dispatch.Sent);
            if (step.ReadSubmitted) Protocol.Require(operation?.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe ||
                operation?.ConditionalWait == true);
            if (!request.Steps[i].Writes) Protocol.Require(step.Dispatch == Dispatch.NotSent);
            if (Frame != null) Protocol.Require(operation?.Action == ActionKind.Capture && capture);
            if (Observed != null) Protocol.Require(Observed.Id == request.Target.WindowId);
        }
        Protocol.Require(capture == (Attachment != null), "MISMATCHED_ATTACHMENT");
    }

    public static ExecutionResult Interrupted(Execute request, Failure failure, bool uncertain,
        ScreenshotContextReason? screenshotReason = null)
    {
        var steps = request.Steps.Select((step, i) =>
        {
            bool unknown = uncertain && step.Writes;
            var status = failure switch
            {
                Failure.Deadline => StepStatus.Timeout,
                Failure.Cancelled or Failure.Stopped => StepStatus.Cancelled,
                _ => StepStatus.Failed
            };
            return new StepResult(i, unknown ? StepStatus.Unknown : status,
                unknown ? Dispatch.Unknown : Dispatch.NotSent,
                unknown ? Cleanup.Unconfirmed : Cleanup.NotRequired, failure,ReadSubmitted:uncertain &&
                (step.Operation?.Action is ActionKind.Tree or ActionKind.Capture or ActionKind.Probe || step.Operation?.ConditionalWait==true),
                ScreenshotReason:screenshotReason);
        }).ToArray();
        return new(request.Scope, request.StopEpoch, steps);
    }
}
