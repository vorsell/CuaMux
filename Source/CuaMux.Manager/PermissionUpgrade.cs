using CuaMux.Contracts;

namespace CuaMux.Manager;

// Each release adds one entry. Only equivalences explicitly verified by the maintainer
// may inherit a decision, including each branch of a split. New powers have no mapping.
internal sealed record EquivalentPermission(string Key,params string[] Sources);
internal sealed record PermissionRelease(int Version,string[] Added,string[] Retired,EquivalentPermission[] Safe);
internal static class PermissionUpgrade
{
    // Version 1 is the first recorded 0.5.1 catalog. Files without a version use that baseline.
    private static readonly PermissionRelease[] Releases=[
        new(2,SettingsPolicy.PermissionIds(2).ToArray(),[],[])
    ];
    public static int Version=>1+Releases.Length;
    public static GroupDocument Read(GroupDocument source)=>Project(source,PermissionGroups.Catalog,Releases);

    // Keep CatalogVersion unchanged until commit. Do not mutate the document, write on
    // startup, consult a display name or infer a replacement from similar spelling.
    internal static GroupDocument Project(GroupDocument source,string[] catalog,PermissionRelease[] releases)
    {
        int start=Math.Max(1,source.CatalogVersion);
        Protocol.Require(source.CatalogVersion>=0 && start<=1+releases.Length,"CATALOG_VERSION");
        var owners=source.Groups.SelectMany(g=>g.Members.Select(k=>(Key:k,Group:g.Id)))
            .ToDictionary(x=>x.Key,x=>(string?)x.Group);
        foreach(string key in source.Disabled) owners.Add(key,null);
        var archived=(source.Archived??[]).ToDictionary(x=>x.Key);
        void Retire(string key)
        {
            if(owners.Remove(key,out var group))
                archived[key]=new(key,group,group==null);
        }
        var introduced=new HashSet<string>();
        var retired=new HashSet<string>();
        for(int i=0;i<releases.Length;i++)
        {
            var release=releases[i];
            Protocol.Require(release.Version==i+2 && release.Added.All(k=>!retired.Contains(k) && introduced.Add(k)) &&
                release.Retired.All(k=>!release.Added.Contains(k) && retired.Add(k)) &&
                release.Safe.Select(x=>x.Key).Distinct().Count()==release.Safe.Length &&
                release.Safe.All(x=>release.Added.Contains(x.Key) && x.Sources.Length>0 &&
                    x.Sources.All(release.Retired.Contains)),"INVALID_CATALOG");
            if(release.Version<=start) continue;
            foreach(string key in release.Added) owners.Remove(key);
            foreach(var entry in release.Safe)
            {
                if(!entry.Sources.All(owners.ContainsKey)) continue;
                var previous=entry.Sources.Select(k=>owners[k]).Distinct().ToArray();
                if(previous.Length==1) owners[entry.Key]=previous[0];
            }
            foreach(string key in release.Retired) Retire(key);
        }
        Protocol.Require(!catalog.Any(retired.Contains) && introduced.Except(retired).All(catalog.Contains),"INVALID_CATALOG");
        foreach(string id in owners.Keys.Except(catalog).ToArray()) Retire(id);
        // An archived key must never be reused as a new permission.
        Protocol.Require(!archived.Keys.Any(catalog.Contains),"INVALID_GROUPS");
        return source with
        {
            Groups=source.Groups.Select(g=>g with { Members=owners.Where(x=>x.Value==g.Id).Select(x=>x.Key).ToArray() }).ToArray(),
            Disabled=owners.Where(x=>x.Value==null).Select(x=>x.Key).ToArray(),
            Archived=archived.Count==0?null:archived.Values.ToArray()
        };
    }
}
