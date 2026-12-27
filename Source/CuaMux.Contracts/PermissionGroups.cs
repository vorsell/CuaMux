using System.Text.Json.Serialization;

namespace CuaMux.Contracts;

// Permission IDs stay stable across translations. Unassigned operations cannot be granted.
public sealed record PermissionGroup(string Id,string Name,string[] Members);
public sealed record ArchivedPermission(string Key,string? Group=null,bool Disabled=false);
public sealed record GroupSuggestion(string Category,string Group);
public sealed record GroupDocument(int Schema,int Revision,PermissionGroup[] Groups,PermissionGroup[] Profiles,string[] Disabled,
    int CatalogVersion=0,ArchivedPermission[]? Archived=null,string? InitialProfile=null,GroupSuggestion[]? Suggestions=null);
public sealed record GroupScope(string Id,string? Session=null,int? Seconds=null,bool Keep=false);
// Null has a meaning for these required fields. Keep it on the wire so strict
// constructor binding can distinguish an explicit choice from a missing field.
public sealed record GroupGrant(
    [property:JsonIgnore(Condition=JsonIgnoreCondition.Never)] string? Profile,GroupScope[] Scopes,bool Adjust=false);
public sealed record AcceptedChange(string Actor,int Version);
public sealed record GrantedItem(string Key,string Group,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.Never)] string? Session,long Until)
{
    public static bool Global(string key)=>key is not ("Read" or "Sessions" or "Review" or "Gui");

    // Share the exact scope calculation between the panel preview and the authoritative commit.
    public static GrantedItem[] Project(GroupDocument doc,GrantedItem[] live,string? profile,bool expand,
        GroupDocument? previous=null)
    {
        var members=profile==null?null:doc.Profiles.FirstOrDefault(x=>x.Id==profile)?.Members??[];
        var before=previous?.Profiles.FirstOrDefault(x=>x.Id==profile)?.Members;
        var result=new List<GrantedItem>();
        if(live.Length==0) return [];
        foreach(var group in doc.Groups)
        {
            if(members!=null && !members.Contains(group.Id)) continue;
            var sources=live.Where(x=>x.Group==group.Id).ToArray();
            if(sources.Length==0)
            {
                if(before==null || before.Contains(group.Id) || !expand) continue;
                // Only genuinely new profile memberships can expand. Never resurrect expired grants.
                sources=live;
            }
            var scopes=sources.Select(x=>x.Session).OfType<string>().Distinct().ToArray();
            if(scopes.Length>1) continue;
            foreach(var key in group.Members)
            {
                var old=live.SingleOrDefault(x=>x.Key==key);
                if(old==null && !expand) continue;
                var scope=scopes.FirstOrDefault()??old?.Session;
                if(scope!=null && (Global(key) || old?.Session!=null && old.Session!=scope)) continue;
                long until=old?.Group==group.Id?old.Until:Math.Min(old?.Until??long.MaxValue,sources.Min(x=>x.Until));
                result.Add(new(key,group.Id,scope,until));
            }
        }
        return result.ToArray();
    }
}
public sealed record PanelGroups(GroupDocument Document,GroupDocument Defaults,string[] Catalog,int PreviewVersion=0);
public sealed record PanelGuide(string Id,string Page,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.Never)] string? Setting);
