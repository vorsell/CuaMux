using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using CuaMux.Contracts;
using CuaMux.Platform.Linux;

[assembly:SupportedOSPlatform("linux")]
namespace CuaMux.Driver;

public static class LinuxDriver
{
    private const string Digest="76921C740796035FE4E383A3B5E915256EF3A7806ACE1754F7E78549EB9B08E7";
    public static DriverSession Open(string file)=>new(file,path=>
    {
        X11Desktop.RequireLab();
        Protocol.Require(RuntimeInformation.ProcessArchitecture==Architecture.X64,"DRIVER_ARCH");
        Protocol.Require(Path.IsPathFullyQualified(path) && File.Exists(path),"DRIVER_MISSING");
        using var input=File.OpenRead(path);
        Protocol.Require(Convert.ToHexString(SHA256.HashData(input))==Digest,"DRIVER_HASH");
        // Load the verified descriptor, even if the pathname is replaced.
        return NativeLibrary.Load($"/proc/self/fd/{input.SafeFileHandle.DangerousGetHandle()}");
    });
    public static DesktopAdapter CreateAdapter(DriverSession session,X11Desktop desktop)
        =>new(session,desktop,new XWindows(),false);
}

internal sealed record XIdentity(long Xid,int Owner,long Started,string Lifetime):Identity(Xid,Owner)
{
    public override string Match=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{Xid}/{Owner}/{Started}/{Lifetime}")));
}

internal sealed class XWindows : IWindowSystem,IDriverGeometry
{
    private readonly XDisplay display=XDisplay.Open();
    private readonly Dictionary<uint,string> lifetimes=[];
    private void Drain()
    {
        while(XDisplay.cm_destroyed(display) is uint id && id!=0) lifetimes.Remove(id);
    }
    public Target? Inspect(long driverId,int pid,string app,string id)
    {
        if(driverId is <=0 or >uint.MaxValue || !X11Desktop.Owned(pid)) return null;
        var xid=(uint)driverId;
        var bytes=new byte[4096];
        Drain();
        if(XDisplay.cm_read(display,xid,out var g,bytes,bytes.Length)==0 || pid!=g.Pid ||
            g.Width<=0 || g.Height<=0) return null;
        long started;
        try
        {
            using var process=Process.GetProcessById(pid);
            started=process.StartTime.ToUniversalTime().Ticks;
        }
        catch(Exception ex) when(ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {return null;}
        Drain();
        if(!lifetimes.TryGetValue(xid,out var serial)) lifetimes.Add(xid,serial=Protocol.NewId());
        var name=Encoding.UTF8.GetString(bytes,0,Array.IndexOf(bytes,(byte)0));
        var bounds=new Bounds(g.X,g.Y,g.Width,g.Height);
        var state=g.Hidden!=0?"minimized":g.Maximized!=0?"maximized":"normal";
        // X11 Driver exposes the client drawable, excluding the window-manager frame.
        return new(new XIdentity(xid,pid,started,serial),new(id,name,pid,app,Privilege.Standard,bounds,96,state,
            g.Focused!=0,g.Inside!=0,new(0,0,g.Width,g.Height),g.Hidden==0));
    }
    public void Forget(long driverId)=>lifetimes.Remove((uint)driverId);
    public bool Post(long driverId,ClientStep step)=>XDisplay.cm_post(display,(uint)driverId,step.Action switch
    {
        ActionKind.Minimize=>1,ActionKind.Restore=>2,ActionKind.Maximize=>3,ActionKind.Close=>4,_=>0
    })!=0;
    public bool Hit(long driverId,ScreenPoint point)=>XDisplay.cm_hit(display,(uint)driverId,point.X,point.Y)!=0;
    public bool MovePointer(ScreenPoint point)=>XDisplay.cm_pointer(display,1,point.X,point.Y)!=0;
    public bool At(ScreenPoint point)=>XDisplay.cm_pointer(display,0,point.X,point.Y)!=0;
    public Bounds InputArea(long driverId,Bounds outer)=>new(0,0,outer.Width,outer.Height);
    public (FrameInfo Frame,byte[] Data) Render(CaptureSource source,WindowInfo window,ClientStep step,long driverId)
        =>Pixbuf.Render(source,window,step);
    public Support SupportFor(ActionKind kind)=>kind switch
    {
        ActionKind.MouseDown or ActionKind.MouseUp or ActionKind.KeyDown or ActionKind.KeyUp or ActionKind.ScrollControl
            =>Support.Unsupported,
        _=>Support.Supported
    };
    public void Dispose()=>display.Dispose();
}
