using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

internal sealed class Job(Binding binding, ClientCommand request, ClientStep[] steps, long now, int ttl, int epoch)
{
    public string Id { get; } = Protocol.NewId();
    public Binding Binding => binding;
    public ClientCommand Request => request;
    public ClientStep[] Steps => steps;
    public int Epoch => epoch;
    public Ticket? DecisionTicket {get;init;}
    public Ticket? Grant {get;init;}
    public int Version { get; } = binding.Caller.Actor.Access.Version;
    public bool Foreground { get; } = steps.Any(s => s.Foreground || s.Action is ActionKind.Activate or
        ActionKind.Minimize or ActionKind.Maximize or ActionKind.Restore or ActionKind.Close);
    public bool Exclusive { get; } = steps.Any(s => s.Action != ActionKind.Capture);
    public bool Input { get; } = steps.Any(s => s.Writes);
    public bool Restricted { get; } = steps.Any(s => s.Writes || s.Action is ActionKind.Tree or ActionKind.Probe);
    public long Until { get; } = now + ttl;
    public Deadline Budget { get; } = request.Queue ? Deadline.ForQueue(ttl) : new Deadline(ttl);
    public long Accepted { get; } = now;
    public List<StepResult> Receipts { get; } = [];
    public HashSet<PauseState> Holds {get;}=[];
    public HashSet<PauseState> Allowed {get;}=[];
    public bool Held=>Holds.Count!=0;
    public int Submitted {get;set;}
    public bool Wrote { get; set; }
    public bool Writing { get; set; }
    public string? CancelReason { get; set; }
    public CancellationTokenSource Cancel { get; } = new();
    public TaskCompletionSource<Packet> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

// All state transitions run under the manager lock. No lock spans an actual executor await.
internal sealed partial class Scheduler
{
    private readonly List<Job> pending = [];
    private readonly HashSet<Job> active = [];
    private readonly Dictionary<string, (string Actor, long Until)> chains = [];
    private readonly Dictionary<string, (Caller Owner, long At, Packet Result, Ticket? Grant)> done = [];
    public bool Busy => active.Count + pending.Count > 0;
    public int Active => active.Count;
    public bool Writing(string window) => active.Any(job=>job.Writing && job.Binding.Window==window);
    public int Pending => pending.Count;
    public bool Paused=>global.Paused;
    public bool Stopped { get; private set; }
    public bool Locked { get; private set; }
    public int Epoch { get; private set; }

    public string? Invalid(Job job, Registry registry, string? generation, long now)
    {
        if (job.CancelReason != null) return job.CancelReason;
        if (Stopped || Epoch != job.Epoch) return "STOPPED";
        if (Locked) return "DESKTOP_LOCKED";
        if (job.Until <= now || job.Budget.RemainingMs == 0) return "DEADLINE_EXPIRED";
        if (!registry.Live(job.Binding, now)) return "SESSION_EXPIRED";
        if (generation != job.Binding.Generation) return "STALE_TARGET";
        if(job.DecisionTicket is {} approval && (approval.State!=Decision.Active || approval.Until<=now))
            return "APPROVAL_INVALID";
        if(job.Grant is {} t && (job.Binding.Grant!=t || t.State!=Decision.Active || now>=t.Until))
            return "GRANT_EXPIRED";
        if (job.Binding.Caller.Actor.Access.Version != job.Version) return "ACCESS_CHANGED";
        return null;
    }

    public void Add(Job job, QueueSettings cfg, long now)
    {
        Protocol.Require(!Stopped && !Locked, "STOPPED");
        var b = job.Binding;
        Protocol.Require(!global.Reject && !b.RejectNew,"PAUSED");
        if (job.Restricted && chains.TryGetValue(b.Window, out var chain) && chain.Until > now &&
            chain.Actor != b.Caller.Id) throw new ProtocolException("CHAIN_BUSY");
        Protocol.Require(active.Count + pending.Count < cfg.MaxTotal &&
            pending.Concat(active).Count(x => x.Binding == b) < cfg.MaxPerSession, "QUEUE_FULL");
        if(job.Input) foreach(var source in b.Restrictions.Append(global).Where(x=>x.Paused)) job.Holds.Add(source);
        if (!job.Request.Queue)
            Protocol.Require(!Paused && !b.Paused && !Blocked(job, pending), "BUSY");
        pending.Add(job);
    }

    private bool Blocked(Job job, IEnumerable<Job> earlier)
    {
        if (active.Count >= Protocol.MaxInFlight) return true;
        bool Conflicts(Job other) => other.Binding == job.Binding ||
            (job.Exclusive && other.Exclusive && other.Binding.Window == job.Binding.Window) ||
            (job.Foreground && other.Foreground);
        return active.Any(Conflicts) || earlier.Any(other => !other.Held && Conflicts(other));
    }

    public IEnumerable<Job> Take(long now)
    {
        if (Paused || Stopped || Locked) yield break;
        var waiting = new List<Job>();
        foreach (var job in pending.ToArray())
        {
            if (job.Held || job.Binding.Paused || Blocked(job, waiting) ||
                job.Restricted && chains.TryGetValue(job.Binding.Window, out var chain) &&
                chain.Until > now && chain.Actor != job.Binding.Caller.Id)
            {
                waiting.Add(job);
                continue;
            }
            pending.Remove(job);
            active.Add(job);
            yield return job;
        }
    }

    public void Finish(Job job, Packet packet, long now, Settings settings)
    {
        active.Remove(job);
        pending.Remove(job);
        if (job.Wrote && !Stopped && !Locked && job.Epoch == Epoch && settings.ChainSeconds > 0)
            chains[job.Binding.Window] = (job.Binding.Caller.Id, now + settings.ChainSeconds * 1000L);
        if (job.Request.Queue && job.Epoch==Epoch)
        {
            long budget = settings.Queue.ResultMiB * 1048576L;
            long size = SizeOf(packet);
            if (size > budget)
            {
                packet = Packet.Fail("TASK_RESULT_LIMIT");
                size = SizeOf(packet);
            }
            while (done.Count >= 512 || bytes + size > budget) Forget(done.First().Key);
            done[job.Id] = (job.Binding.Caller, now, packet, job.Grant);
            bytes += size;
        }
        Remember(job,packet.Reply.Code,now);
        job.Completion.TrySetResult(packet);
        job.Cancel.Dispose();
    }

    public void ForgetPrivileged(Binding b)
    {
        foreach(var item in done.Where(x=>x.Value.Grant?.Session==b).ToArray()) Forget(item.Key);
    }

    public void ForgetGrant(Ticket grant)
    {
        foreach(var item in done.Where(x=>x.Value.Grant==grant).ToArray()) Forget(item.Key);
    }
    private long bytes;
    private static long SizeOf(Packet packet) => (long)packet.Bytes.Length +
        (packet.Reply.Data?.GetRawText().Length ?? 0) * 2L + 128;
    private void Forget(string id)
    {
        if (done.Remove(id, out var d)) bytes -= SizeOf(d.Result);
    }

    private Job Find(Caller caller, string id) => pending.Concat(active).FirstOrDefault(x =>
        x.Request.Queue && x.Id == id && x.Binding.Caller.Key == caller.Key)
        ?? throw new ProtocolException("TASK_NOT_FOUND");

    // The caller may stop the rest of a batch. Previously dispatched steps keep their results.
    public string Cancel(Caller caller, string id)
    {
        if (done.TryGetValue(id, out var d) && d.Owner.Key == caller.Key)
            return d.Result.Reply.Code == "CANCELLED" ? "cancelled" : "finished";
        var job = Find(caller, id);
        job.CancelReason ??= "CANCELLED";
        return active.Contains(job) ? "cancelling" : "cancelled";
    }

    public Packet Query(Caller caller, string id)
    {
        if (done.TryGetValue(id, out var d) && d.Owner.Key == caller.Key) return d.Result;
        var task = Find(caller, id);
        return Packet.Ok(new { taskId = id, state = active.Contains(task) ? "running" : "queued" });
    }

    public void Sweep(Registry registry, string? generation, long now, Settings cfg, Action<Job, string> failed)
    {
        PruneHistory(now,cfg.Queue.ResultSeconds);
        foreach (var (window, chain) in chains.ToArray())
            if (chain.Until <= now) chains.Remove(window);
        foreach (var (id, record) in done.ToArray())
            if (record.At + cfg.Queue.ResultSeconds * 1000L <= now) Forget(id);
        foreach (var job in pending.Concat(active).ToArray())
        {
            var error = Invalid(job, registry, generation, now);
            if (error == null) continue;
            if (active.Contains(job))
            {
                job.CancelReason = error;
                _ = job.Cancel.CancelAsync();
            }
            else
            {
                failed(job, error);
                Finish(job, Packet.Fail(error), now, cfg);
            }
        }
    }

    public void Boundary(bool emergency, bool locked)
    {
        Stopped |= emergency;
        Locked = locked;
        Epoch++;
        chains.Clear();
        done.Clear();
        bytes = 0;
    }
    public void Resume(int epoch)
    {
        Protocol.Require(Stopped && epoch == Epoch, "STALE_STOP");
        Stopped = false;
    }
}
