using CuaMux.Contracts;

namespace CuaMux.Driver;

// Driver IDs are local to the executor. The platform owns native identity and reincarnation checks.
internal abstract record Identity(long DriverId, int Pid)
{
    public abstract string? Match { get; }
}
internal sealed record Target(Identity Key, WindowInfo Info);
internal readonly record struct ScreenPoint(int X,int Y);

// Platforms whose native client coordinates match Driver set_window_frame.
internal interface IDriverGeometry { }

internal interface IWindowSystem : IDisposable
{
    Target? Inspect(long driverId, int pid, string app, string id);
    void Forget(long driverId);
    bool Post(long driverId,ClientStep step);
    bool Hit(long driverId,ScreenPoint point);
    bool MovePointer(ScreenPoint point);
    bool At(ScreenPoint point);
    Bounds InputArea(long driverId,Bounds outer);
    (FrameInfo Frame,byte[] Data) Render(CaptureSource source,WindowInfo window,ClientStep step,long driverId);
    Support SupportFor(ActionKind kind);
}
