using CuaMux.Platform;
using CuaMux.Platform.Windows;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Broker;

// This pipe carries no execution commands. The child checks the installation's own settings
// before arming. The independent monitor survives retirement of the inner executor.
internal sealed class StopRelay(Scope scope,MessageStream signals,ExecutionGate gate,
    CancellationTokenSource lifetime) : IDisposable
{
    private WindowsStopListener? listener;
    private EmergencyStopSettings? current;
    private readonly object sync=new();
    private readonly CancellationTokenSource end=new();
    private volatile bool closing;

    internal async Task OpenAsync(EmergencyStopSettings config)
    {
        var arm=await signals.ReceiveAsync<ArmStop>(lifetime.Token);
        Protocol.Require(arm.Scope==scope && arm.Request==null,"WRONG_PEER");
        if(arm.Settings!=null)
        {
            Protocol.Require(config.Enabled && config.FollowElevation && arm.Settings==config,"BROKER_CONFIG");
            current=config;
            listener=new(config,press=>_ = FireAsync(press));
            await signals.SendAsync(new StopSignal(scope,listener.Ready,listener.Error),lifetime.Token);
            if(!listener.Ready) ClearListener();
        }
        _=WatchAsync();
    }

    private void ClearListener()
    {
        listener?.Dispose();
        listener=null;
        current=null;
    }

    private async Task UpdateAsync(ArmStop command)
    {
        Protocol.Require(command.Scope==scope,"WRONG_PEER");
        Protocol.CheckId(command.Request);
        var next=command.Settings;
        if(next!=null)
        {
            Protocol.Require(next is {Enabled:true,FollowElevation:true,Hotkey.Length:>0 and <=64},"BROKER_CONFIG");
            StopKey.Parse(next.Hotkey);
        }
        if(!await WindowsStopListener.ReleasedAsync(current,next))
        {
            await signals.SendAsync(new StopSignal(scope,listener?.Ready==true,"HOTKEY_HELD",
                Receipt:command.Request),end.Token);
            return;
        }
        lock(sync)
        {
            if(closing) return;
            ClearListener();
            if(next!=null)
            {
                current=next;
                listener=new(next,press=>_ = FireAsync(press));
            }
        }
        // The manager may still be committing the switch when the first coverage
        // update arrives. Include the foreground observation in the receipt itself.
        bool ready=listener?.Ready==true;
        var result=new StopSignal(scope,ready,listener?.Error,null,ready?WindowsDesktop.Instance.ForegroundPid():0,
            ready?WindowsDesktop.Instance.ForegroundPrivilege():Privilege.Unknown,command.Request);
        if(!result.Ready) lock(sync) ClearListener();
        await signals.SendAsync(result,end.Token);
    }

    private async Task FireAsync(StopPress press)
    {
        if(closing) return;
        gate.Latch();
        try { await signals.SendAsync(new StopSignal(scope,true,null,press),end.Token); }
        catch(Exception) { FailClosed(); }
    }

    private async Task WatchAsync()
    {
        try
        {
            int previous=-1;
            // Keep exactly one reader, including when the broker currently has no hook.
            var receive=signals.ReceiveAsync<ArmStop>(end.Token).AsTask();
            while(!closing)
            {
                if(listener==null || receive.IsCompleted)
                {
                    await UpdateAsync(await receive);
                    if(closing) break;
                    previous=-1;
                    receive=signals.ReceiveAsync<ArmStop>(end.Token).AsTask();
                    continue;
                }
                int pid=WindowsDesktop.Instance.ForegroundPid();
                if(previous!=pid || !listener.Ready)
                {
                    previous=pid;
                    var info=new StopSignal(scope,listener.Ready,listener.Error,null,pid,WindowsDesktop.Instance.ForegroundPrivilege());
                    if(!info.Ready) lock(sync) ClearListener();
                    await signals.SendAsync(info,end.Token);
                }
                await Task.WhenAny(receive,Task.Delay(250,end.Token));
            }
        }
        catch(Exception) { FailClosed(); }
    }

    private void FailClosed()
    {
        if(closing) return;
        gate.Abort();
        try { lifetime.Cancel(); } catch(ObjectDisposedException) { }
    }

    public void Dispose()
    {
        lock(sync) {closing=true; ClearListener();}
        end.Cancel();
        end.Dispose();
    }
}
