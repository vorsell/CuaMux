using System.Diagnostics;
using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Transport;
namespace CuaMux.Manager;

// Only a local operator can configure aliases. There is no command line, script or path on the wire.
internal sealed record ApplicationLaunch(string File,string[]? Arguments=null)
{
    public static ApplicationLaunch Read(string root,string alias)
    {
        var file=Path.Combine(root,"Config","Applications.local.json");
        if(!System.IO.File.Exists(file)) throw new ProtocolException("APPLICATION_NOT_CONFIGURED");
        using var stream=System.IO.File.OpenRead(file);
        Protocol.Require(stream.Length<=65536,"INVALID_APPLICATION");
        try
        {
            var map=JsonSerializer.Deserialize<Dictionary<string,ApplicationLaunch>>(stream,
                new JsonSerializerOptions { PropertyNamingPolicy=JsonNamingPolicy.CamelCase,
                    UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow });
            if(map==null || !map.TryGetValue(alias,out var app) || app==null)
                throw new ProtocolException("APPLICATION_NOT_CONFIGURED");
            string path=app.File;
            Protocol.Require(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
                !path.StartsWith(@"\\") && !path.StartsWith("//") && Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase) &&
                !path.Any(char.IsControl) && System.IO.File.Exists(path) &&
                (app.Arguments==null || app.Arguments.Length<=32 && app.Arguments.All(a=>a!=null && !a.Any(char.IsControl))),
                "INVALID_APPLICATION");
            return app with {File=Path.GetFullPath(path)};
        }
        catch(JsonException) {throw new ProtocolException("INVALID_APPLICATION");}
    }

    internal Process Start()
    {
        var info=new ProcessStartInfo(File){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(File)!};
        foreach(var arg in Arguments??[]) info.ArgumentList.Add(arg);
        return Process.Start(info)??throw new ProtocolException("LAUNCH_FAILED");
    }
}

public sealed partial class Coordinator
{
    private bool launchingApplication;
    private void CheckLaunch(Caller c)
    {
        Require(c.Actor,Rights.Runtime);
        Protocol.Require(!worker.Simulated && settingsStore!=null,"UNSUPPORTED");
        Protocol.Require(!closing && !queue.Locked && !queue.Stopped && !launchingApplication && !queue.Paused && !queue.Busy,"BUSY");
    }

    private async Task<Packet> LaunchAsync(Caller c,ClientCommand q,int epoch,string? generation,
        Deadline deadline,CancellationToken token)
    {
        var app=ApplicationLaunch.Read(settingsStore!.Root,q.Target!);
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            CheckLaunch(c);
            Protocol.Require(epoch==queue.Epoch && generation!=null && generation==worker.Generation,"STALE_TARGET");
            journal.Write(new(Now,"Launch","Dispatching",c.Id));
            launchingApplication=true;
        }
        try
        {
            // Process creation may change focus. Keep normal work out until the PID has a window.
            // Process.Start runs outside sync so an emergency can still fence later dispatches.
            using var process=app.Start();
            try
            {
                var query=new ClientCommand(CommandKind.WaitWindow,ProcessId:process.Id,Title:q.Title,IntervalMs:q.IntervalMs);
                var result=await WaitWindowAsync(query,epoch,generation,deadline,token,process);
                lock(sync) Require(c.Actor,Rights.Runtime);
                return result;
            }
            catch(Exception e) when(e is ProtocolException or OperationCanceledException or IOException)
            {
                return new(new ClientReply(false,e is ProtocolException ? e.Message : "LAUNCH_NOT_VERIFIED",
                    Wire.Value(new {started=true,pid=process.Id})));
            }
        }
        finally { lock(sync) launchingApplication=false; }
    }
}
