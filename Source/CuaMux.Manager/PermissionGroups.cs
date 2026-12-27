using System.Text.Json;
using CuaMux.Contracts;

namespace CuaMux.Manager;

internal sealed class PermissionGroups
{
    public static readonly string[] Basic=Enum.GetNames<Rights>().Where(s=>s!=nameof(Rights.None)).Append("Assist").ToArray();
    // Keep the original presets unchanged. Newly available operations are unassigned
    // until the user chooses groups, even on machines without a saved groups file.
    private static readonly string[] PresetSettings=SettingsPolicy.PermissionIds(1).ToArray();
    internal static readonly string[] Catalog=[..Basic,..PresetSettings,..SettingsPolicy.PermissionIds(2)];
    internal static bool Global(string key)=>GrantedItem.Global(key);
    private static PermissionGroup BuiltIn(string id,params string[] members)=>new(id,"",members);
    internal static GroupDocument Defaults()=>new(1,1,
        [BuiltIn("observe","Read","Gui"),
         BuiltIn("inspect",PresetSettings.Where(x=>x.StartsWith("read.")).ToArray()),
         BuiltIn("sessions","Sessions"),BuiltIn("runtime","Runtime"),BuiltIn("review","Review"),
         BuiltIn("safety","Stop"),BuiltIn("resume","Resume"),BuiltIn("assist","Assist"),
         BuiltIn("tune",PresetSettings.Where(x=>x.StartsWith("apply.")).ToArray()),
         BuiltIn("maintain",PresetSettings.Where(x=>x.StartsWith("save.")).ToArray())],
        [BuiltIn("viewer","observe"),BuiltIn("operator","observe","sessions"),
         BuiltIn("controller","observe","sessions","runtime","safety","resume"),BuiltIn("helper","observe","assist","inspect")],[],PermissionUpgrade.Version);
    public GroupDocument Current {get;private set;}
    private readonly string? path;
    private readonly SettingsStore? storage;
    public PanelGroups View=>new(Current,Defaults(),Catalog,PreviewVersion:1);

    internal PermissionGroups(SettingsStore? store)
    {
        storage=store;
        path=store==null?null:Path.Combine(store.Root,"Config","PermissionGroups.local.json");
        Current=Load();
    }

    private GroupDocument Load()
    {
        if(path==null || !File.Exists(path)) return Defaults();
        var file=new FileInfo(path);
        Protocol.Require(file.Length<=Protocol.MaxJson && !file.Attributes.HasFlag(FileAttributes.ReparsePoint),"INVALID_GROUPS");
        var doc=Wire.Decode<GroupDocument>(File.ReadAllBytes(path));
        CheckShape(doc);
        var current=PermissionUpgrade.Read(doc);
        Validate(current);
        return current;
    }

    private static void CheckShape(GroupDocument doc)
    {
        Protocol.Require(doc.Schema==1 && doc.Revision>0 && doc.Groups is {Length:<=64} &&
            doc.Profiles is {Length:<=64} && doc.Disabled!=null,"INVALID_GROUPS");
        var ids=new HashSet<string>();
        var defaults=Defaults();
        var builtIn=defaults.Groups.Concat(defaults.Profiles).Select(x=>x.Id).ToHashSet();
        foreach(var group in doc.Groups.Concat(doc.Profiles))
        {
            Protocol.Require(group!=null && group.Id is {Length:>0 and <=64} && group.Id!="disabled" &&
                group.Id.All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_') && ids.Add(group.Id) &&
                group.Name is {Length:<=64} && (builtIn.Contains(group.Id) || !string.IsNullOrWhiteSpace(group.Name)) &&
                !group.Name.Any(char.IsControl) && group.Members!=null &&
                group.Members.Distinct().Count()==group.Members.Length,"INVALID_GROUPS");
        }
        var keys=doc.Groups.SelectMany(x=>x.Members).Concat(doc.Disabled!).ToArray();
        static bool Key(string? value)=>value is {Length:>0 and <=128} &&
            value.All(c=>char.IsAsciiLetterOrDigit(c)||c is '.' or '_' or '-');
        var history=doc.Archived??[];
        var suggestions=doc.Suggestions??[];
        Protocol.Require(keys.All(Key) && keys.Length==keys.Distinct().Count() &&
            history.All(h=>h!=null && Key(h.Key) && (h.Disabled?h.Group==null:Key(h.Group))) &&
            history.Select(h=>h.Key).Distinct().Count()==history.Length && history.All(h=>!keys.Contains(h.Key)) &&
            suggestions.All(s=>s!=null && defaults.Groups.Any(g=>g.Id==s.Category) && doc.Groups.Any(g=>g.Id==s.Group)) &&
            suggestions.Select(s=>s.Category).Distinct().Count()==suggestions.Length &&
            (string.IsNullOrEmpty(doc.InitialProfile) || doc.Profiles.Any(p=>p.Id==doc.InitialProfile)) &&
            doc.Profiles.All(x=>x.Members.All(id=>doc.Groups.Any(g=>g.Id==id))),"INVALID_GROUPS");
    }

    internal static void Validate(GroupDocument doc)
    {
        CheckShape(doc);
        Protocol.Require(doc.CatalogVersion>=0 && doc.CatalogVersion<=PermissionUpgrade.Version &&
            doc.Groups.SelectMany(x=>x.Members).Concat(doc.Disabled).All(Catalog.Contains) &&
            !(doc.Archived??[]).Any(x=>Catalog.Contains(x.Key)),"INVALID_GROUPS");
    }

    internal static GrantedItem[] Resolve(GroupDocument doc,GroupGrant selection,long now,GrantedItem[]? existing=null)
    {
        var selected=selection.Scopes.Select(s=>s.Id).ToHashSet();
        Protocol.Require(selected.Count==selection.Scopes.Length && selected.Count!=0,"INVALID_GROUPS");
        if(selection.Profile!=null)
            Protocol.Require(doc.Profiles.Any(x=>x.Id==selection.Profile && selected.SetEquals(x.Members)),"GROUPS_CHANGED");
        var result=new List<GrantedItem>();
        foreach(var scope in selection.Scopes)
        {
            var group=doc.Groups.SingleOrDefault(g=>g.Id==scope.Id)??throw new ProtocolException("GROUPS_CHANGED");
            if(scope.Keep)
            {
                var retained=(existing??[]).Where(i=>i.Group==scope.Id).ToArray();
                Protocol.Require(selection.Adjust && retained.Length>0 && retained.All(i=>i.Until>now &&
                    group.Members.Contains(i.Key)),"ACCESS_CHANGED");
                result.AddRange(retained);
                continue;
            }
            Protocol.Require(!selection.Adjust || existing==null || !existing.Any(i=>i.Group==scope.Id),"ACCESS_CHANGED");
            Protocol.Require(group.Members.Length>0,"EMPTY_GROUP");
            foreach(var key in group.Members)
            {
                Protocol.Require(scope.Session==null || !Global(key),"SCOPE_DENIED");
                result.Add(new(key,group.Id,scope.Session,scope.Seconds is int seconds?now+seconds*1000L:long.MaxValue));
            }
        }
        Protocol.Require(result.Count>0,"EMPTY_GROUP");
        return result.ToArray();
    }

    // A profile update can never silently extend the time or scope of an active grant.
    internal static GrantedItem[] Reconcile(GroupDocument doc,Actor actor,bool expand,long now,GroupDocument? previous=null)=>
        GrantedItem.Project(doc,actor.Items.Where(x=>x.Until>now).ToArray(),actor.Profile,expand,previous);

    internal static Rights Available(GroupDocument doc)
    {
        Rights enabled=Rights.None;
        foreach(var key in doc.Groups.SelectMany(g=>g.Members))
            if(Enum.TryParse<Rights>(key,out var right)) enabled|=right;
        return enabled;
    }

    internal void Commit(GroupDocument draft,Action<Action>? finalize=null)
    {
        Protocol.Require(draft.Revision==Current.Revision,"GROUPS_CHANGED");
        Validate(draft);
        Protocol.Require(draft.CatalogVersion==Current.CatalogVersion &&
            (draft.Archived??[]).SequenceEqual(Current.Archived??[]),"GROUPS_CHANGED");
        var next=draft with {Revision=checked(draft.Revision+1),CatalogVersion=PermissionUpgrade.Version};
        var file=path??throw new ProtocolException("NO_CONFIG");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary=file+"."+Protocol.NewId()+".tmp";
        using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            try
            {
                var bytes=JsonSerializer.SerializeToUtf8Bytes(Wire.Value(next),new JsonSerializerOptions{WriteIndented=true});
                Protocol.Require(bytes.Length<=Protocol.MaxJson,"INVALID_GROUPS");
                output.Write(bytes);
                output.Flush(true);
            }
            catch {output.Dispose();File.Delete(temporary);throw;}
        }
        try
        {
            storage!.ReplaceWithRetry(()=>
            {
                Protocol.Require(JsonElement.DeepEquals(Wire.Value(Load()),Wire.Value(Current)),"GROUPS_CHANGED");
                void Replace()
                {
                    if(File.Exists(file)) File.Replace(temporary,file,null); else File.Move(temporary,file);
                    Current=next;
                }
                if(finalize==null) Replace(); else finalize(Replace);
            });
        }
        finally {if(File.Exists(temporary)) File.Delete(temporary);}
    }
}
