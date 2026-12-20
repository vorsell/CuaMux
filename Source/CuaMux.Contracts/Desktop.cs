using System.Text.Json;

namespace CuaMux.Contracts;

// All positions are physical pixels. An image point is local to its own (possibly cropped) frame.
public sealed record Bounds(int X, int Y, int Width, int Height)
{
    public bool Contains(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;
}
public sealed record WindowInfo(string Id, string Title, int Pid, string App, Privilege Privilege,
    Bounds Bounds, int Dpi, string State, bool Focused);
// Internal catalog only. The public window list omits the cross-process matching key.
public sealed record CatalogEntry(WindowInfo Info, string? Match);
public sealed record FrameInfo(string Id, int Width, int Height, Bounds Source, Bounds Window, int Dpi)
{
    public (int X, int Y) Map(int x, int y)
    {
        Protocol.Require(x >= 0 && y >= 0 && x < Width && y < Height, "OUTSIDE_FRAME");
        return (Source.X + (int)((long)x * Source.Width / Width),
            Source.Y + (int)((long)y * Source.Height / Height));
    }
}
public sealed record AxNode(string Id, string Role, string Name, string? Value = null, bool Enabled = false,
    bool Actionable = false, int Depth = 0, string? Parent = null, Bounds? Screen = null, Bounds? Window = null);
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
