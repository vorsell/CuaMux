using System.Text.RegularExpressions;
using CuaMux.Contracts;

namespace CuaMux.Manager;

// Binding is the read boundary. Mutation invalidates write eligibility across the physical window.
internal sealed class Trees
{
    private sealed record Entry(Binding Binding, AxTree Tree, long Size)
    {
        public bool Actionable { get; set; } = true;
    }
    private readonly List<Entry> items = [];

    public static AxSummary Describe(AxTree tree)
    {
        if(tree.Nodes.Length==0) return new("empty","none",0,tree.Complete);
        var byId=tree.Nodes.ToDictionary(n=>n.Id);
        bool Chrome(AxNode n)
        {
            for (int i=0;i<64;i++)
            {
                if(n.Role.Equals("TitleBar",StringComparison.OrdinalIgnoreCase) ||
                    n.Role.Equals("title_bar",StringComparison.OrdinalIgnoreCase)) return true;
                if(n.Parent==null || !byId.TryGetValue(n.Parent,out var parent)) return false;
                n=parent;
            }
            return false;
        }
        var content=tree.Nodes.Where(n=>!n.Role.Equals("window",StringComparison.OrdinalIgnoreCase) && !Chrome(n)).ToArray();
        if(tree.Nodes.Any(Chrome) && content.All(n=>n.Role.Equals("button",StringComparison.OrdinalIgnoreCase) &&
            n.Window is { Y: >= -8 and <= 12, Height:>0 and <=64 } &&
            n.Name is "最小化" or "最大化" or "关闭" or "还原" or "Minimize" or "Maximize" or "Restore" or "Close"))
            return new("limited","window",tree.Nodes.Length,tree.Complete);
        if(content.Length==0) return new("limited","window",tree.Nodes.Length,tree.Complete);
        return new("available",content.Any(n=>n.Actionable)?"interactive":"content",tree.Nodes.Length,tree.Complete);
    }

    public void Invalidate(string window)
    {
        foreach (var item in items.Where(e=>e.Binding.Window==window)) item.Actionable=false;
    }
    public void Forget(Binding binding) => items.RemoveAll(e=>e.Binding==binding);

    public void Save(Binding b,AxTree tree,DesktopSettings cfg)
    {
        var bytes=tree.Nodes.Sum(n=>384L+2L*(n.Name.Length+n.Role.Length+(n.Value?.Length??0)));
        long cap=cfg.CacheMiB*1048576L;
        var protectedSize=items.Where(e=>e.Binding!=b && e.Binding.Snapshot==e.Tree.Id).Sum(e=>e.Size);
        Protocol.Require(bytes+protectedSize<=cap,"SNAPSHOT_CAPACITY");
        Invalidate(b.Window);
        while(items.Count(e=>e.Binding==b)>=cfg.Snapshots) items.Remove(items.First(e=>e.Binding==b));
        while(items.Sum(e=>e.Size)+bytes>cap)
            items.Remove(items.First(e=>e.Binding==b || e.Binding.Snapshot!=e.Tree.Id));
        items.Add(new(b,tree,bytes));
        b.Snapshot=tree.Id;
    }

    public void Check(Binding b,ClientStep step)
    {
        if(step.Snapshot!=null)
        {
            var entry=items.FirstOrDefault(e=>e.Binding==b && e.Tree.Id==step.Snapshot);
            Protocol.Require(entry is { Actionable:true } && entry.Tree.Nodes.Any(n=>n.Id==step.Element && n.Actionable),
                "STALE_REFERENCE");
        }
        if(step.Frame!=null) Protocol.Require(b.Frame?.Id==step.Frame,"STALE_FRAME");
    }

    private Entry Get(Binding b,string? id)
    {
        var entry=items.Find(x=>x.Binding==b && x.Tree.Id==(id??b.Snapshot)) ?? throw new ProtocolException("NO_SNAPSHOT");
        items.Remove(entry); items.Add(entry);
        return entry;
    }
    public static object View(AxTree tree,bool actionable, ClientCommand cmd)
    {
        var selected=tree.Nodes.AsEnumerable();
        var byId=tree.Nodes.ToDictionary(n=>n.Id);
        if(cmd.Node!=null)
        {
            if(!byId.TryGetValue(cmd.Node,out var parent)) throw new ProtocolException("NO_NODE");
            var keep=new HashSet<string>{parent.Id};
            selected=selected.Where(n=>n.Parent!=null && keep.Contains(n.Parent) && keep.Add(n.Id));
        }
        if(cmd.Depth is int depth)
        {
            int start=cmd.Node==null ? 0 : byId[cmd.Node].Depth+1;
            selected=selected.Where(n=>n.Depth<=start+depth);
        }
        if(cmd.Role!=null) selected=selected.Where(n=>n.Role.Equals(cmd.Role,StringComparison.OrdinalIgnoreCase));
        if(cmd.Search!=null)
        {
            try
            {
                var expression=new Regex(cmd.Regex?cmd.Search:Regex.Escape(cmd.Search),
                    RegexOptions.CultureInvariant|(cmd.CaseSensitive?RegexOptions.None:RegexOptions.IgnoreCase),
                    TimeSpan.FromMilliseconds(100));
                var start=Environment.TickCount64;
                selected=selected.Where(n=>
                {
                    Protocol.Require(Environment.TickCount64-start<500,"SEARCH_TIMEOUT");
                    return expression.IsMatch(n.Name) || expression.IsMatch(n.Value??"");
                }).ToArray();
            }
            catch(RegexMatchTimeoutException){ throw new ProtocolException("SEARCH_TIMEOUT"); }
            catch(ArgumentException){ throw new ProtocolException("INVALID_REGEX"); }
        }
        var hits=selected.ToArray();
        int offset=cmd.Offset, take=Math.Min(cmd.Count??80,cmd.Paged?3000:150);
        var counts=new Dictionary<string,int>();
        var page=new List<AxNode>();
        int size=0, cursor=offset;
        foreach(var n in hits.Skip(offset))
        {
            var parent=n.Parent??"";
            if(page.Count>=take || cmd.MaxChildren!=null && counts.GetValueOrDefault(parent)>=cmd.MaxChildren) break;
            size+=Wire.Encode(n).Length+1;
            if(!cmd.Paged && size>160000) break;
            counts[parent]=counts.GetValueOrDefault(parent)+1;
            page.Add(n);
            cursor++;
        }
        return new { snapshotId=tree.Id, actionable, tree.Complete, total=tree.Nodes.Length, matches=hits.Length,
            offset,nodes=page,nextOffset=cursor<hits.Length?(int?)cursor:null };
    }
    public Func<object> Read(Binding b,ClientCommand q)
    {
        if(q.Action==CommandKind.Snapshots)
        {
            var records=items.Where(e=>e.Binding==b).Select(e=>new {snapshotId=e.Tree.Id,current=e.Tree.Id==b.Snapshot,
                e.Actionable,count=e.Tree.Nodes.Length,e.Tree.Complete}).ToArray();
            return ()=>records;
        }
        var current=Get(b,q.Id);
        bool actionable=current.Actionable;
        if(q.Action!=CommandKind.Diff) return ()=>View(current.Tree,actionable,q);
        var previous=Get(b,q.Against);
        return ()=>Diff(previous.Tree,current.Tree,q);
    }

    internal static object Diff(AxTree old,AxTree current,ClientCommand q)
    {
        // No node token is assumed stable. Duplicate semantic paths remain candidates.
        static Dictionary<string,AxNode[]> Group(AxTree t)
        {
            var paths=new Dictionary<string,string>();
            return t.Nodes.GroupBy(n=>
            {
                var parent=n.Parent==null?"":paths.GetValueOrDefault(n.Parent,"?");
                var path=parent+"/"+n.Role+"["+n.Name.Length+"]"+n.Name;
                paths[n.Id]=path.Length>4096 ? path[^4096..] : path;
                return paths[n.Id];
            }).ToDictionary(g=>g.Key,g=>g.ToArray());
        }
        var before=Group(old); var after=Group(current);
        var changes=new List<object>();
        foreach(var key in before.Keys.Union(after.Keys))
        {
            var a=before.GetValueOrDefault(key,[]);
            var b=after.GetValueOrDefault(key,[]);
            if(a.Length==b.Length && a.Zip(b).All(p=>p.First.Value==p.Second.Value &&
                p.First.Enabled==p.Second.Enabled && p.First.Screen==p.Second.Screen)) continue;
            string kind=a.Length==0?"added":b.Length==0?"removed":"changed";
            bool uncertain=a.Length>1 || b.Length>1 || kind!="changed" && (old.Complete!=true || current.Complete!=true);
            changes.Add(new {kind=uncertain?"ambiguous":kind,candidate=uncertain?kind:null,
                before=a.FirstOrDefault()?.Id,after=b.FirstOrDefault()?.Id,left=a.Length,right=b.Length});
        }
        int count=Math.Min(q.Count??100,500);
        return new {from=old.Id,to=current.Id,total=changes.Count,changes=changes.Skip(q.Offset).Take(count),
            nextOffset=q.Offset<(long)changes.Count-count?(int?)(q.Offset+count):null};
    }
}
