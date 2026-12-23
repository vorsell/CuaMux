using System.Runtime.InteropServices;
using CuaMux.Contracts;

namespace CuaMux.Driver;

// Sample the actual cursor at capture time. Never draw a pointer over a covered window.
internal static class CursorOverlay
{
    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo { public int Size,Flags; public nint Handle; public Point Point; }
    [DllImport("user32.dll")] private static extern bool GetCursorInfo(ref CursorInfo info);
    public static void Draw(Bitmap bitmap,WindowInfo window,Bounds? area)
    {
        var info=new CursorInfo{Size=Marshal.SizeOf<CursorInfo>()};
        if(!window.PointerInside || !GetCursorInfo(ref info) || info.Flags!=1 || info.Handle==0) return;
        int x=info.Point.X-window.Bounds.X,y=info.Point.Y-window.Bounds.Y;
        if(!window.Bounds.Contains(x,y)) return;
        using var cursor=new Cursor(info.Handle);
        var hot=cursor.HotSpot;
        using var g=Graphics.FromImage(bitmap);
        cursor.Draw(g,new Rectangle(new Point(x-hot.X-(area?.X??0),y-hot.Y-(area?.Y??0)),cursor.Size));
    }
}
