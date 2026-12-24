using CuaMux.Contracts;
using System.Runtime.InteropServices;

namespace CuaMux.Driver;

// GetWindowRect includes the invisible sizing margin. Driver pixels usually start at the DWM frame.
// Return an offset relative to the window. The original crop is still relative to the bitmap.
internal static class CaptureBounds
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd,int attribute,out Rect r,int size);
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Rect r);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd,ref Point point);

    internal static Bounds? Match(Bounds window,Bounds visible,int width,int height,int dpi)
    {
        // A capture can omit the visible one-DIP frame on all four sides, including on Electron.
        int trim=visible.Width-width;
        if(trim<0 || trim!=visible.Height-height || trim%2!=0 || trim>2*Math.Max(1,(dpi+95)/96))
            return null;
        int x=visible.X-window.X+trim/2,y=visible.Y-window.Y+trim/2;
        return x>=0 && y>=0 && x+width<=window.Width && y+height<=window.Height ?
            new(x,y,width,height) : null;
    }
    // Driver 0.76.8 maps every window pixel through capture::window_capture_origin,
    // even without get_window_state. Derive that origin without taking a screenshot.
    internal static Bounds DriverArea(Bounds window,Bounds? visible)
    {
        var outer=new Bounds(0,0,window.Width,window.Height);
        if(visible is not { Width:>2, Height:>2 }) return outer;
        long left=(long)visible.X-window.X+1, top=(long)visible.Y-window.Y+1;
        int width=visible.Width-2,height=visible.Height-2;
        return left>=0 && top>=0 && left+width<=window.Width && top+height<=window.Height ?
            new((int)left,(int)top,width,height) : outer;
    }

    internal static Bounds InputArea(nint hwnd,Bounds window)
    {
        Bounds? visible=null;
        if(hwnd!=0 && DwmGetWindowAttribute(hwnd,9,out var r,Marshal.SizeOf<Rect>())==0)
            visible=new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top);
        return DriverArea(window,visible);
    }

    internal static Bounds? Resolve(nint handle,Bounds window,int width,int height,int dpi)
    {
        if(handle==0 || width==window.Width && height==window.Height) return null;
        const int extendedFrameBounds=9;
        if(DwmGetWindowAttribute(handle,extendedFrameBounds,out var r,Marshal.SizeOf<Rect>())==0 &&
            Match(window,new(r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top),width,height,dpi) is {} area)
            return area;
        // A native frame may omit the painted edge as well. In that case check both client corners.
        var origin=Point.Empty;
        if(GetClientRect(handle,out var client) && ClientToScreen(handle,ref origin) &&
            client.Right==width && client.Bottom<=height && client.Bottom>0)
        {
            int x=origin.X-window.X, y=origin.Y-window.Y+client.Bottom-height;
            if(x>=0 && y>=0 && x+width<=window.Width && y+height<=window.Height)
                return new(x,y,width,height);
        }
        // A bitmap alone cannot tell us which edge was clipped. Keep it readable, disallow targeting.
        return new(0,0,0,0);
    }
}
