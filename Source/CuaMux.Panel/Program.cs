using CuaMux.Platform.Windows;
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
            var path=WindowsProcesses.Image(HostImage.Client);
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

internal sealed class PanelClient(ChannelPair pipes,Scope scope) : CuaMux.Panel.Core.PanelConnection
{
    public async Task OpenAsync(CancellationToken token)
    {
        var hello=Wire.Request(Protocol.NewId(),"hello",new Hello(ChannelKind.Panel,Protocol.ClientVersion));
        await pipes.Data.SendAsync(hello,token);
        var response=await pipes.Data.ReceiveAsync<RpcResponse>(token);
        var welcome=response.Read<Welcome>();
        Protocol.Require(response.Id==hello.Id && welcome.Scope==scope && welcome.Privilege==Privilege.Standard &&
            welcome.Channel==ChannelKind.Panel && welcome.Version==Protocol.ClientVersion,"WRONG_PEER");
    }

    protected override async Task SendAsync(RpcRequest request,CancellationToken token) =>
        await pipes.Data.SendAsync(request,token);

    protected override async Task<RpcResponse> ReceiveReplyAsync(CancellationToken token) =>
        await pipes.Data.ReceiveAsync<RpcResponse>(token);

    protected override async Task<PanelState> ReceiveStateAsync(CancellationToken token)
    {
        var next=await pipes.Control.ReceiveAsync<PanelFrame>(token);
        Protocol.Require(next.Scope==scope,"STALE_PANEL");
        next.Payload.Validate();
        var bytes=await pipes.Control.ReceiveContentAsync(next.Payload,token);
        return DesktopPayload.Decode<PanelState>(bytes);
    }
}
