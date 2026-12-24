using CuaMux.Contracts;

namespace CuaMux.Panel.Core;

// The matrix is a projection of the draft. Each visible cell carries the exact
// permission IDs it will edit, including while filtering or showing pending items.
public sealed record PermissionColumn(string Id,string Section,string Band,string Caption,
    string[] Keys,string? Category=null,bool Detail=false)
{
    public string Title=>string.Join(" · ",new[]{Section,Band,Caption}.Where(x=>x.Length>0));
    public string Mark(HashSet<string> members)
    {
        int count=Keys.Count(members.Contains);
        return count==0?"—":count==Keys.Length?"✓":$"{count}/{Keys.Length}";
    }
}

public static class PermissionMatrix
{
    private static readonly string[] Categories=["appearance","runtime","behavior","data","safety","identity"];
    private static readonly string[] Verbs=["read","apply","save"];

    public static PermissionColumn[] Columns(PanelGroups panel,GroupDocument doc,SettingInfo[] fields,
        Func<string,string> t,bool profiles,string search,bool pending,IReadOnlySet<string> expanded)
    {
        string term=search.Trim();
        bool Matches(string text)=>text.Contains(term,StringComparison.OrdinalIgnoreCase);
        var list=new List<PermissionColumn>();
        if(profiles)
        {
            foreach(var group in doc.Groups)
            {
                string name=group.Name.Length==0?t("preset."+group.Id):group.Name;
                if(Matches(name)) list.Add(new(group.Id,"","",name,[group.Id]));
            }
            return list.ToArray();
        }
        var visible=(pending?GroupEdits.Pending(doc,panel.Catalog):panel.Catalog).ToHashSet();
        foreach(string key in panel.Catalog.Where(k=>!k.Contains('.') && visible.Contains(k)))
            if(Matches(key+" "+t(key))) list.Add(new(key,t("actionPermissions"),"",t(key),[key]));
        var byCategory=fields.ToLookup(f=>f.Category);
        foreach(string category in Categories)
        {
            string label=t("category."+category);
            var items=byCategory[category];
            bool detail=expanded.Contains(category) || term.Length>0;
            string section=t("settingPermissions");
            bool Include(SettingInfo f,string verb)=>visible.Contains(verb+"."+f.Key) &&
                (term.Length==0 || Matches(label) || Matches(verb+"."+f.Key) ||
                    Matches(t("opt."+f.Key)) || Matches(t("cap."+verb)));
            if(!detail)
            {
                foreach(string verb in Verbs)
                {
                    string[] keys=items.Where(f=>Include(f,verb)).Select(f=>verb+"."+f.Key).ToArray();
                    if(keys.Length>0) list.Add(new(category+":"+verb,section,label,t("cap."+verb),keys,category));
                }
                continue;
            }
            foreach(var field in items)
            {
                string name=t("opt."+field.Key);
                if(!field.Delegable) name+=" · "+t("ownerWrites");
                else if(field.Effect==SettingEffect.Restart) name+=" · "+t("restartField");
                foreach(string verb in Verbs.Where(v=>Include(field,v)))
                {
                    string key=verb+"."+field.Key;
                    list.Add(new(key,section+" · "+label,name,t("cap."+verb),[key],category,true));
                }
            }
        }
        return list.ToArray();
    }

    public static int HeaderLeft(int start,int end,int viewStart,int viewEnd,int width)
    {
        int left=Math.Max(start,viewStart),right=Math.Min(end,viewEnd);
        int anchor=start<=viewStart && end>=viewEnd?left+(right-left-width)/2:start+(end-start-width)/2;
        return Math.Clamp(anchor,left,Math.Max(left,right-width));
    }
}
