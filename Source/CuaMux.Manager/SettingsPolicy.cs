using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using static CuaMux.Contracts.SettingEffect;
using static CuaMux.Contracts.SettingKind;

namespace CuaMux.Manager;

// The same allowlist drives display, patch validation and reload. Never bind arbitrary
// JSON paths from panel input, and never promote a restart-only value into a live service.
internal static class SettingsPolicy
{
    private sealed record Field(string Key,string Tab,string Group,int Order,SettingKind Kind,SettingEffect Effect,
        JsonElement Default,string Category,string Access,int PermissionVersion,string[]? Choices=null,int? Min=null,int? Max=null);
    private static readonly Field[] fields=LoadCatalog();
    private static Field[] LoadCatalog()
    {
        using var stream=typeof(SettingsPolicy).Assembly.GetManifestResourceStream("SettingsCatalog.json")!;
        using var bytes=new MemoryStream();
        stream.CopyTo(bytes);
        var list=Wire.Decode<Field[]>(bytes.ToArray()).OrderBy(f=>f.Order).ToArray();
        var defaults=Object(new());
        foreach(var item in list)
        {
            var (parent,key)=Locate(defaults,item.Key);
            if(!JsonNode.DeepEquals(parent[key],JsonNode.Parse(item.Default.GetRawText())) ||
                item.Tab is not ("general" or "sessions" or "actions" or "approvals" or "alerts" or "storage") ||
                item.Category is not ("appearance" or "runtime" or "behavior" or "data" or "safety" or "identity") ||
                item.PermissionVersion is <1 or >2 || item.Access is not ("user" or "read" or "delegate"))
                throw new InvalidDataException($"Invalid setting definition {item.Key}");
        }
        return list;
    }

    // A field's category controls presentation only. Capability IDs and release boundaries
    // remain independent of names, translations and the order of the settings pages.
    internal static IEnumerable<string> PermissionIds(int version)
    {
        foreach(var f in fields.Where(f=>f.PermissionVersion==version && f.Access!="user"))
        {
            yield return "read."+f.Key;
            if(f.Access!="delegate") continue;
            if(f.Effect!=Restart) yield return "apply."+f.Key;
            yield return "save."+f.Key;
        }
    }
    internal static bool CanRead(string key)=>byKey.TryGetValue(key,out var f) && f.Access is "read" or "delegate";
    internal static bool CanWrite(string key,bool live)=>byKey.TryGetValue(key,out var f) &&
        f.Access=="delegate" && (!live || f.Effect!=Restart);
    private static readonly Dictionary<string,Field> byKey=fields.ToDictionary(x=>x.Key);
    internal static JsonObject Object(Settings settings)=>JsonNode.Parse(Wire.Encode(settings))!.AsObject();
    private static readonly JsonObject defaults=Object(new());

    private static (JsonObject Parent,string Name) Locate(JsonObject data,string key)
    {
        var parts=key.Split('.');
        for(int i=0;i<parts.Length-1;i++) data=data[parts[i]]!.AsObject();
        return (data,parts[^1]);
    }
    private static string Read(JsonObject data,Field field)
    {
        var (parent,name)=Locate(data,field.Key);
        return parent[name] switch
        {
            null=>field.Kind==Rules?"{}":"",
            JsonArray a=>string.Join(",",a.Select(x=>x!.GetValue<string>())),
            JsonValue v when v.GetValueKind()==JsonValueKind.String=>v.GetValue<string>(),
            var other=>other.ToJsonString()
        };
    }

    internal static SettingInfo[] Describe(Settings saved,Settings current)
    {
        var disk=Object(saved);var live=Object(current);
        return fields.Select(f=>new SettingInfo(f.Key,f.Group,f.Kind,f.Effect,
            Read(defaults,f),Read(disk,f),Read(live,f),f.Kind==Rules?OperationPolicy.Keys:f.Choices,f.Min,f.Max,f.Tab,f.Access=="delegate",f.Category)).ToArray();
    }

    internal static object Sources(Settings saved,Settings current,Func<SettingInfo,bool>? canRead=null) =>
        Describe(saved,current).Where(f=>canRead==null || canRead(f)).Select(f=>
    {
        bool hidden=f.Kind is Library or SettingKind.Directory;
        return new {f.Key,f.Effect,source=f.Current!=f.Saved?"runtime":f.Saved!=f.Default?"saved":"default",
            value=hidden?null:f.Current,redacted=hidden,configured=f.Current.Length>0};
    }).ToArray();
    private static JsonNode? Value(Field f,string text)
    {
        switch(f.Kind)
        {
            case Toggle:
                Protocol.Require(text is "true" or "false","INVALID_SETTING");
                return JsonValue.Create(text=="true");
            case Number:
                Protocol.Require(int.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
                    n>=f.Min && n<=f.Max,"INVALID_SETTING");
                return JsonValue.Create(n);
            case Choice:
                // The panel discovers packs locally. Keep the preference if a pack is temporarily absent.
                Protocol.Require(f.Key=="gui.language"?LanguageId.Valid(text):f.Choices!.Contains(text),"INVALID_SETTING");
                return JsonValue.Create(text);
            case Multiple:
                var names=text.Split(',');
                Protocol.Require(names.All(f.Choices!.Contains) && names.Distinct().Count()==names.Length,"INVALID_SETTING");
                return JsonSerializer.SerializeToNode(names);
            case Rules:
                var rules=Wire.Decode<Dictionary<string,ActionPolicy>>(System.Text.Encoding.UTF8.GetBytes(text));
                OperationPolicy.Validate(rules);
                return rules.Count==0?null:JsonSerializer.SerializeToNode(Wire.Value(rules));
            case Library when text=="":return null;
            default:return JsonValue.Create(text);
        }
    }

    internal static Settings Patch(Settings basis,IEnumerable<SettingEdit> edits,bool live)
    {
        var data=Object(basis);
        int count=0;
        foreach(var edit in edits)
        {
            if(!byKey.TryGetValue(edit.Key,out var field)) throw new ProtocolException("UNKNOWN_SETTING");
            if(live && field.Effect==Restart) continue;
            var (parent,key)=Locate(data,field.Key);
            parent[key]=Value(field,edit.Value);
            count++;
        }
        Protocol.Require(count>0,"RESTART_REQUIRED");
        var next=Wire.Decode<Settings>(JsonSerializer.SerializeToUtf8Bytes(data));
        next.Validate();
        return next;
    }

    internal static Settings Reload(Settings current,Settings saved,out bool restart)
    {
        var fields=Describe(saved,current);
        restart=fields.Any(f=>f.Effect==Restart && f.Saved!=f.Current);
        return Patch(current,fields.Select(f=>new SettingEdit(f.Key,f.Saved)),true) with {OperationRules=saved.OperationRules};
    }
}
