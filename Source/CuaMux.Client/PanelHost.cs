using System.Diagnostics;
using CuaMux.Contracts;
using CuaMux.Manager;
using CuaMux.Transport;

namespace CuaMux.Client;

// The panel never connects to the public endpoint. Both private pipes bind this exact
// child PID. The manager keeps the process handle until the previous instance exits.
internal sealed class PanelHost(Coordinator state,string instance)
{
    private static readonly string Image=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../CuaMux.Panel",new DirectoryInfo(AppContext.BaseDirectory).Name,"CuaMux.Panel.exe"));

    public async Task RunAsync(CancellationToken token)
    {
        while(!token.IsCancellationRequested && !state.Exiting.IsCompleted)
        {
            var plan=state.PanelPlan();
            if(!plan.Wanted) { await Task.WhenAny(plan.Changed,state.Exiting).WaitAsync(token);continue; }
            string? failure=null;
            try { await ServeAsync(plan.Generation,token); }
            catch(OperationCanceledException) when(token.IsCancellationRequested) { return; }
            catch(Exception ex)
            {
                var current=state.PanelPlan();
                if(current.Generation==plan.Generation && current.Wanted)
                    failure=ex is ProtocolException {Message:"PANEL_MISSING"}?"PANEL_MISSING":"PANEL_DISCONNECTED";
            }
            finally { state.DetachPanel(plan.Generation,failure); }
            if(failure!=null) await Task.Delay(450,token);
        }
    }

    private async Task ServeAsync(int version,CancellationToken token)
    {
        Protocol.Require(File.Exists(Image),"PANEL_MISSING");
        var scope=new Scope(instance,Protocol.NewId());
        using var pipes=new LocalPipes();
        using var end=CancellationTokenSource.CreateLinkedTokenSource(token);
        end.CancelAfter(TimeSpan.FromSeconds(12));
        using var child=Process.Start(new ProcessStartInfo(Image,"--panel")
        {
            WorkingDirectory=Path.GetDirectoryName(Image)!,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true
        })??throw new ProtocolException("PANEL_FAILED");
        try
        {
            await child.StandardInput.WriteLineAsync($"{pipes.Name} {Environment.ProcessId} {scope.InstanceId} {scope.Generation}");
            child.StandardInput.Close();
            var accepted=pipes.AcceptAsync(child.Id,end.Token);
            var died=child.WaitForExitAsync(end.Token);
            if(await Task.WhenAny(accepted,died)==died) throw new ProtocolException("PANEL_FAILED");
            using var pair=await accepted;
            var request=await pair.Data.ReceiveAsync<RpcRequest>(end.Token);
            var hello=(Hello)request.Bind(ChannelKind.Panel,true);
            var reply=new Welcome(ChannelKind.Panel,hello.Negotiate(ChannelKind.Panel,null),scope,Privilege.Standard,
                new(Support.Unsupported,Support.Unsupported,Support.Unsupported,Support.Unsupported,Support.Unsupported));
            await pair.Data.SendAsync(Wire.Success(request.Id,reply),end.Token);
            end.CancelAfter(Timeout.InfiniteTimeSpan);
            state.AttachPanel(version,child.Id);
            var input=ReadAsync(pair.Data,version,child.Id,end.Token);
            var output=PushAsync(pair.Control,scope,version,end.Token);
            try
            {
                var first=await Task.WhenAny(input,output,died);
                await first;
                if(first!=output) throw new ProtocolException("PANEL_DISCONNECTED");
            }
            finally
            {
                await end.CancelAsync();
                pair.Dispose();
                try { await Task.WhenAll(input,output); } catch(Exception) { }
            }
        }
        finally
        {
            pipes.Dispose();
            await end.CancelAsync();
            // Loss of the authenticated connection closes the form even when a dialog is open.
            // Never start a second trusted UI while this child is alive.
            await child.WaitForExitAsync(token);
        }
    }

    private async Task PushAsync(MessageStream pipe,Scope scope,int version,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            var plan=state.PanelPlan();
            if(!plan.Wanted || plan.Generation!=version) return;
            var content=DesktopPayload.Encode(state.ReadPanel());
            var frame=new PanelFrame(scope,new(Protocol.NewId(),"application/json",content.Length));
            await pipe.SendAsync(frame,token,content);
            if(plan.Visible)
            {
                try { await plan.Changed.WaitAsync(TimeSpan.FromSeconds(1),token); }
                catch(TimeoutException) { }
            }
            else await plan.Changed.WaitAsync(token);
        }
    }

    private async Task ReadAsync(MessageStream pipe,int version,int pid,CancellationToken token)
    {
        var replies=new List<Task>();
        async Task Respond(string id,PanelCommand action)
        {
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var receipt=await state.PanelActionAsync(version,pid,action,deadline.Token);
            await pipe.SendAsync(Wire.Success(id,receipt),token);
        }
        while(true)
        {
            var rpc=await pipe.ReceiveAsync<RpcRequest>(token);
            var action=(PanelCommand)rpc.Bind(ChannelKind.Panel);
            replies.RemoveAll(t=>t.IsCompletedSuccessfully);
            Protocol.Require(replies.Count<32,"BUSY");
            // UAC and wake-up must not obstruct emergency control or cancellation.
            replies.Add(Respond(rpc.Id,action));
        }
    }
}
