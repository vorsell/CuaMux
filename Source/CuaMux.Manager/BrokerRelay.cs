using CuaMux.Platform;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.Manager;

// Runs only in the Broker. IDs on the two sides are deliberately unrelated.
// The inner executor is launched lazily and cannot outlive its parent.
public sealed class BrokerRelay(IExecutor executor)
{
    private sealed record Entry(Permit Permit,string Outer,string Inner,string Generation,long End)
    {
        internal int Remaining=Permit.Operations;
    }
    private readonly Dictionary<string,Entry> grants=[];
    private readonly SemaphoreSlim lane=new(1,1);

    public async Task<Reply> ExecuteAsync(ExecutionGate.Work work)
    {
        var request=work.Request;
        var s=request.Steps[0];
        string window=request.Target.WindowId;
        bool entered=false,forwarded=false;
        Reply Failed(Failure error)=>new(ExecutionResult.Interrupted(request,error,forwarded));
        Reply Done()=>new(new(request.Scope,request.StopEpoch,
            [new(0,StepStatus.Completed,Dispatch.NotSent,Cleanup.NotRequired)]));
        try
        {
            if(request.Steps.Length!=1 || request.Target.ElementId!=null) return Failed(Failure.Unsupported);
            await lane.WaitAsync(work.Token);
            entered=true;
            foreach(var p in grants.Where(x=>x.Value.End<=Environment.TickCount64 ||
                x.Value.Generation!=executor.Generation).ToArray()) grants.Remove(p.Key);
            int Left()=> (int)Math.Clamp(request.ExpiresAtMs-Environment.TickCount64,0,request.RemainingMs);
            if(Left()==0) return Failed(Failure.Deadline);
            if(s.Action==StepKind.Retire)
            {
                if(grants.Count!=0) return Failed(Failure.Busy);
                if(work.TryDispatch(0,true,()=>{}) is {} err) return Failed(err);
                await executor.RetireAsync();
                return Done();
            }
            if(s.Grant==null) return Failed(Failure.PermissionRequired);
            if(s.Action==StepKind.Revoke)
            {
                if(work.TryDispatch(0,true,()=>grants.Remove(s.Grant)) is {} err) return Failed(err);
                return Done();
            }
            if(s.Action==StepKind.Authorize && s.Permit is {} permit)
            {
                if(grants.ContainsKey(s.Grant) || grants.Count>=256) return Failed(Failure.Busy);
                await executor.EnsureAsync(work.Token);
                var generation=executor.Generation;
                var list=await executor.ListAsync(new Deadline(Left()),work.Token);
                var candidates=list.Where(x=>x.Match==permit.Match).ToArray();
                if(generation==null || executor.Generation!=generation || candidates.Length!=1) return Failed(Failure.TargetChanged);
                var target=candidates[0];
                if(target.Details?.Privilege is not (Privilege.Standard or Privilege.Elevated))
                    return Failed(Failure.PermissionRequired);
                if(work.TryDispatch(0,true,()=>grants.Add(s.Grant,new(permit,window,target.Id,generation,
                    Environment.TickCount64+permit.Seconds*1000L))) is {} err) return Failed(err);
                return Done();
            }
            if(s.Action!=StepKind.Desktop || s.Operation is not {} op || op.Unsupported ||
                !grants.TryGetValue(s.Grant,out var entry) || entry.Outer!=window ||
                entry.Generation!=executor.Generation || entry.Remaining<=0 ||
                Permission.Required(op.Action) is not {} ability || !entry.Permit.Abilities.Contains(ability))
                return Failed(Failure.PermissionRequired);

            Task<Reply>? pending=null;
            if(work.TryDispatch(0,true,()=>
            {
                int ms=(int)Math.Min(Left(),entry.End-Environment.TickCount64);
                if(ms<=0) return;
                forwarded=true;
                pending=executor.StepAsync(entry.Generation,entry.Inner,op,new Deadline(ms),work.Token);
            }) is {} blocked) return Failed(blocked);
            if(pending==null) return Failed(Failure.Deadline);
            Reply reply;
            try { reply=await pending; }
            catch { grants.Remove(s.Grant); throw; }
            var result=reply.Result;
            if(Permission.Charge(result.Steps[0]) && --entry.Remaining==0) grants.Remove(s.Grant);
            var observed=result.Observed is {} w?w with {Id=window}:null;
            return new(result with { Scope=request.Scope,StopEpoch=request.StopEpoch,Observed=observed },reply.Content);
        }
        catch(OperationCanceledException) { return Failed(Failure.Cancelled); }
        catch(Exception) { return Failed(Failure.ExecutionFailed); }
        finally { if(entered) lane.Release(); }
    }
}
