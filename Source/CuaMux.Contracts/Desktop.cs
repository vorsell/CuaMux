using System.Text.Json;

namespace CuaMux.Contracts;

// All positions are physical pixels. An image point is local to its own (possibly cropped) frame.
public sealed record Bounds(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
}
public sealed record WindowInfo(string Id, string Title, int Pid, string App, Privilege Privilege,
    Bounds Bounds, int Dpi, string State, bool Focused, bool PointerInside = false, Bounds? Client=null, bool? OnScreen=null);
// Internal catalog only. The public window list omits the cross-process matching key.
public sealed record CatalogEntry(WindowInfo Info, string? Match);
public sealed record FrameInfo(string Id, int Width, int Height, Bounds Source, Bounds Window, int Dpi, Bounds? ImageBounds=null)
{
    public (int X, int Y) Map(int x, int y)
    {
        Protocol.Require(x >= 0 && y >= 0 && x < Width && y < Height, "OUTSIDE_FRAME");
        // Map the center of the displayed pixel, not the upper-left edge of its source area.
        static int Center(int position,int source,int displayed) =>
            (int)(((2L*position+1)*source)/(2L*displayed));
        var source=FrameGeometry.WindowSource(this) ?? throw new ProtocolException("OUTSIDE_FRAME");
        return (source.X+Center(x,source.Width,Width),source.Y+Center(y,source.Height,Height));
    }
}
public sealed record AxNode(string Id, string Role, string Name, string? Value = null, bool Enabled = false,
    bool Actionable = false, int Depth = 0, string? Parent = null, Bounds? Screen = null, Bounds? Window = null,
    string[]? States = null, bool Protected = false, bool NameMissing = false,
    bool NameTruncated = false, bool ValueTruncated = false, bool UpstreamTruncated = false,
    int? NameLength = null, int? ValueLength = null, Bounds? Screenshot = null,
    string? AutomationId = null, string[]? Actions = null)
{
    // These are optional UI metadata, never authority to invoke a control.
    public const int MaxActions = 32;
    public static bool ValidAutomationId(string? id) =>
        id is {Length: > 0 and <= 512} && !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl);
    public static bool ValidAction(string? action) =>
        action is {Length: > 0 and <= 64} && action.All(c=>char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');
}
public sealed record AxTree(string Id, AxNode[] Nodes, bool? Complete = null);
public sealed record AxSummary(string State, string Coverage, int Count, bool? Complete = null);
public enum ProbeMode { Async, Sync, Off }

public static class DesktopPayload
{
    public static byte[] Encode<T>(T value)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(Wire.Value(value));
        Protocol.Require(bytes.Length <= Protocol.MaxAttachment, "ATTACHMENT_LIMIT");
        return bytes;
    }

    public static T Decode<T>(ReadOnlyMemory<byte> bytes) where T : class
    {
        Protocol.Require(bytes.Length is > 0 and <= Protocol.MaxAttachment, "INVALID_SIZE");
        return Wire.DecodePayload<T>(bytes.Span);
    }
}
