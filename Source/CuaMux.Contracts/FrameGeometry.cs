namespace CuaMux.Contracts;

// The offset is relative to the outer window. Each scale is native pixels per returned pixel.
public sealed record FrameMapping(int OffsetX,int OffsetY,double ScaleX,double ScaleY);

// Return physical pixels relative to the outer window. No extra DPI scaling.
public static class FrameGeometry
{
    // Share one origin across client receipts, input and AX projections.
    internal static Bounds? WindowSource(FrameInfo frame)
    {
        var area=frame.ImageBounds ?? new Bounds(0,0,frame.Window.Width,frame.Window.Height);
        var s=frame.Source;
        if(frame.Width<=0 || frame.Height<=0 || area.X<0 || area.Y<0 ||
            area.Width<=0 || area.Height<=0 || area.X>frame.Window.Width-area.Width || area.Y>frame.Window.Height-area.Height ||
            s.X<0 || s.Y<0 || s.Width<=0 || s.Height<=0 || s.X>area.Width-s.Width || s.Y>area.Height-s.Height)
            return null;
        return s with {X=area.X+s.X,Y=area.Y+s.Y};
    }

    public static FrameMapping? ToWindow(FrameInfo frame) => WindowSource(frame) is {} s
        ? new(s.X,s.Y,(double)s.Width/frame.Width,(double)s.Height/frame.Height) : null;

    internal static void Validate(double x,double y,string? space)
    {
        bool Valid(double p) => space=="normalized" ? p is >=0 and <=1 :
            p>= (space=="screen"?-131072:0) && p<=131072 && p==Math.Truncate(p);
        Protocol.Require(Valid(x) && Valid(y),"OUTSIDE_FRAME");
    }

    public static (int X,int Y) Point(FrameInfo frame,double x,double y,string? space)=>
        Resolve(frame.Window,null,frame,x,y,space);

    public static (int X,int Y) Resolve(Bounds w,Bounds? client,FrameInfo? frame,double x,double y,string? space)
    {
        Validate(x,y,space);
        static int Fraction(double p,int length)=>(int)Math.Floor(p*(length-1)+0.5);
        var (px,py)=space switch
        {
            null or "screenshot" when frame!=null=>frame.Map((int)x,(int)y),
            "screen"=>((int)x-w.X,(int)y-w.Y),
            "window"=>((int)x,(int)y),
            "client" when client!=null && client.Contains((int)x,(int)y)=>(client.X+(int)x,client.Y+(int)y),
            "client"=>throw new ProtocolException("OUTSIDE_FRAME"),
            "normalized"=>(Fraction(x,w.Width),Fraction(y,w.Height)),
            _=>throw new ProtocolException("INVALID_SPACE")
        };
        Protocol.Require(w.Contains(px,py) && (frame?.ImageBounds is not {} area ||
            area.Contains(px-area.X,py-area.Y)),"OUTSIDE_FRAME");
        return (px,py);
    }

    // Clip partially visible controls. Round outward to preserve a one-pixel intersection.
    public static Bounds? Project(FrameInfo frame,Bounds? node)
    {
        if(node==null || node.Width<=0 || node.Height<=0 || WindowSource(frame) is not {} s) return null;
        long left=Math.Max(0,(long)node.X-s.X),top=Math.Max(0,(long)node.Y-s.Y);
        long right=Math.Min(s.Width,(long)node.X-s.X+node.Width),bottom=Math.Min(s.Height,(long)node.Y-s.Y+node.Height);
        if(right<=left || bottom<=top) return null;
        int x=(int)(left*frame.Width/s.Width),y=(int)(top*frame.Height/s.Height);
        return new(x,y,(int)((right*frame.Width+s.Width-1)/s.Width)-x,
            (int)((bottom*frame.Height+s.Height-1)/s.Height)-y);
    }
}
