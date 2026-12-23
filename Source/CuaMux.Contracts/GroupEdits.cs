namespace CuaMux.Contracts;

// Pure preview operations. Only the Manager validates and commits a resulting draft.
public static class GroupEdits
{
    public static string[] Pending(GroupDocument doc,IEnumerable<string> keys)=>
        keys.Except(doc.Groups.SelectMany(g=>g.Members)).Except(doc.Disabled).ToArray();

    public static string? Recommend(GroupDocument doc,GroupDocument defaults,string key)
    {
        // Recommendations are opt-in. They must never expand the built-in grants.
        var category=defaults.Groups.FirstOrDefault(g=>g.Members.Contains(key))?.Id ??
            key.Split('.',2)[0] switch {"read"=>"inspect","apply"=>"tune","save"=>"maintain",_=>null};
        if(category==null) return null;
        var destination=doc.Suggestions?.FirstOrDefault(x=>x.Category==category)?.Group??category;
        return doc.Groups.Any(g=>g.Id==destination)?destination:null;
    }

    // null means explicitly disabled. A missing recommendation is left pending.
    public static GroupDocument Batch(GroupDocument doc,GroupDocument defaults,IEnumerable<string> keys,
        string? destination,bool recommended=false,IEnumerable<string>? catalog=null)
    {
        var pending=Pending(doc,catalog??defaults.Groups.SelectMany(g=>g.Members)).ToHashSet();
        var changes=keys.Distinct().ToArray();
        Protocol.Require(changes.All(pending.Contains) &&
            (destination==null || doc.Groups.Any(g=>g.Id==destination)),"GROUPS_CHANGED");
        var to=changes.ToLookup(k=>recommended?Recommend(doc,defaults,k):destination);
        return doc with
        {
            Groups=doc.Groups.Select(g=>g with {Members=[..g.Members,..to[g.Id]]}).ToArray(),
            Disabled=recommended?doc.Disabled:[..doc.Disabled,..to[null]]
        };
    }

    // Only move the exact leaf keys shown in the preview. Other groups, filtered
    // columns and pending decisions are unaffected by a partial selection.
    public static GroupDocument Move(GroupDocument doc,IEnumerable<string> keys,string? destination)
    {
        var change=keys.ToHashSet(StringComparer.Ordinal);
        Protocol.Require(destination==null || doc.Groups.Any(g=>g.Id==destination),"GROUPS_CHANGED");
        string[] Place(string[] current,bool add)=>add ? current.Union(change).ToArray() : current.Except(change).ToArray();
        return doc with
        {
            Groups=doc.Groups.Select(g=>g with {Members=Place(g.Members,g.Id==destination)}).ToArray(),
            Disabled=Place(doc.Disabled,destination==null)
        };
    }

    public static GroupDocument Remove(GroupDocument doc,string id,bool profile)
    {
        if(profile) return doc with
        {
            Profiles=doc.Profiles.Where(g=>g.Id!=id).ToArray(),
            // An empty selection explicitly disables automatic grants. Never fall back to broader rights.
            InitialProfile=doc.InitialProfile==id?"":doc.InitialProfile
        };
        var removed=doc.Groups.Single(g=>g.Id==id);
        return doc with
        {
            Groups=doc.Groups.Where(g=>g.Id!=id).ToArray(),Disabled=[..doc.Disabled,..removed.Members],
            Profiles=doc.Profiles.Select(p=>p with {Members=p.Members.Where(k=>k!=id).ToArray()}).ToArray(),
            Suggestions=doc.Suggestions?.Where(s=>s.Group!=id).ToArray()
        };
    }
}
