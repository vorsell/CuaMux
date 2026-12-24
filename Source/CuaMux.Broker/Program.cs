using CuaMux.Platform.Windows;
using System.Diagnostics;
using CuaMux.Broker;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

if(args is not [var pipe,var parent,var instance,var generation] || !int.TryParse(parent,out int pid) ||
   LocalPipes.CurrentPrivilege()!=Privilege.Elevated) return 2;
using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(12));
try
{
    var scope=new Scope(instance,generation);
    scope.Validate();
    using var installation=new Installation();
    using var manager=Process.GetProcessById(pid);
    using var pair=await LocalPipes.ConnectToManagerAsync(pipe,manager,installation.Manager,lifetime.Token);
    var profile=(await pair.Signals!.ReceiveAsync<BrokerProfile>(lifetime.Token)).Verify(scope);
    await using var executor=new WorkerProcess(instance,installation.Executor,profile.Library,WindowsDesktop.Instance,()=>new LocalPipes(),true);
    var relay=new BrokerRelay(executor);
    var features=new Capabilities(Support.Supported,Support.Supported,Support.Supported,Support.Supported,Support.Supported);
    var gate=new ExecutionGate(scope,features);
    using var stop=new StopRelay(scope,pair.Signals!,gate,lifetime);
    await stop.OpenAsync(profile.EmergencyStop);
    lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
    var serving=ExecutorHost.RunAsync(pair,scope,Privilege.Elevated,features,relay.ExecuteAsync,lifetime.Token,gate,executor.HaltAsync);
    if(await Task.WhenAny(serving,manager.WaitForExitAsync(lifetime.Token))!=serving)
    {
        await lifetime.CancelAsync();
        pair.Dispose();
        if(await Task.WhenAny(serving,Task.Delay(3000))!=serving) Environment.Exit(4);
    }
    await serving;
    return 0;
}
catch(EndOfStreamException){return 0;}
catch(ProtocolException e){return e.Message=="BUILD_MISMATCH"?12:e.Message=="WRONG_PEER"?13:14;}
catch(Exception){return 15;}
