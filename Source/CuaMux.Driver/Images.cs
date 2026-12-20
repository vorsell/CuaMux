using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal static class Images
{
    public static (FrameInfo Frame,byte[] Data) Read(JsonObject raw,WindowInfo window,ClientStep step)
    {
        var content=raw["content"] as JsonArray;
        var image=content?.OfType<JsonObject>().FirstOrDefault(x=>x["type"]?.ToString()=="image");
        if(image?["data"]?.ToString() is not { Length:>0 } encoded) throw new DriverError(Failure.InvalidReply);
        using var stream=new MemoryStream(Convert.FromBase64String(encoded));
        using var bitmap=new Bitmap(stream);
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
        pixels.Save(output,ImageFormat.Png);
        if(output.Length>Protocol.MaxAttachment) throw new DriverError(Failure.AttachmentLimit);
        return (new(Protocol.NewId(),width,height,source,window.Bounds,window.Dpi), output.ToArray());
    }
}
