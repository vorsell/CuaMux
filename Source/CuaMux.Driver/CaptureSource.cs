using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

// Interpret the tool response before handing encoded pixels to the platform codec.
internal sealed record CaptureSource(byte[] Encoded,JsonObject? Metadata)
{
    internal static CaptureSource Decode(JsonObject raw)
    {
        var content=raw["content"] as JsonArray;
        var image=content?.OfType<JsonObject>().FirstOrDefault(x=>x["type"]?.ToString()=="image");
        if(image?["data"]?.ToString() is not { Length:>0 } encoded) throw new DriverError(Failure.InvalidReply);
        return new(Convert.FromBase64String(encoded),raw["structuredContent"] as JsonObject);
    }

    public bool NativePixels(int width,int height)
    {
        var meta=Metadata;
        if(meta==null) return true;
        bool Matches(string name,int expected) => meta[name] is not {} value ||
            value is JsonValue number && number.TryGetValue<int>(out var actual) && actual==expected;
        return Matches("screenshot_width",width) && Matches("screenshot_height",height) &&
            Matches("screenshot_original_width",width) && Matches("screenshot_original_height",height) &&
            (meta["frame_scale"] is not {} scale || scale is JsonValue n &&
                (n.TryGetValue<double>(out var d) && d==1 || n.TryGetValue<int>(out var i) && i==1)) &&
            (meta["screenshot_frame_valid"] is not {} valid || valid is JsonValue v && v.TryGetValue<bool>(out var ok) && ok);
    }
}
