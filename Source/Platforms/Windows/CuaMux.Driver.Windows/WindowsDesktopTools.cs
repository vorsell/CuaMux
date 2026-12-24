using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed class WindowsDesktopTools : IWindowSystem
{
    private readonly WindowEvents events=new();
    public Target? Inspect(long driverId,int pid,string app,string id) =>
        Windows.Inspect((nint)driverId,pid,app,id,events.Watch((nint)driverId));
    public void Forget(long driverId) => events.Forget((nint)driverId);
    public bool Post(long driverId,ClientStep step) => Windows.Post((nint)driverId,step);
    public bool Hit(long driverId,ScreenPoint point) => Windows.Hit((nint)driverId,new(point.X,point.Y));
    public bool MovePointer(ScreenPoint point) => Windows.MovePointer(new(point.X,point.Y));
    public bool At(ScreenPoint point) => Windows.At(new(point.X,point.Y));
    public Bounds InputArea(long driverId,Bounds outer) => CaptureBounds.InputArea((nint)driverId,outer);
    public (FrameInfo Frame,byte[] Data) Render(CaptureSource source,WindowInfo window,ClientStep step,long driverId) =>
        Images.Read(source,window,step,(nint)driverId);
    public Support SupportFor(ActionKind kind) => kind switch
    {
        ActionKind.KeyDown or ActionKind.KeyUp or ActionKind.MouseDown or ActionKind.MouseUp
            or ActionKind.ScrollControl => Support.Unsupported,
        _ => Support.Supported
    };
    public void Dispose()=>events.Dispose();
}
