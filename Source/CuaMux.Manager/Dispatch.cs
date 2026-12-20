using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private Task<Packet> Submit(Caller c, ClientCommand q, CancellationToken token)
    {
        Protocol.Require(!switchingHotkey || q.Queue,"BUSY");
        var s = registry.Require(c, q.Session, Now);
        var steps = q.Steps ?? [new(q.Action switch
        {
            CommandKind.Click => ActionKind.Click,
            CommandKind.Shot => ActionKind.Capture,
            _ => ActionKind.Tree
        }, Foreground: q.Foreground)];
        if (!worker.Simulated)
        {
            bool changed=false;
            foreach(var op in steps)
            {
                Protocol.Require(!op.Unsupported,"UNSUPPORTED");
                Protocol.Require(op.Action!=ActionKind.Click || op.Frame!=null || op.Element!=null,"REFERENCE_REQUIRED");
                Protocol.Require(!changed || op.Frame==null && op.Snapshot==null,"STALE_REFERENCE");
                trees.Check(s,op);
                changed |= op.Writes || op.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe;
            }
        }
        else Protocol.Require(steps.All(x=>x.Action is ActionKind.Click or ActionKind.Wait or ActionKind.Tree
            or ActionKind.Probe or ActionKind.Capture),"UNSUPPORTED");
        var ttl = q.Queue ? (q.TtlSeconds ?? cfg.Queue.TtlSeconds) * 1000 : q.TimeoutMs;
        var privileged=steps.Where(step=>RequiresBroker(s,q,step)).ToArray();
        var grant=privileged.Length==0?null:s.Grant;
        if(privileged.Length>0)
        {
            Protocol.Require(!worker.Simulated && grant!=null && ValidGrant(s,grant),"PERMISSION_REQUIRED");
            foreach(var step in privileged) CheckAbility(grant!,step);
            Protocol.Require(grant!.Remaining>=privileged.Length,"GRANT_QUOTA");
        }
        var job = new Job(s, q, steps, Now, ttl, queue.Epoch) {Grant=grant};
        try { queue.Add(job, cfg.Queue, Now); }
        catch { job.Cancel.Dispose(); throw; }
        life.Activity(Now);
        journal.Write(new(Now, "Job", "Accepted", c.Id, s.Id, job.Id));
        Pump();
        return q.Queue ? Task.FromResult(Packet.Ok(new { taskId = job.Id, expires = job.Until })) : AwaitAsync(job, token);
    }

    private bool RequiresBroker(Binding s,ClientCommand q,ClientStep step) =>
        step.Action!=ActionKind.Wait && (q.Elevated || s.Elevated ||
        step.Action==ActionKind.Activate && worker.Foreground!=Privilege.Standard);

    private bool ValidGrant(Binding b,Ticket grant)=>Online && journal.Healthy && cfg.Elevation.Enabled &&
        grant.State==Decision.Active && grant.Session==b && b.Grant==grant && b.Caller.Key==grant.Owner.Key &&
        grant.OwnerVersion==b.Caller.Actor.Access.Version && grant.WindowMatch==b.Match &&
        grant.BrokerGeneration==brokerGeneration && Now<grant.Until && grant.Remaining>0;

    private static void CheckAbility(Ticket grant,ClientStep step) =>
        Protocol.Require(Permission.Required(step.Action) is {} ability && grant.Abilities.Contains(ability),"SCOPE_DENIED");

    private async Task<Packet> AwaitAsync(Job job, CancellationToken token)
    {
        using var registration = token.Register(() =>
        {
            lock (sync)
            {
                if (job.Completion.Task.IsCompleted) return;
                job.CancelReason = job.Budget.RemainingMs == 0 ? "DEADLINE_EXPIRED" : "CANCELLED";
                _ = job.Cancel.CancelAsync();
            }
        });
        return await job.Completion.Task;
    }

    private void Pump()
    {
        if (closing || switchingHotkey) return;
        foreach (var job in queue.Take(Now)) _ = Task.Run(() => RunAsync(job));
    }

    private async Task RunAsync(Job job)
    {
        var b = job.Binding;
        var results = new List<StepResult>();
        Attachment? attachment = null;
        ReadOnlyMemory<byte> content = default;
        string? failure = null;
        object? treeView=null;
        FrameInfo? frame=null;
        WindowInfo? observed=null;
        try
        {
            for (int index = 0; index < job.Steps.Length; index++)
            {
                var step = job.Steps[index];
                Task<Transport.Reply> sending;
                Ticket? usingGrant=null;
                lock (sync)
                {
                    Sweep();
                    failure = queue.Invalid(job, registry, worker.Generation, Now);
                    if (failure != null || closing || queue.Paused || b.Paused)
                    {
                        failure ??= "PAUSED";
                        break;
                    }
                    if(RequiresBroker(b,job.Request,step))
                    {
                        usingGrant=job.Grant;
                        Protocol.Require(usingGrant!=null && ValidGrant(b,usingGrant),"PERMISSION_REQUIRED");
                        CheckAbility(usingGrant!,step);
                    }
                    if(!worker.Simulated)
                    {
                        trees.Check(b,step);
                        if(step.Writes || step.Action is ActionKind.Tree or ActionKind.Probe)
                        {
                            Invalidate(b.Window,step.Writes);
                            if(step.Action==ActionKind.Probe) PublishPending(b);
                        }
                        if(step.Action==ActionKind.Capture) b.Frame=null;
                    }
                    journal.Write(new(Now, step.Action.ToString(), "Dispatching", b.Caller.Id, b.Id, job.Id, index,
                        Generation: b.Generation));
                    if(usingGrant!=null)
                    {
                        Protocol.Require(journal.Healthy,"ELEVATION_UNAVAILABLE");
                        execution.Sent(job);
                        sending=broker!.SendAsync(usingGrant.BrokerGeneration!,b.Window,
                            new(StepKind.Desktop,Operation:step,Grant:usingGrant.Id),job.Budget,job.Cancel.Token);
                    }
                    else
                    {
                        execution.Sent(job);
                        sending = worker.StepAsync(b.Generation, b.Window, step, job.Budget, job.Cancel.Token);
                    }
                }
                var reply = await sending;
                var result = reply.Result.Steps[0] with { Index = index };
                if(usingGrant!=null && Permission.Charge(result))
                    lock(sync) Charge(usingGrant,step);
                AxTree? acquired=null;
                if(!worker.Simulated && result.Status==StepStatus.Completed &&
                    step.Action is ActionKind.Tree or ActionKind.Probe)
                    acquired=DesktopPayload.Decode<AxTree>(reply.Content);
                lock (sync)
                {
                    if(usingGrant!=null) Sweep();
                    execution.Record(result);
                    results.Add(result);
                    journal.Write(new(Now, result.Status.ToString(), result.Dispatch.ToString(), b.Caller.Id, b.Id, job.Id, index,
                        Generation: b.Generation));
                    job.Wrote |= step.Writes && result.Dispatch != Dispatch.NotSent;
                    failure = queue.Invalid(job, registry, worker.Generation, Now);
                    if (result.Status != StepStatus.Completed) failure ??= result.Error?.ToString() ?? "FAILED";
                    if (failure != null) break;
                    if(reply.Result.Observed!=null) observed=b.Details=reply.Result.Observed;
                    if(acquired!=null)
                    {
                        if(step.Action==ActionKind.Tree)
                        {
                            trees.Save(b,acquired,cfg.Desktop);
                            treeView=Trees.View(acquired,!job.Steps.Skip(index+1).Any(s=>s.Writes ||
                                s.Action is ActionKind.Tree or ActionKind.Probe),job.Request);
                        }
                        Publish(b,Trees.Describe(acquired));
                    }
                    else if (step.Action is ActionKind.Tree or ActionKind.Probe)
                    {
                        // The mock has one synthetic button. Do not expose executor element IDs.
                        b.Snapshot = Protocol.NewId();
                        b.Tree = new { id = b.Snapshot, role = "window", simulated = true,
                            children = new[] { new { role = "button", name = "Demo", id = Protocol.NewId() } } };
                    }
                    if (step.Action == ActionKind.Capture)
                    {
                        frame=b.Frame=reply.Result.Frame;
                        attachment = reply.Result.Attachment;
                        content = reply.Content;
                    }
                }
            }
        }
        catch (OperationCanceledException) { failure = job.CancelReason ?? "CANCELLED"; }
        catch (ProtocolException e) { failure = e.Message; }
        catch (Exception) { failure = "EXECUTION_FAILED"; }
        lock (sync)
        {
            failure ??= queue.Invalid(job, registry, worker.Generation, Now);
            if(job.CancelReason=="STOPPED") failure="STOPPED";
            if (failure == null) b.Renew(Now, null);
            execution.Finish(job,results.Count);
            var detail = new { taskId = job.Id, steps = results, snapshot = b.Snapshot, frame, observed,
                accessibility = b.Accessibility, tree = treeView ?? (job.Steps.Any(s =>
                s.Action is ActionKind.Tree or ActionKind.Probe) ? b.Tree : null) };
            // Clear old privileged pages before caching this operation's final receipt.
            // Its own last queued result must remain retrievable when the quota reaches zero.
            if(job.Grant is {Remaining:<=0,State:Decision.Active} spent)
            {
                approvals.End(spent,Now,Decision.Exhausted);
                ClearGrant(b,spent);
            }
            Packet packet = failure != null
                ? new(new ClientReply(false, failure, Wire.Value(new { taskId = job.Id, steps = results })))
                : attachment != null ? new(ClientReply.Done(detail) with { Attachment = attachment }, content)
                : Format(b.Caller, job.Request, detail);
            journal.Write(new(Now, "Job", packet.Reply.Code, b.Caller.Id, b.Id, job.Id));
            queue.Finish(job, packet, Now, cfg);
            Sweep();
            Pump();
        }
    }

    private void Drop(Binding b, string reason)
    {
        registry.Remove(b);
        if(b.Grant is {} t) ClearGrant(b,t);
        if(b.AuthorizationVersion!=0) {queue.ForgetPrivileged(b);cache.Forget(b.Caller);}
        trees.Forget(b);
        if (!registry.Sessions.Any(s=>s.Window==b.Window))
        {
            summaries.Remove(b.Window);
            probes.Remove(b.Window);
        }
        approvals.Invalidate(Now, b);
        foreach (var a in registry.Actors.Where(a => a.Access.Session == b.Id))
            registry.Assign(a, Rights.None, null, 0);
        journal.Write(new(Now, "Lease", reason, b.Caller.Id, b.Id));
        SweepJobs();
    }

    private void SweepJobs() => queue.Sweep(registry, worker.Generation, Now, cfg, (job, code) =>
    {
        execution.Finish(job,0);
        journal.Write(new(Now, "Job", code, job.Binding.Caller.Id, job.Binding.Id, job.Id));
    });

    private void Sweep()
    {
        var now = Now;
        registry.Sweep(now);
        var generation = worker.Generation;
        foreach (var s in registry.Sessions.Where(s => s.Expires <= now || s.Generation != generation).ToArray())
            Drop(s, s.Expires <= now ? "Expired" : "Disconnected");
        approvals.Sweep(cfg, now);
        CheckGrants(now);
        cache.Expire(now, cfg.Results);
        SweepJobs();
    }

    // These internal hooks model trusted local events. They are deliberately absent from client RPC.
    internal void SetAccess(Caller caller, Rights rights, string? scope = null, long until = long.MaxValue)
    {
        lock (sync)
        {
            if(cfg.Management.ExclusiveSessions && rights.HasFlag(Rights.Sessions))
                Protocol.Require(!registry.Conflicts(caller.Actor,scope,Now),"CONTROL_BUSY");
            if(rights==Rights.None && caller.Actor.ReviewDelegation is {} delegated)
                approvals.End(delegated,Now,Decision.Revoked);
            registry.Assign(caller.Actor, rights, scope, until);
            approvals.Signal();
            journal.Write(new(Now, "Assignment", "Changed", caller.Id, scope));
            Sweep();
        }
    }
    internal void Panel(bool running, bool focused)
    {
        lock (sync) { life.Panel = running; approvals.Focused = running && focused; }
    }
    internal void Desktop(bool locked)
    {
        lock (sync)
        {
            if (queue.Locked == locked) return;
            queue.Boundary(false, locked);
            journal.Write(new(Now,"Desktop",locked?"Locked":"Resumed"));
            foreach (var binding in registry.Sessions)
            {
                trees.Forget(binding);
                binding.Snapshot = null; binding.Tree = null; binding.Frame=null; binding.Accessibility=null;
            }
            summaries.Clear();
            Sweep();
        }
    }

    public async Task MaintainAsync()
    {
        lock (sync)
        {
            if (closing) return;
            Sweep();
            Pump();
            TryAutoResume();
            ObserveTray();
            // An on-demand panel launch or restart must survive the gap between two processes.
            var action = life.Evaluate(Now, cfg, queue.Busy || waking > 0 || writingSettings,
                approvals.Waiting, registry.Count > 0, queue.Stopped, !retiring && worker.Generation != null,
                gui.Wanted && gui.Mode!=GuiMode.Off);
            if (action == Disposition.Exit) Shutdown();
            if (action != Disposition.Standby) return;
            retiring = true;
        }
        await RetireAsync();
    }

    private async Task RetireAsync()
    {
        try { await worker.RetireAsync(); }
        finally { lock (sync) { retiring = false; gui.Signal(); } }
    }

    private void Shutdown()
    {
        if (closing) return;
        closing = true;
        reminderTimer?.Dispose();
        gui.Signal();
        if(listeners!=null) listeners.Fired-=OnPress;
        queue.Boundary(true, false);
        approvals.Invalidate(Now);
        BeginClose();
        Sweep();
        journal.Write(new(Now, "Manager", "Exit"));
        exit.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        lock (sync) Shutdown();
        await worker.DisposeAsync();
        await closeTask;
        if(broker!=null) await broker.DisposeAsync();
    }
}
