using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Driver;

namespace CuaMux.CoreTests;

internal static class DriverCases
{
    private static void Check(bool ok)
    {
        if(!ok) throw new InvalidOperationException("Driver boundary mismatch");
    }

    internal static async Task Run()
    {
        using var system=new TestWindows();
        var tools=new Tools();
        var capabilities=DriverCapabilities.Describe(tools,system);
        Check(capabilities is {BackgroundClick:Support.PermissionRequired, SetValue:Support.Unsupported, Capture:Support.Unknown});
        Check(DriverCapabilities.FailureFor(capabilities.BackgroundClick)==Failure.PermissionRequired &&
              DriverCapabilities.FailureFor(capabilities.SetValue)==Failure.Unsupported &&
              DriverCapabilities.FailureFor(capabilities.Capture)==Failure.CapabilityUnknown &&
              DriverCapabilities.FailureFor(Support.Supported)==null);
        Console.WriteLine("PASS tool absence, unknown platform support and denied access are distinct");

        var desktop=new TestDesktop();
        var catalog=new WindowCatalog(tools,system,desktop,false);
        var id=(await catalog.ListAsync(default)).Single().Info.Id;
        void Denied(Failure expected)
        {
            try { catalog.Check(id); }
            catch(DriverError e) when(e.Failure==expected) { return; }
            throw new InvalidOperationException("Unexpectedly accepted a target");
        }
        Denied(Failure.DesktopLocked);
        desktop.Unlocked=true;
        system.Level=Privilege.Elevated;
        Denied(Failure.PermissionRequired);
        system.Level=Privilege.Standard;
        Check((await catalog.ListAsync(default)).Single().Info.Id==id);
        var target=catalog.Check(id);
        system.Generation++;
        Denied(Failure.TargetChanged);
        Check((await catalog.ListAsync(default)).Single().Info.Id!=id);
        Denied(Failure.TargetChanged);
        Console.WriteLine("PASS locked desktop, privilege change and recycled native window handle");

        var capture=CaptureSource.Decode(JsonNode.Parse("""
            {"content":[{"type":"image","data":"AQID"}],"structuredContent":{"screenshot_width":800,"frame_scale":1}}
            """)!.AsObject());
        Check(capture.Encoded is [1,2,3] && capture.NativePixels(800,600) && !capture.NativePixels(400,300));
        var input=new ClientStep(ActionKind.Click,X:107,Y:53,Space:"window");
        var call=Actions.Map(target,input,null,null,new(7,3,800,600));
        Check(call.Name=="click" && (int)call.Args["x"]==100 && (int)call.Args["y"]==50);
        var frame=new FrameInfo("frame",400,300,new(0,0,800,600),target.Info.Bounds,96,new(7,3,800,600));
        try
        {
            Actions.Point(target.Info with {Dpi=120},input with {Frame="frame"},frame);
            throw new InvalidOperationException("Stale frame accepted");
        }
        catch(DriverError e) when(e.Failure==Failure.StaleReference) { }
        Console.WriteLine("PASS capture metadata, platform insets and stale DPI without native image libraries");
    }

    private sealed class Tools : IDriver
    {
        public bool Supports(string name)=>name!="set_value";
        public Task<JsonObject> InvokeAsync(string name,object parameters,CancellationToken token)
        {
            Check(name=="list_windows");
            return Task.FromResult(JsonNode.Parse("""
                {"structuredContent":{"windows":[{"pid":9,"window_id":41,"app_name":"demo"}]}}
                """)!.AsObject());
        }
    }

    private sealed record TestId(int Generation) : Identity(41,9)
    {
        public override string Match=>"instance-"+Generation;
    }

    private sealed class TestWindows : IWindowSystem
    {
        public int Generation;
        public Privilege Level=Privilege.Standard;
        public Support SupportFor(ActionKind kind)=>kind==ActionKind.Click?Support.PermissionRequired:Support.Unknown;
        public Target Inspect(long driverId,int pid,string app,string id)
        {
            Check(driverId==41 && pid==9 && app=="demo");
            return new(new TestId(Generation),new(id,"Example",pid,app,Level,new(-900,10,814,608),96,"normal",false));
        }
        public void Dispose() { }
        public void Forget(long id)=>throw new NotSupportedException();
        public bool Post(long id,ClientStep step)=>throw new NotSupportedException();
        public bool Hit(long id,ScreenPoint point)=>throw new NotSupportedException();
        public bool MovePointer(ScreenPoint point)=>throw new NotSupportedException();
        public bool At(ScreenPoint point)=>throw new NotSupportedException();
        public Bounds InputArea(long id,Bounds outer)=>throw new NotSupportedException();
        public (FrameInfo Frame,byte[] Data) Render(CaptureSource source,WindowInfo window,ClientStep step,long id)
            =>throw new NotSupportedException();
    }
}
