using System.Security.Cryptography;
using System.Text;
using CuaMux.Contracts;

namespace CuaMux.Manager;

internal static class OperationPolicy
{
    private static string Key(ActionKind kind)=>System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());
    private static string Category(ActionKind kind)=>kind switch
    {
        ActionKind.Activate or ActionKind.Minimize or ActionKind.Maximize or ActionKind.Restore or
            ActionKind.Move or ActionKind.Resize or ActionKind.Close=>"windows",
        ActionKind.Capture or ActionKind.Tree or ActionKind.Probe or ActionKind.Wait or ActionKind.WaitChange or
            ActionKind.WaitStable or ActionKind.WaitFocus or ActionKind.WaitPointerInside=>"observe",
        _=>"input"
    };
    internal static readonly string[] Keys=["windows","observe","input","management","stop","stopNow",..Enum.GetValues<ActionKind>().Select(Key)];
    internal static void Validate(Dictionary<string,ActionPolicy> rules) =>
        Protocol.Require(rules.All(x=>Keys.Contains(x.Key) && Enum.IsDefined(x.Value)),"INVALID_CONFIG");

    public static ActionPolicy Pick(Settings settings,ClientStep[] steps,bool immediate=false)
    {
        var rules=settings.OperationRules;
        ActionPolicy Get(string key,string group) =>
            rules!=null && (rules.TryGetValue(key,out var value) || rules.TryGetValue(group,out value))
                ? value : key=="close" && settings.Requests.Operation==ActionPolicy.Direct
                    ? ActionPolicy.TwoStep : settings.Requests.Operation;
        if(steps.Length!=0) return steps.Max(x=>Get(Key(x.Action),Category(x.Action)));
        return immediate && rules!=null && rules.TryGetValue("stopNow",out var now) ? now : Get("stop","management");
    }

    public static string Digest(ClientCommand q)
    {
        var stable=q with { Approval=null, TimeoutMs=15000, ExpiresAtMs=null };
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Wire.Value(stable).GetRawText())));
    }
}

public sealed partial class Coordinator
{
    private Packet? Authorize(Caller caller,Binding? binding,ClientCommand request,ClientStep[] steps,out Ticket? ticket)
    {
        ticket=null;
        var policy=OperationPolicy.Pick(cfg,steps,request.Now==true);
        Protocol.Require(policy!=ActionPolicy.Deny,"ACTION_DENIED");
        if(policy==ActionPolicy.Direct && request.Approval==null) return null;
        var digest=OperationPolicy.Digest(request with {Session=binding?.Id??request.Session});
        if(request.Approval==null)
        {
            string description=steps.Length==0 ? (request.Now==true?"StopNow":"Stop") : string.Join(" → ",steps.Select(s=>s.Action));
            var pending=approvals.Operation(caller,binding,description,digest,policy,Now,cfg.Requests.TimeoutSeconds);
            approvals.Sweep(cfg,Now);
            return new(new ClientReply(false,"APPROVAL_REQUIRED",Wire.Value(pending.Summary(Now))));
        }
        var t=approvals.Get(request.Approval);
        Protocol.Require(t.Kind==ApprovalKind.Operation && t.Session==binding && t.Owner.Key==caller.Key &&
            t.Required==policy && t.Fingerprint==digest && !t.Submitted && t.OwnerVersion==caller.Actor.Access.Version &&
            t.State==Decision.Active && t.Until>Now && t.Remaining>0,"APPROVAL_INVALID");
        ticket=t;
        return null;
    }

    private void UseDecision(Caller caller,Ticket? ticket,string? id)
    {
        if(ticket!=null) ticket.Submitted=true;
        journal.Write(new(Now,"Operation","Authorized",caller.Id,ticket?.Session?.Id,id??ticket?.Id,
            Source:ticket!=null?"Approval":"Policy"));
    }
}
