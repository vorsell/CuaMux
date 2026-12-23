using CuaMux.Contracts;

namespace CuaMux.Manager;

// Keep the capture's own deadline: the binding may have moved on to another
// frame by the time the last step finishes. A mapping does not confer input rights.
internal sealed record CapturedImage(int Index, FrameInfo? Frame, Attachment Meta,
    ReadOnlyMemory<byte> Data, int Offset, long ExpiresAt, bool InvalidatedDuringCapture)
{
    public CaptureReceipt Describe(string? currentFrame, long now, bool exhausted)
    {
        var mapping=Frame==null ? null : FrameGeometry.ToWindow(Frame);
        string? reason=Frame==null ? "NO_FRAME" :
            mapping==null ? "UNMAPPED_IMAGE_BOUNDS" :
            InvalidatedDuringCapture ? "FRAME_INVALIDATED_DURING_CAPTURE" :
            exhausted ? "GRANT_EXHAUSTED" :
            ExpiresAt<=now ? "FRAME_EXPIRED" :
            currentFrame==null ? "FRAME_INVALIDATED" :
            currentFrame!=Frame.Id ? "FRAME_REPLACED" : null;
        return new(Index,Offset,Meta.ByteLength,Meta.MediaType,Frame,reason==null,reason,mapping);
    }
}

internal sealed record CaptureReceipt(int Step,int Offset,int ByteLength,string MediaType,
    FrameInfo? Frame,bool Actionable,string? ActionableReason,FrameMapping? FrameToWindow);
