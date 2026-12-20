using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Transport;
using CuaMux.Driver;

if (!Console.IsInputRedirected) return 2;
var privilege=LocalPipes.CurrentPrivilege();
var elevated=privilege==Privilege.Elevated;
Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(12));
try
{
    var token=lifetime.Token;
    var fields=(await Console.In.ReadLineAsync(token))?.Split(' ');
    if(fields is not [var name,var parent,var instance,var generation,var mode] || mode!=(elevated?"elevated":"desktop") ||
        !int.TryParse(parent,out var pid)) return 2;
    var dll=await Console.In.ReadLineAsync(token) ?? "";
    string parentName=elevated?"CuaMux.Broker":"CuaMux.Client";
    var host=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../..",parentName,
        new DirectoryInfo(AppContext.BaseDirectory).Name,parentName+".exe"));
    using var process=Process.GetProcessById(pid);
    if(!string.Equals(process.MainModule?.FileName,host,StringComparison.OrdinalIgnoreCase) ||
        process.SessionId!=Process.GetCurrentProcess().SessionId) return 3;
    using var channels=await LocalPipes.ConnectAsync(name,pid,token);
    await using var session=new DriverSession(dll);
    using var adapter=new DesktopAdapter(session);
    var features=new Capabilities(Support.Supported,Support.Supported,Support.Supported,Support.Unsupported,Support.Unsupported);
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
