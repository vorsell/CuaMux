using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed record NativeTree(AxTree Tree, Dictionary<string,string> Tokens, WindowInfo Window);
internal static class TreeReader
{
    private const int MaxField = 16384;
    private static (string Text,bool Cut) Clip(JsonNode? value,int limit)
    {
        var s=value?.ToString()??"";
        if (s.Length<=limit) return (s,false);
        return (s[..(char.IsHighSurrogate(s[limit-1])?limit-1:limit)],true);
    }

    private static bool? Flag(JsonObject row,string key) =>
        row[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    // A truncated ID could incorrectly join two controls. Omit invalid metadata as a whole.
    private static string? AutomationId(JsonObject row) =>
        row["automation_id"] is JsonValue v && v.TryGetValue<string>(out var id) && AxNode.ValidAutomationId(id)
            ? id : null;

    private static string[]? ReportedActions(JsonObject row)
    {
        if (row["actions"] is not JsonArray { Count: <= AxNode.MaxActions } items) return null;
        var actions=new HashSet<string>(StringComparer.Ordinal);
        foreach(var item in items)
        {
            if(item is not JsonValue value || !value.TryGetValue<string>(out var action) ||
                !AxNode.ValidAction(action)) return null;
            actions.Add(action);
        }
        return actions.Order(StringComparer.Ordinal).ToArray();
    }

    private static string[]? States(JsonObject row)
    {
        var states=new List<string>();
        if (Flag(row,"focused")==true) states.Add("focused");
        if (Flag(row,"selected")==true) states.Add("selected");
        if (Flag(row,"read_only")==true || Flag(row,"readonly")==true) states.Add("readOnly");
        if (Flag(row,"checked") is {} check) states.Add(check?"checked":"unchecked");
        if (Flag(row,"expanded") is {} expand) states.Add(expand?"expanded":"collapsed");
        return states.Count==0?null:states.ToArray();
    }

    private static int Number(JsonNode? value) => double.TryParse(value?.ToString(),
        System.Globalization.CultureInfo.InvariantCulture,out var n) ? (int)Math.Round(n) : 0;

    internal static NativeTree Read(JsonObject data,WindowInfo window)
    {
        var nodes = new List<AxNode>();
        var refs = new Dictionary<string,string>();
        var indexes = new Dictionary<string,string>();
        bool? complete=data["elements_complete"]?.GetValue<bool>();
        if(data["truncated"]?.GetValue<bool>()==true || data["degraded"]?.GetValue<bool>()==true) complete=false;
        // Budget the serialized payload, including JSON escaping and per-node metadata.
        int left=Protocol.MaxAttachment-256;
        foreach(var section in new[]{"elements","observations"})
        {
            if(data[section] is not JsonArray rows) continue;
            foreach(var item in rows.OfType<JsonObject>())
            {
                if(nodes.Count==3000) { complete=false; break; }
                var id=Protocol.NewId();
                if(item["element_index"] is {} index) indexes[index.ToString()]=id;
                string? parent=null;
                if(item["parent_index"] is {} reference) indexes.TryGetValue(reference.ToString(),out parent);
                var role=Clip(item["role"],128).Text;
                var enabled=item["enabled"]?.GetValue<bool>()!=false;
                if(section=="elements" && enabled && item["element_token"]?.ToString() is {Length:>0} token)
                    refs[id]=token;
                Bounds? screen=null, local=null;
                if(item["frame"] is JsonObject f)
                {
                    screen=new(Number(f["x"]),Number(f["y"]),Number(f["w"]??f["width"]),Number(f["h"]??f["height"]));
                    local=screen with { X=screen.X-window.Bounds.X, Y=screen.Y-window.Bounds.Y };
                }
                bool secret=Flag(item,"password")==true || Flag(item,"is_password")==true ||
                    Flag(item,"protected")==true || Flag(item,"is_protected")==true ||
                    role.Contains("password",StringComparison.OrdinalIgnoreCase) ||
                    role.Contains("securetext",StringComparison.OrdinalIgnoreCase);
                var label=Clip(secret?null:item["label"],MaxField);
                var value=Clip(secret?null:item["value"],MaxField);
                var node=new AxNode(id,role,label.Text,secret || item["value"]==null ? null : value.Text,
                    enabled,refs.ContainsKey(id),Number(item["depth"]),parent,screen,local,States(item),
                    secret,item["label"]==null || secret,label.Cut,value.Cut,
                    Flag(item,"truncated")==true || Flag(item,"label_truncated")==true || Flag(item,"value_truncated")==true,
                    AutomationId:secret?null:AutomationId(item),Actions:secret?null:ReportedActions(item));
                left-=Wire.Encode(node).Length+1;
                if(left<0)
                {
                    refs.Remove(id);
                    return new(new(Protocol.NewId(),nodes.ToArray(),false),refs,window);
                }
                nodes.Add(node);
            }
        }
        return new(new(Protocol.NewId(),nodes.ToArray(),complete),refs,window);
    }
}
