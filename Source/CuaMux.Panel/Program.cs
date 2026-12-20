using System.Collections.Concurrent;
using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Panel;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if(args is not ["--panel"] || !Console.IsInputRedirected || LocalPipes.CurrentPrivilege()!=Privilege.Standard)
            return 2;
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            ApplicationConfiguration.Initialize();
            if(Console.ReadLine()?.Split(' ') is not [var name,var id,var instance,var generation] ||
                !int.TryParse(id,out int pid)) return 2;
            using var parent=Process.GetProcessById(pid);
            var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../CuaMux.Client",
                new DirectoryInfo(AppContext.BaseDirectory).Name,"CuaMux.Client.exe"));
            if(parent.HasExited || parent.SessionId!=Process.GetCurrentProcess().SessionId ||
                !string.Equals(parent.MainModule?.FileName,path,StringComparison.OrdinalIgnoreCase)) return 3;
            using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
            using var pipes=LocalPipes.ConnectAsync(name,pid,deadline.Token).GetAwaiter().GetResult();
            using var connection=new PanelClient(pipes,new(instance,generation));
            connection.OpenAsync(deadline.Token).GetAwaiter().GetResult();
            if(parent.HasExited) return 3;
            using var form=new MainWindow(connection);
            form.Start();
            Application.Run();
            return 0;
        }
        catch(Exception){return 4;}
    }
}

internal sealed class PanelClient(ChannelPair pipes,Scope scope) : IDisposable
{
    private readonly CancellationTokenSource stop=new();
    private readonly ConcurrentDictionary<string,TaskCompletionSource<string>> pending=new();
    public async Task OpenAsync(CancellationToken token)
    {
        var hello=Wire.Request(Protocol.NewId(),"hello",new Hello(ChannelKind.Panel,Protocol.ClientVersion));
        await pipes.Data.SendAsync(hello,token);
        var response=await pipes.Data.ReceiveAsync<RpcResponse>(token);
        var welcome=response.Read<Welcome>();
        Protocol.Require(response.Id==hello.Id && welcome.Scope==scope && welcome.Privilege==Privilege.Standard &&
            welcome.Channel==ChannelKind.Panel && welcome.Version==Protocol.ClientVersion,"WRONG_PEER");
    }

    public async Task<string> Command(PanelCommand cmd)
    {
        string id=Protocol.NewId();
        var completed=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id]=completed;
        try
        {
            await pipes.Data.SendAsync(Wire.Request(id,"panel.action",cmd),stop.Token);
            return await completed.Task.WaitAsync(TimeSpan.FromMinutes(3),stop.Token);
        }
        catch(Exception) { return "DISCONNECTED"; }
        finally { pending.TryRemove(id,out _); }
    }

    public async Task Listen(Action<PanelState> update,Action ended)
    {
        async Task Frames()
        {
            while(true)
            {
                var next=await pipes.Control.ReceiveAsync<PanelFrame>(stop.Token);
                Protocol.Require(next.Scope==scope,"STALE_PANEL");
                next.Payload.Validate();
                var bytes=await pipes.Control.ReceiveContentAsync(next.Payload,stop.Token);
                update(DesktopPayload.Decode<PanelState>(bytes));
            }
        }
        async Task Replies()
        {
            while(true)
            {
                var reply=await pipes.Data.ReceiveAsync<RpcResponse>(stop.Token);
                if(pending.TryGetValue(reply.Id,out var completion))
                    completion.TrySetResult(reply.Read<PanelReceipt>().Code);
            }
        }
        try { await await Task.WhenAny(Frames(),Replies()); }
        catch(Exception) { /* A broken peer is terminal. The Manager owns bounded restarts. */ }
        finally { stop.Cancel(); ended(); }
    }
    public void Dispose(){stop.Cancel();stop.Dispose();}
}
