using System.Text.RegularExpressions;
using CuaMux.Contracts;

namespace CuaMux.Manager;

// Search the retained text. The preview and text slices never replace the retained value.
internal static class Elements
{
    private static int End(string s,int offset,int count)
    {
        int end=offset+Math.Min(count,s.Length-offset);
        if (end<s.Length && char.IsLowSurrogate(s[end])) end += end==offset+1 ? 1 : -1;
        return end;
    }

    public static AxNode Preview(AxNode n,FrameInfo? frame=null)
    {
        if(frame!=null) n=n with {Screenshot=FrameGeometry.Project(frame,n.Window)};
        if (n.Protected) return n with {Name="",Value=null,AutomationId=null,Actions=null};
        return n with {Name=n.Name[..End(n.Name,0,1024)],
            NameLength=n.Name.Length>1024?n.Name.Length:null,ValueLength=n.Value?.Length>1024?n.Value.Length:null,
            Value=n.Value is {} v?v[..End(v,0,1024)]:null};
    }

    public static bool MatchesText(AxNode node,string? field,Regex expression) =>
        !node.Protected && (field switch
        {
            "automationId"=>node.AutomationId is {} id && expression.IsMatch(id),
            "actions"=>node.Actions?.Any(action=>expression.IsMatch(action))==true,
            "name"=>!node.NameMissing && expression.IsMatch(node.Name),
            "value"=>node.Value is {} value && expression.IsMatch(value),
            null=>expression.IsMatch(node.Name) || expression.IsMatch(node.Value??""),
            _=>false
        });

    public static bool Matches(AxNode node,ClientCommand q)
    {
        var compare=q.CaseSensitive?StringComparison.Ordinal:StringComparison.OrdinalIgnoreCase;
        if (q.ExactName!=null && (node.Protected || node.NameMissing || node.NameTruncated ||
            node.UpstreamTruncated || !node.Name.Equals(q.ExactName,compare))) return false;
        if (q.ExactValue!=null && (node.Protected || node.ValueTruncated || node.UpstreamTruncated ||
            !string.Equals(node.Value,q.ExactValue,compare))) return false;
        if (q.AutomationId!=null && (node.Protected || !string.Equals(node.AutomationId,q.AutomationId,compare))) return false;
        if (q.Actions!=null && (node.Protected || node.Actions==null ||
            !q.Actions.All(action=>node.Actions.Any(actual=>actual.Equals(action,compare))))) return false;
        if (q.Interactive is {} interactive && node.Actionable!=interactive) return false;
        return q.States==null || q.States.All(state=>state switch
        {
            "enabled"=>node.Enabled,
            "disabled"=>!node.Enabled,
            _=>node.States?.Contains(state)==true
        });
    }

    public static object Detail(AxTree tree,bool actionable,ClientCommand q,FrameInfo? frame=null)
    {
        var byId=tree.Nodes.ToDictionary(n=>n.Id);
        if(!byId.TryGetValue(q.Element!,out var node)) throw new ProtocolException("NO_NODE");
        if(q.Field==null)
        {
            var path=new List<string>();
            var visited=new HashSet<string>{node.Id};
            var cursor=node;
            while(cursor.Parent is {} parent && byId.TryGetValue(parent,out var ancestor) && visited.Add(parent))
            {
                path.Add(parent);
                cursor=ancestor;
            }
            path.Reverse();
            return new {snapshotId=tree.Id,actionable=actionable && node.Actionable,tree.Complete,
                node=Preview(node,frame),path,pathComplete=cursor.Parent==null,
                nameLength=node.Protected || node.NameMissing?(int?)null:node.Name.Length,
                valueLength=node.Protected?null:node.Value?.Length};
        }
        if(node.Protected) throw new ProtocolException("PROTECTED_FIELD");
        var text=q.Field=="name" ? (node.NameMissing?null:node.Name) : node.Value;
        bool truncated=q.Field=="name"?node.NameTruncated:node.ValueTruncated;
        if(text==null) return new {snapshotId=tree.Id,node.Id,q.Field,available=false,reason="missing"};
        Protocol.Require(q.Offset<=text.Length && (q.Offset==text.Length || !char.IsLowSurrogate(text[q.Offset])),
            "INVALID_OFFSET");
        int end=End(text,q.Offset,Math.Min(q.Count??1024,4096));
        return new {snapshotId=tree.Id,node.Id,q.Field,available=true,q.Offset,text=text[q.Offset..end],
            length=text.Length,nextOffset=end<text.Length?(int?)end:null,
            truncated, node.UpstreamTruncated, tree.Complete};
    }
}
