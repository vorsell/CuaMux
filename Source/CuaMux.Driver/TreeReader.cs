using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.Driver;

internal sealed record NativeTree(AxTree Tree, Dictionary<string,string> Tokens, WindowInfo Window);
internal static class TreeReader
{
    private static string Clip(JsonNode? value)
    {
        var s = value?.ToString() ?? "";
        return s.Length <= 1024 ? s : s[..(char.IsHighSurrogate(s[1023]) ? 1023 : 1024)];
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
                var role=Clip(item["role"]);
                var enabled=item["enabled"]?.GetValue<bool>()!=false;
                if(section=="elements" && enabled && item["element_token"]?.ToString() is {Length:>0} token)
                    refs[id]=token;
                Bounds? screen=null, local=null;
                if(item["frame"] is JsonObject f)
                {
                    screen=new(Number(f["x"]),Number(f["y"]),Number(f["w"]??f["width"]),Number(f["h"]??f["height"]));
                    local=screen with { X=screen.X-window.Bounds.X, Y=screen.Y-window.Bounds.Y };
                }
                var secret = item["password"]?.GetValue<bool>()==true || item["is_password"]?.GetValue<bool>()==true ||
                    role.Contains("password",StringComparison.OrdinalIgnoreCase);
                nodes.Add(new(id,role,Clip(item["label"]),secret || item["value"]==null ? null : Clip(item["value"]),
                    enabled,refs.ContainsKey(id),Number(item["depth"]),parent,screen,local));
            }
        }
        return new(new(Protocol.NewId(),nodes.ToArray(),complete),refs,window);
    }
}
