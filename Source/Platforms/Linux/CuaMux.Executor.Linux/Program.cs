using CuaMux.Platform.Linux;
using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Transport;
using CuaMux.Driver;

[assembly:System.Runtime.Versioning.SupportedOSPlatform("linux")]

if (!Console.IsInputRedirected) return 2;
var privilege=UnixChannels.CurrentPrivilege();
using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(12));
try
{
    var token=lifetime.Token;
    var fields=(await Console.In.ReadLineAsync(token))?.Split(' ');
    if(fields is not [var name,var parent,var instance,var generation,var mode] || mode!="desktop" ||
        !int.TryParse(parent,out var pid)) return 2;
    var dll=await Console.In.ReadLineAsync(token) ?? "";
    using var process=Process.GetProcessById(pid);
    using var channels=await UnixChannels.ConnectAsync(name,pid,token);
    using var desktop=new X11Desktop(manager:false);
    await using var session=LinuxDriver.Open(dll);
    using var adapter=LinuxDriver.CreateAdapter(session,desktop);
    var features=adapter.Capabilities;
    lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
    var running=ExecutorHost.RunAsync(channels,new(instance,generation),privilege,features,adapter.ExecuteAsync,token);
    if(await Task.WhenAny(running,process.WaitForExitAsync(token))!=running)
    {
        await lifetime.CancelAsync();
        if(await Task.WhenAny(running,Task.Delay(3000))!=running) Environment.Exit(4);
    }
    await running;
    return 0;
}
catch(ProtocolException e)
{
    return e.Message switch
    {
        "DRIVER_MISSING"=>10,"DRIVER_ARCH"=>11,"DRIVER_HASH"=>12,"DRIVER_SYMBOL"=>13,
        "DRIVER_ABI"=>14,"DRIVER_TOOLS"=>15,_=>16
    };
}
catch(BadImageFormatException) { return 11; }
catch(DllNotFoundException) { return 17; }
catch(EndOfStreamException) { return 0; }
catch(Exception) { return 18; }
