using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    // The checked-in snapshot lets a native build run without a .NET SDK.
    // "key?" means omittable. "type?" means explicit null is accepted.
    private static string DescribePanel()
    {
        var shapes = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var nullable = new NullabilityInfoContext();
        string Describe(Type type)
        {
            if (Nullable.GetUnderlyingType(type) is Type inner) return Describe(inner) + "?";
            if (type.IsArray) return Describe(type.GetElementType()!) + "[]";
            if (type == typeof(string)) return "string";
            if (type == typeof(bool)) return "bool";
            if (type == typeof(int)) return "int";
            if (type == typeof(long)) return "long";
            if (type == typeof(JsonElement)) return "object";
            if (shapes.ContainsKey(type.Name)) return type.Name;
            if (type.IsEnum)
                shapes.Add(type.Name, Enum.GetValues(type).Cast<object>().Select(x => Wire.Value(x).GetString()).ToArray());
            else
            {
                var fields = new Dictionary<string, string>();
                shapes.Add(type.Name, fields);
                foreach (var p in type.GetConstructors().Single().GetParameters())
                {
                    var name = JsonNamingPolicy.CamelCase.ConvertName(p.Name!) + (p.HasDefaultValue ? "?" : "");
                    var optional = !p.ParameterType.IsValueType && nullable.Create(p).ReadState == NullabilityState.Nullable;
                    fields.Add(name, Describe(p.ParameterType) + (optional ? "?" : ""));
                }
            }
            return type.Name;
        }
        foreach (var type in new[] { typeof(RpcRequest), typeof(RpcResponse), typeof(Hello), typeof(Welcome),
            typeof(PanelCommand), typeof(PanelReceipt), typeof(PanelFrame), typeof(PanelState) }) Describe(type);
        return JsonSerializer.Serialize(new
        {
            version = Wire.Value(Protocol.ClientVersion),
            maxJson = Protocol.MaxJson, chunkSize = Protocol.ChunkSize, maxAttachment = Protocol.MaxAttachment,
            shapes
        }, new JsonSerializerOptions { WriteIndented = true });
    }

    private static IEnumerable<PanelCommand> ActionCatalog(byte[]? data = null)
    {
        var seen = new HashSet<PanelAction>();
        using var catalog = JsonDocument.Parse(data ?? Example("PanelActions"));
        foreach (var row in catalog.RootElement.EnumerateArray())
        {
            var command = Wire.Decode<PanelCommand>(JsonSerializer.SerializeToUtf8Bytes(row.GetProperty("params")));
            command.Validate();
            Check(seen.Add(command.Action), $"Duplicate panel action {command.Action}");
            foreach (string field in new[] { "trigger", "guard", "confirm", "failure", "effect" })
                Check(row.TryGetProperty(field, out var value) && !string.IsNullOrWhiteSpace(value.GetString()),
                    $"Missing {field} for {command.Action}");
            var versions = row.GetProperty("versionFields").EnumerateArray().Select(v => v.GetString()).ToArray();
            var expected = new List<string>();
            if (command.Version.HasValue) expected.Add("version");
            if (command.GroupVersion.HasValue) expected.Add("groupVersion");
            if (command.Notice.HasValue) expected.Add("notice");
            if (command.Epoch.HasValue) expected.Add("epoch");
            if (command.Groups != null) expected.Add("groups.revision");
            if (command.Expand != null) expected.Add("expand[].version");
            Check(versions.SequenceEqual(expected), $"Version fields do not match the sample for {command.Action}");
            yield return command;
        }
        var missing = Enum.GetValues<PanelAction>().Except(seen).ToArray();
        Check(missing.Length == 0, $"Unregistered PanelAction in PanelActions.json: {string.Join(", ", missing)}");
    }

    private static void PanelExamples()
    {
        Test("panel actions have unique examples and behavior notes", () =>
        {
            _ = ActionCatalog().ToArray();
            return Task.CompletedTask;
        });
        Test("an unregistered panel action reports its name", () =>
        {
            var partial = JsonNode.Parse(Example("PanelActions"))!.AsArray();
            var emergency = partial.Single(row => row!["params"]!["action"]!.GetValue<string>() == "emergency");
            partial.Remove(emergency);
            Throws<InvalidOperationException>(() => ActionCatalog(JsonSerializer.SerializeToUtf8Bytes(partial)).ToArray(),
                "Unregistered PanelAction in PanelActions.json: Emergency");
            return Task.CompletedTask;
        });
        Test("native panel schema matches managed contracts", () =>
        {
            Check(JsonNode.DeepEquals(JsonNode.Parse(Example("PanelSchema")), JsonNode.Parse(DescribePanel())),
                "PanelSchema.json is stale. Review wire changes and regenerate with --panel-schema.");
            return Task.CompletedTask;
        });
    }
}
