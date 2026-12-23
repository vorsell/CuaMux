using CuaMux.Contracts;

namespace CuaMux.Manager;

// Separate from task payloads. A release, stop or quota expiry may purge the latter.
// Never retain a Job, Binding, target, argument, screenshot or approval in this log.
internal sealed partial class Scheduler
{
    private sealed record Receipt((string,string) Owner, string Session, string TaskId, long Accepted,
        long? Ended, string State, string? Code, int Total, int Submitted, StepResult[] Steps);
    private readonly List<Receipt> recent = [];

    private static Receipt Summarize(Job job,string state,string? code=null,long? ended=null) =>
        new(job.Binding.Caller.Key,job.Binding.Id,job.Id,job.Accepted,ended,state,code,
            job.Steps.Length,job.Submitted,job.Receipts.ToArray());

    private void Remember(Job job,string code,long now)
    {
        if (recent.Count==512) recent.RemoveAt(0);
        recent.Add(Summarize(job,"finished",code,now));
    }

    private void PruneHistory(long now,int seconds) =>
        recent.RemoveAll(entry=>entry.Ended+seconds*1000L<=now);

    private static object Describe(Receipt item,bool detail)
    {
        var steps=item.Steps;
        bool noReceipt=item.Submitted>steps.Length;
        bool unknown=noReceipt || steps.Any(s=>s.Dispatch==Dispatch.Unknown);
        bool checkEffect=steps.Any(s=>s.Dispatch==Dispatch.Sent && s.Effect!=Effect.Verified);
        string next=item.Ended==null ? "wait" : unknown || checkEffect ? "verifyTarget" :
            item.Code=="OK" ? "done" : "inspectError";
        return new { item.TaskId,item.Session,item.Accepted,item.Ended,item.State,item.Code,
            item.Total,item.Submitted,received=steps.Length,
            lastCompleted=steps.LastOrDefault(s=>s.Status==StepStatus.Completed)?.Index,
            dispatch=unknown?Dispatch.Unknown:steps.Any(s=>s.Dispatch==Dispatch.Sent)?Dispatch.Sent:Dispatch.NotSent,
            next,steps=detail?steps:null };
    }

    public object History(Caller caller,ClientCommand q,Func<(string,string),string,bool>? visible=null)
    {
        var items=pending.Select(j=>Summarize(j,"queued")).Concat(active.Select(j=>Summarize(j,"running")))
            .Concat(q.Action==CommandKind.Tasks ? [] : recent.AsEnumerable().Reverse())
            .Where(r=>visible?.Invoke(r.Owner,r.Session)??(r.Owner==caller.Key && (q.Session==null || r.Session==q.Session)));
        if(q.Id!=null)
        {
            var item=items.FirstOrDefault(x=>x.TaskId==q.Id) ?? throw new ProtocolException("TASK_NOT_FOUND");
            return Describe(item,true);
        }
        var found=items.OrderByDescending(r=>r.Accepted).ToArray();
        var page=found.Skip(q.Offset).Take(Math.Min(q.Count??10,100)).Select(x=>Describe(x,false)).ToArray();
        return new {total=found.Length,items=page,
            nextOffset=q.Offset<found.Length-page.Length?(int?)(q.Offset+page.Length):null};
    }
}
