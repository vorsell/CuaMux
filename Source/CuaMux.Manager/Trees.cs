using System.Text.RegularExpressions;
using CuaMux.Contracts;

namespace CuaMux.Manager;

// Binding is the read boundary. Mutation invalidates write eligibility across the physical window.
internal sealed class Trees
{
    private sealed record Entry(Binding Binding, AxTree Tree, long Size,WindowInfo? Window,long now)
    {
        public long Used { get; set; }=now;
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

    public void Save(Binding b,AxTree tree,DesktopSettings cfg,long now=0)
    {
        var bytes=tree.Nodes.Sum(n=>512L+2L*(n.Name.Length+n.Role.Length+(n.Value?.Length??0)+
            (n.AutomationId?.Length??0))+(n.Actions?.Sum(action=>32L+2L*action.Length)??0));
        long cap=cfg.CacheMiB*1048576L;
        var protectedSize=items.Where(e=>e.Binding!=b && e.Binding.Snapshot==e.Tree.Id).Sum(e=>e.Size);
        Protocol.Require(bytes+protectedSize<=cap,"SNAPSHOT_CAPACITY");
        Invalidate(b.Window);
        while(items.Count(e=>e.Binding==b)>=cfg.Snapshots) items.Remove(items.First(e=>e.Binding==b));
        while(items.Sum(e=>e.Size)+bytes>cap)
            items.Remove(items.First(e=>e.Binding==b || e.Binding.Snapshot!=e.Tree.Id));
        items.Add(new(b,tree,bytes,b.Details,now));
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

    public void Expire(long now,int seconds)
    {
        if(seconds>0) items.RemoveAll(e=>e.Binding.Snapshot!=e.Tree.Id && e.Used+seconds*1000L<=now);
    }
    public object Remove(Binding b,ClientCommand q)
    {
        bool current=q.IncludeCurrent==true;
        if(q.Id!=null && q.Id==b.Snapshot && !current) throw new ProtocolException("CURRENT_SNAPSHOT");
        int removed=items.RemoveAll(e=>e.Binding==b && (q.Id==null || q.Id==e.Tree.Id) &&
            (current || b.Snapshot!=e.Tree.Id));
        Protocol.Require(q.Id==null || removed>0,"NO_SNAPSHOT");
        if(current && (q.Id==null || q.Id==b.Snapshot)) { b.Snapshot=null; b.Tree=null; }
        return new {removed,current=b.Snapshot};
    }
    private Entry Get(Binding b,string? id,long now)
    {
        var entry=items.Find(x=>x.Binding==b && x.Tree.Id==(id??b.Snapshot)) ?? throw new ProtocolException("NO_SNAPSHOT");
        entry.Used=now; items.Remove(entry); items.Add(entry);
        return entry;
    }
    public static object View(AxTree tree,bool actionable, ClientCommand cmd,FrameInfo? projection=null)
    {
        var selected=tree.Nodes.AsEnumerable();
        var byId=tree.Nodes.ToDictionary(n=>n.Id);
        if(cmd.Node!=null)
        {
            if(!byId.TryGetValue(cmd.Node,out var parent)) throw new ProtocolException("NO_NODE");
            var keep=new HashSet<string>{parent.Id};
            // Search includes the requested root. Browsing a node lists its children.
            selected=selected.Where(n=>n.Id==parent.Id ? cmd.Action==CommandKind.Find :
                n.Parent!=null && keep.Contains(n.Parent) && keep.Add(n.Id));
        }
        if(cmd.Depth is int depth)
        {
            int start=cmd.Node==null ? 0 : byId[cmd.Node].Depth+(cmd.Action==CommandKind.Find?0:1);
            selected=selected.Where(n=>n.Depth<=start+depth);
        }
        if(cmd.Role!=null) selected=selected.Where(n=>n.Role.Equals(cmd.Role,StringComparison.OrdinalIgnoreCase));
        if(cmd.Action==CommandKind.Find)
            selected=selected.Where(n=>Elements.Matches(n,cmd));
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
                    return Elements.MatchesText(n,cmd.Field,expression);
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
            var preview=Elements.Preview(n,projection);
            size+=Wire.Encode(preview).Length+1;
            if(!cmd.Paged && size>160000) break;
            counts[parent]=counts.GetValueOrDefault(parent)+1;
            page.Add(preview);
            cursor++;
        }
        return new { snapshotId=tree.Id, actionable, tree.Complete, total=tree.Nodes.Length, matches=hits.Length,
            offset,nodes=page,nextOffset=cursor<hits.Length?(int?)cursor:null };
    }
    public Func<object> Read(Binding b,ClientCommand q)=>Read(b,q,0,out _);
    public Func<object> Read(Binding b,ClientCommand q,long now,out Func<bool> valid)
    {
        valid=()=>true;
        if(q.Action==CommandKind.Snapshots)
        {
            var records=items.Where(e=>e.Binding==b).Select(e=>new {snapshotId=e.Tree.Id,current=e.Tree.Id==b.Snapshot,
                e.Actionable,e.Used,count=e.Tree.Nodes.Length,e.Tree.Complete}).ToArray();
            return ()=>records;
        }
        var current=Get(b,q.Id,now);
        var previous=q.Action==CommandKind.Diff?Get(b,q.Against,now):null;
        bool actionable=current.Actionable;
        var frame=q.Projection==null?null:b.Frame;
        if(q.Projection!=null)
            Protocol.Require(frame!=null && frame.Id==q.Projection && current.Window?.Bounds==frame.Window &&
                current.Window.Dpi==frame.Dpi,"STALE_FRAME");
        valid=()=>items.Contains(current) && (previous==null || items.Contains(previous)) &&
            current.Actionable==actionable && (frame==null || b.Frame==frame);
        if(q.Action==CommandKind.Element) return ()=>Elements.Detail(current.Tree,actionable,q,frame);
        if(previous==null) return ()=>View(current.Tree,actionable,q,frame);
        return ()=>Diff(previous.Tree,current.Tree,q);
    }
    internal static object Diff(AxTree old,AxTree current,ClientCommand q)=>SnapshotDiff.Compare(old,current,q);
}
