using CuaMux.Contracts;

namespace CuaMux.Manager;

internal static class SnapshotDiff
{
    private sealed record Field(string Name,object? Before,object? After);

    private static IEnumerable<Field> Differences(AxNode a,AxNode b)
    {
        // Do not put text from either side of a protected transition in a diff.
        if(!a.Protected && !b.Protected)
        {
            if(a.Name!=b.Name) yield return new("name",a.Name,b.Name);
            if(a.Value!=b.Value) yield return new("value",a.Value,b.Value);
            if(a.AutomationId!=b.AutomationId) yield return new("automationId",a.AutomationId,b.AutomationId);
            if((a.Actions==null)!=(b.Actions==null) || !SameSet(a.Actions,b.Actions))
                yield return new("actions",a.Actions,b.Actions);
        }
        if(!SameSet(a.States,b.States)) yield return new("states",a.States??[],b.States??[]);
        if(a.Enabled!=b.Enabled) yield return new("enabled",a.Enabled,b.Enabled);
        if(a.Actionable!=b.Actionable) yield return new("actionable",a.Actionable,b.Actionable);
        if(a.Protected!=b.Protected) yield return new("protected",a.Protected,b.Protected);
        if(a.NameMissing!=b.NameMissing) yield return new("nameMissing",a.NameMissing,b.NameMissing);
        if(a.NameTruncated!=b.NameTruncated) yield return new("nameTruncated",a.NameTruncated,b.NameTruncated);
        if(a.ValueTruncated!=b.ValueTruncated) yield return new("valueTruncated",a.ValueTruncated,b.ValueTruncated);
        if(a.UpstreamTruncated!=b.UpstreamTruncated) yield return new("upstreamTruncated",a.UpstreamTruncated,b.UpstreamTruncated);
        if(a.Screen!=b.Screen) yield return new("screen",a.Screen,b.Screen);
        if(a.Window!=b.Window) yield return new("window",a.Window,b.Window);
    }

    private static bool SameSet(string[]? a,string[]? b) => ReferenceEquals(a,b) ||
        (a??[]).ToHashSet(StringComparer.Ordinal).SetEquals(b??[]);

    private static object Preview(Field field)
    {
        bool clipped=false;
        object? Slice(object? value)
        {
            if(value is not string { Length:>256 } s) return value;
            clipped=true;
            return s[..(char.IsHighSurrogate(s[255])?255:256)];
        }
        // Explicit JSON null distinguishes a missing property from an empty string or list.
        return new {before=Wire.Value(Slice(field.Before)),after=Wire.Value(Slice(field.After)),
            clipped=clipped?(bool?)true:null};
    }

    private static string Path(AxNode node,Dictionary<string,AxNode> nodes)
    {
        string path="";
        for(int i=0;i<nodes.Count;i++)
        {
            string label=node.Protected?"":node.Name;
            path=$"/{node.Role}[{label.Length}]{label}"+path;
            if(path.Length>4096) return path[^(char.IsLowSurrogate(path[^4096])?4095:4096)..];
            if(node.Parent==null || !nodes.TryGetValue(node.Parent,out var parent)) break;
            node=parent;
        }
        return path;
    }

    internal static object Compare(AxTree old,AxTree current,ClientCommand q)
    {
        AxNode? fromRoot=null,toRoot=null;
        if(q.AgainstNode!=null)
        {
            fromRoot=old.Nodes.SingleOrDefault(n=>n.Id==q.AgainstNode) ?? throw new ProtocolException("NODE_NOT_FOUND");
            if(q.Node!=null)
                toRoot=current.Nodes.SingleOrDefault(n=>n.Id==q.Node) ?? throw new ProtocolException("NODE_NOT_FOUND");
            else
            {
                var pair=SnapshotMatcher.Match(old,current).FirstOrDefault(g=>g.Before.Any(n=>n.Id==fromRoot.Id));
                if(pair is not {Uncertain:false,MatchedBy:not null,After.Length:1})
                    return new {from=old.Id,to=current.Id,oldRoot=fromRoot.Id,ambiguous=true,
                        reason="SUBTREE_UNRESOLVED",total=0,changes=Array.Empty<object>()};
                toRoot=pair.After[0];
            }
        }
        bool paths=q.Paths==true && q.Summary!=true;
        var previous=paths?old.Nodes.ToDictionary(n=>n.Id):null;
        var latest=paths?current.Nodes.ToDictionary(n=>n.Id):null;
        var changes=new List<object>();
        var counts=new Dictionary<string,int>{{"added",0},{"removed",0},{"changed",0},{"ambiguous",0}};
        int total=0, size=0, count=Math.Min(q.Count??100,500);
        foreach(var group in SnapshotMatcher.Match(old,current,fromRoot,toRoot))
        {
            var a=group.Before;
            var b=group.After;
            Field[]? fields=null;
            if(group.MatchedBy!=null)
            {
                fields=Differences(a[0],b[0]).ToArray();
                if(fields.Length==0) continue;
            }
            else if(a.Length==b.Length && a.Zip(b).All(p=>!Differences(p.First,p.Second).Any())) continue;

            string kind=a.Length==0?"added":b.Length==0?"removed":"changed";
            bool uncertain=group.Uncertain || kind!="changed" && (old.Complete!=true || current.Complete!=true);
            string reported=uncertain?"ambiguous":kind;
            counts[reported]++;
            if(total++<q.Offset || q.Summary==true || changes.Count>=count || !q.Paged && size>=130000) continue;
            var change=new {kind=reported,candidate=uncertain?kind:null,
                before=a.Length==1?a[0].Id:null,after=b.Length==1?b[0].Id:null,left=a.Length,right=b.Length,
                geometryOnly=fields!=null && fields.All(f=>f.Name is "screen" or "window"),
                group.MatchedBy,fields=fields?.ToDictionary(f=>f.Name,Preview),
                path=!paths?null:b.Length>0?Path(b[0],latest!):Path(a[0],previous!)};
            if(!q.Paged) size+=Wire.Encode(change).Length+1;
            changes.Add(change);
        }
        return new {from=old.Id,to=current.Id,oldRoot=fromRoot?.Id,newRoot=toRoot?.Id,total,counts,changes,
            nextOffset=q.Summary!=true && q.Offset<total-changes.Count?(int?)(q.Offset+changes.Count):null};
    }
}
