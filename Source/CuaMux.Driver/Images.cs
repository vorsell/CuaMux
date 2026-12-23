using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal static class Images
{
    private static bool NativePixels(JsonObject? meta,int width,int height)
    {
        if(meta==null) return true;
        bool Matches(string name,int expected) => meta[name] is not {} value ||
            value is JsonValue number && number.TryGetValue<int>(out var actual) && actual==expected;
        return Matches("screenshot_width",width) && Matches("screenshot_height",height) &&
            Matches("screenshot_original_width",width) && Matches("screenshot_original_height",height) &&
            (meta["frame_scale"] is not {} scale || scale is JsonValue n &&
                (n.TryGetValue<double>(out var d) && d==1 || n.TryGetValue<int>(out var i) && i==1)) &&
            (meta["screenshot_frame_valid"] is not {} valid || valid is JsonValue v && v.TryGetValue<bool>(out var ok) && ok);
    }

    public static (FrameInfo Frame,byte[] Data) Read(JsonObject raw,WindowInfo window,ClientStep step,nint handle=0)
    {
        var content=raw["content"] as JsonArray;
        var image=content?.OfType<JsonObject>().FirstOrDefault(x=>x["type"]?.ToString()=="image");
        if(image?["data"]?.ToString() is not { Length:>0 } encoded) throw new DriverError(Failure.InvalidReply);
        using var stream=new MemoryStream(Convert.FromBase64String(encoded));
        using var bitmap=new Bitmap(stream);
        // A scaled bitmap can accidentally match a different border. Never guess its origin.
        var meta=raw["structuredContent"] as JsonObject;
        var area=NativePixels(meta,bitmap.Width,bitmap.Height)
            ? CaptureBounds.Resolve(handle,window.Bounds,bitmap.Width,bitmap.Height,window.Dpi)
            : new Bounds(0,0,0,0);
        if(step.Cursor==true && area?.Width!=0) CursorOverlay.Draw(bitmap,window,area);
        var region=step.Region??[0,0,bitmap.Width,bitmap.Height];
        var source=new Bounds(region[0],region[1],region[2],region[3]);
        if (source.Width>bitmap.Width-source.X || source.Height>bitmap.Height-source.Y)
            throw new DriverError(Failure.OutsideFrame);
        double scale=Math.Min(1,(double)(step.MaxDimension??8192)/Math.Max(source.Width,source.Height));
        int width=Math.Max(1,(int)Math.Round(source.Width*scale)), height=Math.Max(1,(int)Math.Round(source.Height*scale));
        using var pixels=new Bitmap(width,height,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(pixels))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(bitmap,new Rectangle(0,0,width,height),source.X,source.Y,source.Width,source.Height,GraphicsUnit.Pixel);
        }
        using var output=new MemoryStream();
        if(step.Format=="jpeg")
        {
            using var options=new EncoderParameters(1);
            options.Param[0]=new EncoderParameter(System.Drawing.Imaging.Encoder.Quality,(long)(step.Quality??85));
            var encoder=ImageCodecInfo.GetImageEncoders().Single(x=>x.FormatID==ImageFormat.Jpeg.Guid);
            pixels.Save(output,encoder,options);
        }
        else pixels.Save(output,ImageFormat.Png);
        if(output.Length>Protocol.MaxAttachment) throw new DriverError(Failure.AttachmentLimit);
        return (new(Protocol.NewId(),width,height,source,window.Bounds,window.Dpi,area), output.ToArray());
    }
}
