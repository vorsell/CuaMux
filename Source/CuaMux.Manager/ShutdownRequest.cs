using CuaMux.Contracts;

namespace CuaMux.Manager;

internal sealed record ShutdownRequest(string Id,string Owner,bool IncludeSelf,bool WaitForOthers,bool AcceptNewTasks)
{
    public bool Includes(string actor)=>actor==Owner ? IncludeSelf : WaitForOthers;
}

public sealed partial class Coordinator
{
    private string[] Blockers(ShutdownRequest plan)
    {
        var reasons=new List<string>();
        if(queue.Work(plan.Includes)>0) reasons.Add("tasks");
        if(approvals.Entries.Any(t=>t.Kind==ApprovalKind.Operation && !t.Submitted &&
            (t.Waiting || t.State==Decision.Active) && plan.Includes(t.Owner.Id))) reasons.Add("approval");
        if(life.WhenNoSessions && registry.Bound(plan.Includes)) reasons.Add("sessions");
        if(life.ShutdownAt>Now) reasons.Add("timer");
        if(life.IdlePlan!=null && (life.IdleDeadline==null || life.IdleDeadline>Now)) reasons.Add("idle");
        if(waking>0 || writingSettings) reasons.Add("transition");
        return reasons.ToArray();
    }

    private object? PlanStatus()=>life.Preparing is {} p ? new {planId=p.Id,p.IncludeSelf,p.WaitForOthers,
        p.AcceptNewTasks,blockers=Blockers(p),closing} : null;

    private Packet? Admission(ClientCommand q)
    {
        if(life.Preparing is not {AcceptNewTasks:false} plan || q.Action is not (CommandKind.Click or CommandKind.Shot or
            CommandKind.Tree or CommandKind.Run or CommandKind.Launch or CommandKind.Acquire or CommandKind.Rebind or
            CommandKind.Bind or CommandKind.Reserve or CommandKind.WaitWindow or CommandKind.Wake)) return null;
        if(q.Approval is {} id && approvals.Entries.Any(t=>t.Id==id && t.Kind==ApprovalKind.Operation && !t.Submitted)) return null;
        return new(new ClientReply(false,"SHUTDOWN_PENDING",Wire.Value(new {planId=plan.Id,
            reason="Manager is preparing to stop. New tasks are disabled. Nothing was queued."})));
    }

    private Packet StopPlan(Caller caller,ClientCommand q)
    {
        Require(caller.Actor,Rights.Runtime);
        if(q.Cancel)
        {
            life.Plan(q,Now);
            return Packet.Ok(Status(caller));
        }
        if(Authorize(caller,null,q,[],out var ticket) is {} prompt) return prompt;
        life.Plan(q,Now);
        UseDecision(caller,ticket,null);
        if(ticket!=null) approvals.End(ticket,Now,Decision.Exhausted);
        if(q.Now==true) Shutdown();
        else
        {
            life.Preparing=new(Protocol.NewId(),caller.Id,q.IncludeSelf==true,q.NoWaitForOthers!=true,q.RejectNewTasks!=true);
            CheckPlan();
        }
        return Packet.Ok(Status(caller));
    }

    // Called under sync, the same critical section as job admission.
    private void CheckPlan()
    {
        if(life.Preparing is {} plan && Blockers(plan).Length==0) Shutdown();
    }
}
