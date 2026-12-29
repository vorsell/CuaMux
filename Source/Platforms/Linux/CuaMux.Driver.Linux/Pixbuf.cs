using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Driver;

// GdkPixbuf's image-only API needs no GUI thread, display initialization or temporary files.
internal static class Pixbuf
{
    private const string Lib="libgdk_pixbuf-2.0.so.0";
    [DllImport(Lib)] private static extern nint gdk_pixbuf_loader_new();
    [DllImport(Lib)] private static extern nint gdk_pixbuf_new(int colorspace,int alpha,int bits,int width,int height);
    [DllImport(Lib)] private static extern void gdk_pixbuf_fill(nint dest,uint color);
    [DllImport(Lib)] private static extern void gdk_pixbuf_composite(nint src,nint dest,int x,int y,int width,
        int height,double offsetX,double offsetY,double scaleX,double scaleY,int interpolation,int alpha);
    [DllImport(Lib)] private static extern int gdk_pixbuf_loader_write(nint loader,byte[] input,nuint length,nint error);
    [DllImport(Lib)] private static extern int gdk_pixbuf_loader_close(nint loader,nint error);
    [DllImport(Lib)] private static extern nint gdk_pixbuf_loader_get_pixbuf(nint loader);
    [DllImport(Lib)] private static extern int gdk_pixbuf_get_width(nint image);
    [DllImport(Lib)] private static extern int gdk_pixbuf_get_height(nint image);
    [DllImport(Lib)] private static extern nint gdk_pixbuf_new_subpixbuf(nint image,int x,int y,int width,int height);
    [DllImport(Lib)] private static extern nint gdk_pixbuf_scale_simple(nint image,int width,int height,int interpolation);
    [DllImport(Lib)] private static extern int gdk_pixbuf_save_to_bufferv(nint image,out nint data,out nuint length,
        string format,string?[] keys,string?[] values,nint error);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_unref(nint obj);
    [DllImport("libglib-2.0.so.0")] private static extern void g_free(nint ptr);
    public static (FrameInfo,byte[]) Render(CaptureSource image,WindowInfo window,ClientStep op)
    {
        if(op.Cursor==true) throw new DriverError(Failure.Unsupported);
        nint loader=gdk_pixbuf_loader_new(),crop=0,resized=0,data=0;
        if(loader==0) throw new DriverError(Failure.ExecutionFailed);
        try
        {
            int wrote=gdk_pixbuf_loader_write(loader,image.Encoded,(nuint)image.Encoded.Length,0);
            if(gdk_pixbuf_loader_close(loader,0)==0 || wrote==0) throw new DriverError(Failure.InvalidReply);
            var original=gdk_pixbuf_loader_get_pixbuf(loader);
            if(original==0) throw new DriverError(Failure.InvalidReply);
            int width=gdk_pixbuf_get_width(original),height=gdk_pixbuf_get_height(original);
            var r=op.Region??[0,0,width,height];
            if(r[0]>width-r[2] || r[1]>height-r[3]) throw new DriverError(Failure.OutsideFrame);
            var region=new Bounds(r[0],r[1],r[2],r[3]);
            double factor=Math.Min(1.0,(double)(op.MaxDimension??8192)/Math.Max(r[2],r[3]));
            int w=Math.Max(1,(int)Math.Round(factor*r[2])),h=Math.Max(1,(int)Math.Round(factor*r[3]));
            crop=gdk_pixbuf_new_subpixbuf(original,r[0],r[1],r[2],r[3]);
            if(crop==0) throw new DriverError(Failure.InvalidReply);
            bool jpeg=op.Format=="jpeg";
            if(jpeg)
            {
                // Glycin's JPEG encoder rejects RGBA input. Flatten onto an opaque RGB drawable.
                resized=gdk_pixbuf_new(0,0,8,w,h);
                if(resized==0) throw new DriverError(Failure.ExecutionFailed);
                gdk_pixbuf_fill(resized,0x000000ff);
                gdk_pixbuf_composite(crop,resized,0,0,w,h,0,0,(double)w/r[2],(double)h/r[3],2,255);
            }
            else if(factor<1) resized=gdk_pixbuf_scale_simple(crop,w,h,2);
            if(factor<1 && resized==0 || gdk_pixbuf_save_to_bufferv(resized!=0?resized:crop,out data,out var size,
                jpeg?"jpeg":"png",jpeg?["quality",null]:[null],jpeg?[(op.Quality??85).ToString(),null]:[null],0)==0)
                throw new DriverError(Failure.ExecutionFailed);
            if(size>Protocol.MaxAttachment) throw new DriverError(Failure.AttachmentLimit);
            var output=new byte[(int)size];
            Marshal.Copy(data,output,0,output.Length);
            bool mapped=image.NativePixels(width,height) && width==window.Bounds.Width && height==window.Bounds.Height;
            return (new(Protocol.NewId(),w,h,region,window.Bounds,window.Dpi,mapped?null:new(0,0,0,0)),output);
        }
        finally
        {
            if(data!=0) g_free(data);
            if(resized!=0) g_object_unref(resized);
            if(crop!=0) g_object_unref(crop);
            g_object_unref(loader);
        }
    }
}
