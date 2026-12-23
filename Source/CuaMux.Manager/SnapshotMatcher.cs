using CuaMux.Contracts;

namespace CuaMux.Manager;

// Match only within an established pair of parents. Snapshot IDs and element tokens
// never identify a control across captures. Ambiguous parents stay grouped.
internal static class SnapshotMatcher
{
    internal sealed record Group(AxNode[] Before, AxNode[] After, string? MatchedBy=null, bool Uncertain=false);

    public static IEnumerable<Group> Match(AxTree old, AxTree current,AxNode? oldRoot=null,AxNode? newRoot=null)
    {
        static ILookup<string,AxNode> Children(AxTree tree)
        {
            var ids=tree.Nodes.Select(n=>n.Id).ToHashSet(StringComparer.Ordinal);
            return tree.Nodes.ToLookup(n=>n.Parent is {} p && ids.Contains(p) ? p : "");
        }
        var left=Children(old);
        var right=Children(current);
        var queue=new Queue<Group>();
        if(oldRoot!=null && newRoot!=null)
        {
            yield return new([oldRoot],[newRoot],"subtree");
            queue.Enqueue(new(left[oldRoot.Id].ToArray(),right[newRoot.Id].ToArray()));
        }
        else queue.Enqueue(new(left[""].ToArray(),right[""].ToArray()));
        while(queue.TryDequeue(out var siblings))
        {
            foreach(var match in Pair(siblings))
            {
                yield return match;
                var a=match.Before.SelectMany(n=>left[n.Id]).ToArray();
                var b=match.After.SelectMany(n=>right[n.Id]).ToArray();
                if(a.Length+b.Length>0) queue.Enqueue(new(a,b,Uncertain:match.Uncertain));
            }
        }
    }

    private static Dictionary<TKey,int> Unique<TKey>(AxNode[] nodes,Func<AxNode,TKey> key,
        Func<int,bool>? include=null) where TKey:notnull
    {
        var positions=new Dictionary<TKey,int>();
        for(int i=0;i<nodes.Length;i++)
        {
            if(include!=null && !include(i)) continue;
            var k=key(nodes[i]);
            if(!positions.TryAdd(k,i)) positions[k]=-1;
        }
        return positions;
    }

    private static (string Role,string Label) Label(AxNode n) => (n.Role,n.Protected?"":n.Name);
    private static bool Conflict(AxNode a,AxNode b) =>
        a.AutomationId!=null && b.AutomationId!=null && a.AutomationId!=b.AutomationId;

    private static IEnumerable<Group> Pair(Group siblings)
    {
        var a=siblings.Before;
        var b=siblings.After;
        var links=new (int Index,string? Method)[a.Length];
        var used=new bool[b.Length];
        void Link(int i,int j,string method)
        {
            links[i]=(j,method);
            used[j]=true;
        }
        void Anchor<TKey>(Func<AxNode,TKey> key,string method,Func<AxNode,bool> usable) where TKey:notnull
        {
            var old=Unique(a,key,i=>links[i].Method==null && usable(a[i]));
            var next=Unique(b,key,j=>!used[j] && usable(b[j]));
            foreach(var (k,i) in old)
                if(i>=0 && next.TryGetValue(k,out var j) && j>=0 && !Conflict(a[i],b[j])) Link(i,j,method);
        }
        if(!siblings.Uncertain && a.Length>0 && b.Length>0)
        {
            Anchor(n=>(n.Role,n.AutomationId!),"automationId",n=>!n.Protected && n.AutomationId!=null);
            Anchor(Label,"roleName",_=>true);
            if(links.Any(x=>x.Method==null) && used.Contains(false))
            {
                // A changed label needs both a unique local rectangle and a separate
                // matched neighbor. Never chain guesses or resolve duplicate labels by order.
                var labelsA=Unique(a,Label);
                var labelsB=Unique(b,Label);
                var boxesA=Unique(a,n=>(n.Role,n.Window));
                var boxesB=Unique(b,n=>(n.Role,n.Window));
                bool Adjacent(int i,int j) => i>=0 && i<a.Length && j>=0 && j<b.Length &&
                    links[i].Method is "automationId" or "roleName" && links[i].Index==j;
                static bool Reliable(AxNode n)=>!n.Protected && !n.NameMissing && !n.NameTruncated &&
                    !n.UpstreamTruncated && n.Name.Length>0;
                foreach(var (key,i) in boxesA)
                {
                    if(i<0 || links[i].Method!=null || key.Window is not {Width:>0,Height:>0} ||
                        !boxesB.TryGetValue(key,out var j) || j<0 || used[j] || Conflict(a[i],b[j]) ||
                        !Reliable(a[i]) || !Reliable(b[j]) || labelsA[Label(a[i])]<0 || labelsB[Label(b[j])]<0 ||
                        labelsB.ContainsKey(Label(a[i])) || labelsA.ContainsKey(Label(b[j]))) continue;
                    if(Adjacent(i-1,j-1) || Adjacent(i+1,j+1)) Link(i,j,"neighbor");
                }
            }
        }
        for(int i=0;i<a.Length;i++)
            if(links[i].Method is {} method) yield return new([a[i]],[b[links[i].Index]],method);

        var remaining=a.Where((_,i)=>links[i].Method==null).ToLookup(Label);
        var incoming=b.Where((_,j)=>!used[j]).ToLookup(Label);
        foreach(var key in remaining.Select(g=>g.Key).Union(incoming.Select(g=>g.Key)))
        {
            var before=remaining[key].ToArray();
            var after=incoming[key].ToArray();
            if(!siblings.Uncertain && before.Length==1 && after.Length==1 && Conflict(before[0],after[0]))
            {
                yield return new(before,[]);
                yield return new([],after);
            }
            else yield return new(before,after,Uncertain:siblings.Uncertain || before.Length>1 || after.Length>1);
        }
    }
}
