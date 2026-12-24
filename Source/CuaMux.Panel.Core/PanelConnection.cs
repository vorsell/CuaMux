using System.Collections.Concurrent;
using CuaMux.Contracts;

namespace CuaMux.Panel.Core;

// One connection per panel lifetime. Hosts marshal callbacks to their own UI thread.
// A closed connection is terminal. Never retry a command on its replacement.
public interface IPanelConnection : IDisposable
{
    Task Listen(Action<PanelState> update, Action ended);
    Task<string> Command(PanelCommand command);
}

// Shared receipt matching and terminal disconnect. Each host verifies the transport,
// peer and generation before returning any state to this instance.
public abstract class PanelConnection : IPanelConnection
{
    private readonly CancellationTokenSource stop=new();
    private readonly ConcurrentDictionary<string,TaskCompletionSource<string>> pending=new();
    private int listening,closed;

    protected abstract Task SendAsync(RpcRequest request,CancellationToken token);
    protected abstract Task<PanelState> ReceiveStateAsync(CancellationToken token);
    protected abstract Task<RpcResponse> ReceiveReplyAsync(CancellationToken token);

    public async Task<string> Command(PanelCommand cmd)
    {
        if(stop.IsCancellationRequested) return "DISCONNECTED";
        string id=Protocol.NewId();
        var completed=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id]=completed;
        try
        {
            await SendAsync(Wire.Request(id,"panel.action",cmd),stop.Token);
            return await completed.Task.WaitAsync(TimeSpan.FromMinutes(3),stop.Token);
        }
        catch(Exception) { return "DISCONNECTED"; }
        finally { pending.TryRemove(id,out _); }
    }

    public async Task Listen(Action<PanelState> update,Action ended)
    {
        if(Interlocked.Exchange(ref listening,1)!=0) throw new InvalidOperationException("Already listening.");
        async Task Frames()
        {
            while(true)
            {
                var state=await ReceiveStateAsync(stop.Token);
                stop.Token.ThrowIfCancellationRequested();
                update(state);
            }
        }
        async Task Replies()
        {
            while(true)
            {
                var reply=await ReceiveReplyAsync(stop.Token);
                if(pending.TryGetValue(reply.Id,out var completion))
                    completion.TrySetResult(reply.Read<PanelReceipt>().Code);
            }
        }
        try { await await Task.WhenAny(Frames(),Replies()); }
        catch(Exception) { /* A broken peer is terminal. The Manager owns bounded restarts. */ }
        finally { Close(); ended(); }
    }
    private void Close()
    {
        if(Interlocked.Exchange(ref closed,1)==0) stop.Cancel();
    }

    public void Dispose()
    {
        Close();
        stop.Dispose();
        GC.SuppressFinalize(this);
    }
}

// Use the version displayed when the user opened the dialog. The Manager rechecks it.
public static class PanelDecisions
{
    public static PanelCommand Deny(PanelTicket ticket) => new(PanelAction.Deny,ticket.Id,ticket.Version);

    public static PanelCommand Approve(PanelTicket ticket,int seconds,int operations,IEnumerable<Ability> selected)
    {
        var allowed=selected.ToHashSet();
        return new(PanelAction.Approve,ticket.Id,ticket.Version,Seconds:seconds,
            Operations:ticket.Operations>0?operations:null,
            Abilities:ticket.Abilities.Length==0?null:ticket.Abilities.Where(allowed.Contains).ToArray());
    }

    public static string Feedback(string code, Func<string,string> text) =>
        code=="OK"?text("done"):text("failed")+"  ·  "+code;
}
