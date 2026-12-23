using CuaMux.Contracts;
namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    internal bool ReopenPanel {get; private set;}
    private async Task ValidateRestartAsync(CancellationToken token)
    {
        if(reload==null) return;
        try { await Task.Run(()=>reload().Validate(),token); }
        catch(Exception e) when(e is not OperationCanceledException)
        { throw new ProtocolException("INVALID_CONFIG"); }
    }
    private void BeginRestart(int? epoch,bool show)
    {
        Protocol.Require(!closing && !queue.Stopped && epoch==queue.Epoch,"STALE_STOP");
        Protocol.Require(!writingSettings && !queue.Locked && launch==null && waking==0 && !retiring && !queue.Busy,"BUSY");
        ReopenPanel=show;
        RestartRequested=true;
        Shutdown();
    }
    private async Task<Packet> RestartAsync(Caller c,ClientCommand q,CancellationToken token)
    {
        Require(c.Actor,Rights.Runtime);
        int version=c.Actor.Access.Version;
        await ValidateRestartAsync(token);
        lock(sync)
        {
            token.ThrowIfCancellationRequested();
            Require(c.Actor,Rights.Runtime);
            Protocol.Require(c.Actor.Access.Version==version,"ACCESS_CHANGED");
            BeginRestart(q.Epoch,gui.Wanted && gui.Mode==GuiMode.Window);
            return Packet.Ok(new {restarting=true});
        }
    }
}
