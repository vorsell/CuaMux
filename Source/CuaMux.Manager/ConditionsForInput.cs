using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    // Called under sync so the trusted panel is excluded consistently.
    private Window[] MatchWindows(IReadOnlyList<Window> windows, ClientCommand q) =>
        windows.Where(w => (gui.Pid == null || w.Details?.Pid != gui.Pid) &&
            (q.ProcessId == null || w.Details?.Pid == q.ProcessId) &&
            (q.WindowId == null || w.Id == q.WindowId) &&
            (q.Title == null || w.Title == q.Title) &&
            (q.Target == null || w.Id == q.Target || w.Title.Contains(q.Target,StringComparison.OrdinalIgnoreCase) ||
             w.Details?.App.Equals(q.Target,StringComparison.OrdinalIgnoreCase)==true)).ToArray();

    private async Task<Packet> WaitWindowAsync(ClientCommand q,int epoch,string? generation,
        Deadline deadline,CancellationToken token,System.Diagnostics.Process? launched=null,Binding? bound=null)
    {
        while (true)
        {
            var list = await worker.ListAsync(deadline,token);
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                Protocol.Require(!closing && !queue.Locked && !queue.Stopped && epoch==queue.Epoch,"STOPPED");
                Protocol.Require(generation!=null && generation==worker.Generation,"STALE_TARGET");
                if(launched!=null)
                {
                    Protocol.Require(!queue.Paused,"PAUSED");
                    Protocol.Require(!launched.HasExited,"LAUNCHER_EXITED");
                }
                if(bound!=null) Protocol.Require(registry.Live(bound,Now) && bound.Generation==generation,"STALE_TARGET");
                var matches = MatchWindows(list,bound==null?q:q with {WindowId=bound.Window});
                Protocol.Require(matches.Length<=1,"AMBIGUOUS_WINDOW");
                if (matches.Length==1 && (q.AllowMinimized==true || !cfg.Wait.RequireNotMinimized ||
                    matches[0].Details?.State!="minimized") && (q.Visible!=true || matches[0].Details?.OnScreen==true))
                {
                    if(launched!=null) Protocol.Require(matches[0].Details?.Privilege==Privilege.Standard,"PERMISSION_REQUIRED");
                    life.Activity(Now);
                    return Packet.Ok(matches[0]);
                }
            }
            // Even a long polling interval must remain responsive to stop and desktop changes.
            int left=q.IntervalMs??150;
            while (left>0)
            {
                int slice=Math.Min(left,100);
                await Task.Delay(slice,token);
                left-=slice;
                lock(sync) Protocol.Require(!closing && !queue.Locked && !queue.Stopped && epoch==queue.Epoch,"STOPPED");
            }
        }
    }

    private async Task WaitForInputAsync(Job job,ClientStep step)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(job.Cancel.Token);
        budget.CancelAfter(job.Budget.RemainingMs);
        try { await PollInputAsync(job,step,budget.Token); }
        catch(OperationCanceledException) when(budget.IsCancellationRequested && !job.Cancel.IsCancellationRequested)
        { throw new ProtocolException("DEADLINE_EXPIRED"); }
    }

    private async Task PollInputAsync(Job job,ClientStep step,CancellationToken token)
    {
        WindowInfo? initial=null;
        while (true)
        {
            lock(sync)
            {
                Sweep();
                if (queue.Invalid(job,registry,worker.Generation,Now) is {} error) throw new ProtocolException(error);
                Protocol.Require(!closing && !queue.Blocks(job),"PAUSED");
                trees.Check(job.Binding,step);
                if (job.Grant is {} grant) Protocol.Require(ValidGrant(job.Binding,grant),"GRANT_EXPIRED");
            }
            var list=await worker.ListAsync(job.Budget,token);
            var window=list.FirstOrDefault(w=>w.Id==job.Binding.Window)?.Details
                ?? throw new ProtocolException("STALE_TARGET");
            // Waiting for focus or the pointer must not redirect input to a changed layout.
            // Standalone observations may still wait across a restore.
            initial??=window;
            if(window.State=="minimized" || window.Pid!=initial.Pid || window.Bounds!=initial.Bounds ||
                window.Client!=initial.Client || window.Dpi!=initial.Dpi || window.State!=initial.State)
                throw new ProtocolException("TARGET_CHANGED");
            if ((!(step.Foreground || step.WaitForFocus) || window.Focused) &&
                (!step.WaitForPointerInside || window.PointerInside)) return;
            await Task.Delay(step.IntervalMs??100,token);
        }
    }
}
