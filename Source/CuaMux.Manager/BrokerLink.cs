using System.ComponentModel;
using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public interface IBroker : IAsyncDisposable
{
    string? Generation { get; }
    Task StartAsync(CancellationToken token);
    Task<Reply> SendAsync(string generation,string window,Step step,Deadline budget,CancellationToken token);
    Task HaltAsync(bool resume);
    Task CloseAsync();
}

// UAC runs outside the coordinator lock. An abandoned launch loses its pipe, even if UAC is accepted late.
public sealed class BrokerLink(string instance,BrokerStartup startup,StopListeners? listeners=null) : IBroker
{
    private readonly SemaphoreSlim gate=new(1,1);
    private volatile ExecutorConnection? link;
    private Process? process;
    private Scope? listening;
    private Task? monitoring;
    private ChannelPair? signals;
    private volatile TaskCompletionSource<StopSignal>? response;
    private volatile bool disconnecting;
    private Task<Process?>? prompt;
    private static readonly string Image=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../CuaMux.Broker",new DirectoryInfo(AppContext.BaseDirectory).Name,"CuaMux.Broker.exe"));
    public string? Generation=>link is {Disconnected.IsCompleted:false} live?live.Peer.Scope.Generation:null;

    public async Task StartAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            if(Generation!=null) return;
            await DisconnectAsync();
            Protocol.Require(LocalPipes.CurrentPrivilege()==Privilege.Standard,"STANDARD_PROCESS_REQUIRED");
            Protocol.Require(File.Exists(Image),"BROKER_MISSING");
            Protocol.Require(prompt==null || prompt.IsCompleted,"UAC_PENDING");
            var pipes=new LocalPipes(withSignals:true);
            var scope=new Scope(instance,Protocol.NewId());
            var start=new ProcessStartInfo(Image)
            {
                UseShellExecute=true, Verb="runas", WindowStyle=ProcessWindowStyle.Hidden,
                WorkingDirectory=Path.GetDirectoryName(Image)!
            };
            foreach(var arg in new[]{pipes.Name,Environment.ProcessId.ToString(),instance,scope.Generation})
                start.ArgumentList.Add(arg);
            try
            {
                token.ThrowIfCancellationRequested();
                prompt=Task.Run(()=>Process.Start(start));
                try { process=await prompt.WaitAsync(token) ?? throw new ProtocolException("BROKER_FAILED"); }
                catch(OperationCanceledException)
                {
                    _=prompt.ContinueWith(t=>{ if(t.IsCompletedSuccessfully)t.Result?.Dispose(); else _=t.Exception; },
                        TaskScheduler.Default);
                    throw;
                }
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                var accept=pipes.AcceptAsync(process.Id,timeout.Token);
                var exit=process.WaitForExitAsync(timeout.Token);
                if(await Task.WhenAny(accept,exit)==exit)
                {
                    await exit;
                    throw new ProtocolException(process.ExitCode switch
                    {
                        12=>"BROKER_BUILD_MISMATCH",13=>"BROKER_PEER",14=>"BROKER_CONFIG",_=>"BROKER_FAILED"
                    });
                }
                var pair=await accept;
                disconnecting=false;
                listening=scope;
                // The installation and driver stay fixed. Use the last committed hotkey
                // even when the listener was changed before the broker was launched.
                var profile=startup with { EmergencyStop=listeners?.Current??startup.EmergencyStop };
                await pair.Signals!.SendAsync(new BrokerProfile(scope,profile),timeout.Token);
                var arm=listeners?.Handoff(scope)??new ArmStop(scope,null);
                await pair.Signals!.SendAsync(arm,timeout.Token);
                if(arm.Settings!=null)
                {
                    var initial=await pair.Signals.ReceiveAsync<StopSignal>(timeout.Token);
                    Protocol.Require(initial.Scope==scope && initial.Receipt==null,"WRONG_PEER");
                    if(initial.Press is null) Protocol.Require(arm.Matches(initial),"WRONG_PEER");
                    listeners!.Signal(initial);
                    Protocol.Require(initial.Press==null,"STOPPED");
                }
                signals=pair;
                monitoring=MonitorAsync(pair,scope);
                link=await ExecutorConnection.ConnectAsync(pair,scope,Privilege.Elevated,timeout.Token);
            }
            catch(Exception ex)
            {
                pipes.Dispose();
                await DisconnectAsync();
                if(ex is Win32Exception {NativeErrorCode:1223}) throw new ProtocolException("UAC_CANCELLED");
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async Task<Reply> SendAsync(string generation,string window,Step step,Deadline budget,CancellationToken token)
    {
        var live=link;
        if(live==null || live.Peer.Scope.Generation!=generation) throw new ProtocolException("BROKER_OFFLINE");
        var submitted=await live.SubmitAsync(new(window,generation),[step],budget,token);
        return await submitted.Completion;
    }

    public async Task HaltAsync(bool resume)
    {
        if(link is not {} live) return;
        if(resume) await live.ResumeAsync(); else await live.StopAsync(newBoundary:true);
    }

    internal async Task ChangeStopAsync(EmergencyStopSettings settings)
    {
        await gate.WaitAsync();
        try
        {
            if(listeners==null) throw new ProtocolException("UNAVAILABLE");
            if(listening==null) await listeners.ChangeAsync(settings);
            else
            {
                Protocol.Require(Generation==listening.Generation && signals!=null,"LISTENER_BUSY");
                await listeners.ChangeAsync(settings,listening,ExchangeAsync);
            }
        }
        finally {gate.Release();}
    }

    // Only the monitor reads this pipe. A mismatched or missing acknowledgement
    // means ownership is unknown. Retire this generation before local recovery.
    private async Task<StopSignal> ExchangeAsync(ArmStop request)
    {
        var pending=new TaskCompletionSource<StopSignal>(TaskCreationOptions.RunContinuationsAsynchronously);
        response=pending;
        try
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await signals!.Signals!.SendAsync(request,limit.Token);
            var ack=await pending.Task.WaitAsync(limit.Token);
            Protocol.Require(request.Matches(ack),"WRONG_PEER");
            return ack;
        }
        catch(Exception)
        {
            signals?.Dispose();
            throw new ProtocolException("LISTENER_LOST");
        }
        finally {response=null;}
    }

    private async Task MonitorAsync(ChannelPair pair,Scope scope)
    {
        try
        {
            while(true)
            {
                var evt=await pair.Signals!.ReceiveAsync<StopSignal>(CancellationToken.None);
                Protocol.Require(evt.Scope==scope,"WRONG_PEER");
                if(evt.Receipt!=null)
                {
                    Protocol.Require(evt.Press==null && response?.TrySetResult(evt)==true,"WRONG_PEER");
                    continue;
                }
                listeners?.Signal(evt);
            }
        }
        catch(Exception)
        {
            // Loss of the safety channel retires the complete elevated link, not just the reader.
            response?.TrySetCanceled();
            if(!disconnecting) pair.Dispose();
        }
    }

    private async Task DisconnectAsync()
    {
        var closing=link;
        bool unexpected=closing?.Disconnected.IsCompleted==true;
        disconnecting=true;
        link=null;
        var scope=listening;
        listening=null;
        signals=null;
        if(scope!=null) listeners?.Detaching(scope);
        if(closing!=null) await closing.DisposeAsync();
        if(monitoring!=null) { await monitoring; monitoring=null; }
        var child=process;
        process=null;
        if(child!=null)
        {
            var retired=WaitForExitAsync(child,scope,unexpected);
            try { await retired.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch(TimeoutException) {throw new ProtocolException("BROKER_EXIT_PENDING");}
        }
    }

    private async Task WaitForExitAsync(Process child,Scope? scope,bool unexpected)
    {
        using(child) await child.WaitForExitAsync();
        if(scope!=null) listeners?.Restore(scope,unexpected?"BROKER_EXITED":"BROKER_CLOSED");
    }
    public async Task CloseAsync()
    {
        await gate.WaitAsync();
        try { await DisconnectAsync(); }
        finally { gate.Release(); }
    }
    public async ValueTask DisposeAsync()=>await CloseAsync();
}
