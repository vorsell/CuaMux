using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

public sealed partial class Coordinator
{
    private void CheckFrame(Binding binding,ClientStep step)
    {
        if(!step.Coordinate) return;
        if(step.Frame!=null)
        {
            Protocol.Require(binding.Frame?.Id==step.Frame && binding.FrameUntil>Now,"STALE_FRAME");
            Protocol.Require(FrameGeometry.ToWindow(binding.Frame!)!=null,"OUTSIDE_FRAME");
        }
        else Protocol.Require(!cfg.Input.Requires(step.Space),"FRAME_REQUIRED");
    }

    private Task<Packet> Submit(Caller c,ClientCommand q,CancellationToken token,CancellationToken disconnected=default)
    {
        if(Admission(q) is {} refusal) return Task.FromResult(refusal);
        Protocol.Require(!launchingApplication && (!switchingHotkey || q.Queue),"BUSY");
        var s = registry.Require(c, q.Session, Now);
        if(q.WindowId!=null || q.ProcessId!=null)
            Protocol.Require((q.WindowId==null || q.WindowId==s.Window) &&
                (q.ProcessId==null || q.ProcessId==s.Details?.Pid),"STALE_TARGET");
        var steps = q.Steps ?? [new(q.Action switch
        {
            CommandKind.Click => ActionKind.Click,
            CommandKind.Shot => ActionKind.Capture,
            _ => ActionKind.Tree
        }, Foreground: q.Foreground)];
        Protocol.Require(steps.Length<=cfg.Batch.MaxSteps &&
            steps.Count(x=>x.Action==ActionKind.Capture)<=cfg.Batch.MaxCaptures,"BATCH_LIMIT");
        if (!worker.Simulated)
        {
            bool changed=false, captured=false;
            foreach(var op in steps)
            {
                Protocol.Require(!op.Unsupported,"UNSUPPORTED");
                worker.ValidateStep(op);
                Protocol.Require(op.Action!=ActionKind.Click || op.Coordinate || op.Element!=null,"REFERENCE_REQUIRED");
                if(op.Frame=="latest") Protocol.Require(captured,"STALE_REFERENCE");
                else
                {
                    Protocol.Require(!changed || op.Frame==null && op.Snapshot==null,"STALE_REFERENCE");
                    CheckFrame(s,op);
                    trees.Check(s,op);
                }
                if(op.Action==ActionKind.Capture) captured=true;
                if(op.Writes) captured=false;
                changed |= op.Writes || op.Action is ActionKind.Capture or ActionKind.Tree or ActionKind.Probe;
            }
        }
        else Protocol.Require(steps.All(x=>!x.WaitForFocus && !x.WaitForPointerInside &&
            x.Action is ActionKind.Click or ActionKind.Wait or ActionKind.Tree or ActionKind.Probe or ActionKind.Capture),"UNSUPPORTED");
        var ttl = q.Queue ? (q.TtlSeconds ?? cfg.Queue.TtlSeconds) * 1000 : q.TimeoutMs;
        if (q.Queue && steps.Any(x => x.ConditionalWait || x.Guarded))
            ttl = Math.Min(ttl,q.TimeoutMs);
        var privileged=steps.Where(step=>RequiresBroker(s,q,step)).ToArray();
        var grant=privileged.Length==0?null:s.Grant;
        if(privileged.Length>0)
        {
            Protocol.Require(!worker.Simulated && grant!=null && ValidGrant(s,grant),"PERMISSION_REQUIRED");
            foreach(var step in privileged) CheckAbility(grant!,step);
            Protocol.Require(grant!.Remaining>=privileged.Length,"GRANT_QUOTA");
        }
        if(Authorize(c,s,q,steps,out var ticket) is {} pending) return Task.FromResult(pending);
        var job = new Job(s, q, steps, Now, ttl, queue.Epoch) {Grant=grant,DecisionTicket=ticket};
        try { queue.Add(job, cfg.Queue, Now); }
        catch { job.Cancel.Dispose(); throw; }
        UseDecision(c,ticket,job.Id);
        life.Activity(Now);
        journal.Write(new(Now, "Job", "Accepted", c.Id, s.Id, job.Id));
        Pump();
        return q.Queue ? Task.FromResult(Packet.Ok(new { taskId = job.Id, expires = job.Until })) : AwaitAsync(job,token,disconnected);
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

    private async Task<Packet> AwaitAsync(Job job,CancellationToken token,CancellationToken disconnected)
    {
        using var registration = token.Register(() =>
        {
            lock (sync)
            {
                if (job.Completion.Task.IsCompleted) return;
                // The request timer starts before the job timer. Only a caller disconnect is a cancellation.
                job.CancelReason ??= disconnected.IsCancellationRequested ? "CANCELLED" : "DEADLINE_EXPIRED";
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
        var results = job.Receipts;
        Attachment? attachment = null;
        ReadOnlyMemory<byte> content = default;
        var images=new List<CapturedImage>();
        int length=0;
        string? failure = null;
        object? treeView=null;
        FrameInfo? frame=null;
        WindowInfo? observed=null;
        try
        {
            for (int index = 0; index < job.Steps.Length; index++)
            {
                var step = job.Steps[index];
                if(step.Frame=="latest") step=step with {Frame=frame?.Id??throw new ProtocolException("STALE_FRAME")};
                if (step.Guarded && !worker.Simulated)
                    await WaitForInputAsync(job,step);
                long? captureRevision=null;
                Task<Transport.Reply> sending;
                Ticket? usingGrant=null;
                lock (sync)
                {
                    Sweep();
                    failure = queue.Invalid(job, registry, worker.Generation, Now);
                    if (failure != null || closing || queue.Blocks(job))
                    {
                        failure ??= "PAUSED";
                        break;
                    }
                    Protocol.Require(OperationPolicy.Pick(cfg,job.Steps)==(job.DecisionTicket?.Required??ActionPolicy.Direct),"POLICY_CHANGED");
                    if(RequiresBroker(b,job.Request,step))
                    {
                        usingGrant=job.Grant;
                        Protocol.Require(usingGrant!=null && ValidGrant(b,usingGrant),"PERMISSION_REQUIRED");
                        CheckAbility(usingGrant!,step);
                    }
                    if(!worker.Simulated)
                    {
                        CheckFrame(b,step);
                        trees.Check(b,step);
                        if(step.Writes || step.Action is ActionKind.Tree or ActionKind.Probe)
                        {
                            Invalidate(b.Window,step.Writes);
                            if(step.Action==ActionKind.Probe) PublishPending(b);
                        }
                        // Shots may run beside another binding's input. Reject a frame that
                        // starts during a write or is overtaken by a later invalidation.
                        job.Writing=step.Writes;
                        if(step.Action==ActionKind.Capture)
                        {
                            b.InvalidateFrame();
                            if(!queue.Writing(b.Window)) captureRevision=b.FrameRevision;
                        }
                    }
                    journal.Write(AuditEvent.Dispatching(Now,step,b.Caller.Id,b.Id,job.Id,index,b.Generation));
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
                    job.Writing=false;
                    if(usingGrant!=null) Sweep();
                    execution.Record(result);
                    results.Add(result);
                    journal.Write(new(Now, result.Status.ToString(), result.Dispatch.ToString(), b.Caller.Id, b.Id, job.Id, index,
                        Generation: b.Generation,Effect:result.Effect?.ToString()));
                    job.Wrote |= step.Writes && result.Dispatch != Dispatch.NotSent;
                    failure = queue.Invalid(job, registry, worker.Generation, Now);
                    if (result.Status != StepStatus.Completed) failure ??= result.Error?.ToString() ?? "FAILED";
                    if (failure != null) break;
                    bool staleShot=step.Action==ActionKind.Capture && !worker.Simulated && captureRevision!=b.FrameRevision;
                    if(!staleShot && reply.Result.Observed!=null) observed=b.Details=reply.Result.Observed;
                    if(acquired!=null)
                    {
                        if(step.Action==ActionKind.Tree)
                        {
                            trees.Save(b,acquired,cfg.Desktop,Now);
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
                        frame=reply.Result.Frame;
                        if(worker.Simulated && reply.Result.Attachment==null) continue;
                        var meta=reply.Result.Attachment??throw new ProtocolException("MISSING_IMAGE");
                        Protocol.Require(reply.Content.Length<=cfg.Batch.MaxTotalMiB*1024*1024-length,"BATCH_BYTES");
                        var seconds=step.FrameMaxAgeSeconds??cfg.Input.FrameMaxAgeSeconds;
                        long expiresAt=seconds==0 ? long.MaxValue : Now+seconds*1000L;
                        images.Add(new(index,frame,meta,reply.Content,length,expiresAt,staleShot));
                        length+=reply.Content.Length;
                        if(!staleShot)
                        {
                            b.Frame=frame;
                            b.FrameUntil=expiresAt;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            failure = job.CancelReason ?? (job.Budget.RemainingMs == 0 ? "DEADLINE_EXPIRED" : "CANCELLED");
        }
        catch (ProtocolException e) { failure = e.Message; }
        catch (Exception) { failure = "EXECUTION_FAILED"; }
        if(failure==null && images.Count!=0)
        {
            if(images.Count==1) (attachment,content)=(images[0].Meta,images[0].Data);
            else
            {
                var bundle=new byte[length];
                foreach(var image in images) image.Data.CopyTo(bundle.AsMemory(image.Offset));
                content=bundle;
                attachment=new(Protocol.NewId(),"application/octet-stream",length);
            }
        }
        lock (sync)
        {
            failure ??= queue.Invalid(job, registry, worker.Generation, Now);
            if(job.CancelReason=="STOPPED") failure="STOPPED";
            if (failure == null) b.Renew(Now, null);
            execution.Finish(job,results.Count);
            long receiptTime=Now;
            var captures=images.Count==0 ? null : images.Select(image=>
                image.Describe(b.Frame?.Id,receiptTime,job.Grant is {Remaining:<=0})).ToArray();
            var last=captures?.LastOrDefault();
            if(failure==null && captures!=null)
                foreach(var capture in captures)
                    if(capture.ActionableReason!=null)
                        journal.Write(new(receiptTime,"Frame",capture.ActionableReason,b.Caller.Id,b.Id,job.Id,
                            capture.Step,Generation:b.Generation));
            var detail = new {captures,taskId = job.Id, steps = results, snapshot = b.Snapshot, frame, observed,
                frameActionable=last?.Actionable,frameActionableReason=last?.ActionableReason,frameToWindow=last?.FrameToWindow,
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
            if(job.DecisionTicket is {} t) approvals.End(t,Now,Decision.Exhausted);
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
        foreach(var a in registry.Actors)
            if(a.Items.Any(x=>x.Session==b.Id)) a.ReplaceItems(a.Items.Where(x=>x.Session!=b.Id).ToArray(),a.Profile);
            else if(a.Access.Session==b.Id) registry.Assign(a,Rights.None,null,0);
        journal.Write(new(Now, "Lease", reason, b.Caller.Id, b.Id));
        SweepJobs();
    }

    private void SweepJobs() => queue.Sweep(registry, worker.Generation, Now, cfg, (job, code) =>
    {
        if(job.DecisionTicket is {} ticket) approvals.End(ticket,Now,Decision.Cancelled);
        execution.Finish(job,0);
        journal.Write(new(Now, "Job", code, job.Binding.Caller.Id, job.Binding.Id, job.Id));
    });

    private void Sweep()
    {
        var now = Now;
        registry.Sweep(now);
        foreach(var s in registry.Sessions.Where(binding=>binding.Frame!=null && binding.FrameUntil<=now)) s.InvalidateFrame();
        var generation = worker.Generation;
        foreach (var s in registry.Sessions.Where(s => s.Expires <= now || s.Generation != generation).ToArray())
            Drop(s, s.Expires <= now ? "Expired" : "Disconnected");
        approvals.Sweep(cfg, now);
        CheckGrants(now);
        cache.Expire(now, cfg.Results);
        trees.Expire(now,cfg.Desktop.SnapshotIdleSeconds);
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
                binding.Snapshot = null; binding.Tree = null; binding.InvalidateFrame(); binding.Accessibility=null;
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
            CheckPlan();
            if(closing) return;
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
