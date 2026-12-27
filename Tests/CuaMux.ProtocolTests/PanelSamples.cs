using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private sealed record Sample(string Name, string Kind, bool Accepted, byte[] Packet);
    private static readonly Scope Lab = new("lab", "g1");

    private static async Task<byte[]> Packet<T>(T message, byte[]? content = null)
    {
        using var bytes = new MemoryStream();
        using var stream = new MessageStream(bytes);
        await stream.SendAsync(message, default, content);
        return bytes.ToArray();
    }

    // Malformed data must bypass Wire.Encode, which normalizes keys and caps lengths.
    private static byte[] Frame(string json, byte kind = 1)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[5 + bytes.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, bytes.Length + 1);
        frame[4] = kind;
        bytes.CopyTo(frame, 5);
        return frame;
    }

    private static string ActionJson(string body) =>
        """{"jsonrpc":"2.0","id":"r1","method":"panel.action","params":""" + body + "}";

    private static async Task<List<Sample>> PanelSamples()
    {
        List<Sample> items = [];
        void Add(string name, string kind, byte[] bytes, bool accepted = true) =>
            items.Add(new(name, kind, accepted, bytes));
        void Action(string name, string json, bool accepted = false) =>
            Add(name, "action", Frame(ActionJson(json)), accepted);
        foreach (var command in ActionCatalog())
            Add("action-" + command.Action, "action", await Packet(Wire.Request("r1", "panel.action", command)));

        var hello = new Hello(ChannelKind.Panel, Protocol.ClientVersion);
        var welcome = new Welcome(ChannelKind.Panel, Protocol.ClientVersion, Lab, Privilege.Standard,
            new(Support.Unsupported, Support.Unsupported, Support.Unknown, Support.Supported, Support.PermissionRequired));
        Add("hello", "hello", await Packet(Wire.Request("r1", "hello", hello)));
        Add("new-minor", "hello", await Packet(Wire.Request("r1", "hello", hello with { Version = new(1, 1) })));
        Add("welcome", "welcome", await Packet(Wire.Success("r1", welcome)));
        Add("receipt", "receipt", await Packet(Wire.Success("r1", new PanelReceipt("OK"))));
        Add("projection-receipt", "receipt", await Packet(Wire.Success("r1", new PanelReceipt("OK",
            [new("actor_1",4,[],[],[new("read.gui.theme","inspect",null,long.MaxValue)])]))));
        Add("negative-receipt", "receipt", await Packet(Wire.Success("r1", new PanelReceipt("STALE_PANEL"))));
        Add("wrong-major", "hello", await Packet(Wire.Request("r1", "hello", hello with { Version = new(2, 0) })), false);
        Add("wrong-channel", "hello", await Packet(Wire.Request("r1", "hello", hello with { Channel = ChannelKind.Client })), false);
        Add("wrong-peer", "welcome", await Packet(Wire.Success("r1", welcome with { Privilege = Privilege.Elevated })), false);
        Add("wrong-generation", "welcome", await Packet(Wire.Success("r1", welcome with { Scope = new("lab", "g2") })), false);
        Add("wrong-id", "receipt", await Packet(Wire.Success("other", new PanelReceipt("OK"))), false);
        Add("rpc-error", "receipt", await Packet(new RpcResponse("2.0", "r1", Error: new(-32001, "version"))), false);
        Add("invalid-code", "receipt", Frame("""{"jsonrpc":"2.0","id":"r1","result":{"code":"bad id"}}"""), false);

        Action("minimal", """{"action":"show"}""", true);
        Action("explicit-null", """{"action":"show","session":null}""", true);
        Action("max-long", """{"action":"notification","notice":9223372036854775807}""", true);
        Action("min-long", """{"action":"presence","notice":-9223372036854775808}""", true);
        Action("rights", """{"action":"grant","id":"t","version":0,"rights":["Read","Gui"]}""", true);
        Action("keep", """{"action":"grant","id":"t","version":0,"groupVersion":4,"selection":{"profile":null,"adjust":true,"scopes":[{"id":"g","keep":true}]}}""", true);
        Action("escaped-key", """{"\u0061ction":"show"}""", true);
        Action("missing", "{}");
        Action("null-edit", """{"action":"saveSettings","version":1,"changes":[null]}""");
        Action("missing-session", """{"action":"release","session":null}""");
        Action("wrong-type", """{"action":"recover","epoch":"1"}""");
        Action("wrong-group-action", """{"action":"show","expand":[]}""");
        Action("oversized-key", $$"""{"action":"saveSettings","version":7,"changes":[{"key":"{{new string('a', 91)}}","value":""}]}""");
        Action("required-null", """{"action":null}""");
        Action("wrong-case", """{"action":"Show"}""");
        Action("numeric-enum", """{"action":1}""");
        Action("unknown-action", """{"action":"guess"}""");
        Action("duplicate", """{"action":"pause","action":"resume"}""");
        Action("escaped-duplicate", """{"action":"pause","\u0061ction":"resume"}""");
        Action("unknown-field", """{"action":"pause","user":"x"}""");
        Action("bad-bool", """{"action":"hide","focused":null}""");
        Action("bad-id", """{"action":"approve","id":"a b","version":2}""");
        Action("missing-version", """{"action":"deny","id":"ticket"}""");
        Action("preview-without-document", """{"action":"previewGroups"}""");
        Action("preview-with-expand", """{"action":"previewGroups","groups":{"schema":1,"revision":1,"groups":[],"profiles":[],"disabled":[]},"expand":[]}""");
        Action("overflow", """{"action":"presence","notice":9223372036854775808}""");
        Action("int-overflow", """{"action":"grant","version":2147483648,"id":"t","rights":["Gui"]}""");
        Action("fraction", """{"action":"notification","notice":12.0}""");
        Action("exponent", """{"action":"notification","notice":1e1}""");
        Action("negative-epoch", """{"action":"recover","epoch":-1}""");
        Action("invalid-page", """{"action":"show","page":"other"}""");
        Action("invalid-cue", """{"action":"previewSound","id":"wave"}""");
        Action("invalid-language", """{"action":"preferences","language":"en/uk","theme":"dark"}""");
        Action("zero-seconds", """{"action":"plan","seconds":0}""");
        Action("large-operations", """{"action":"approve","id":"t","version":1,"operations":100001}""");
        Action("duplicate-right", """{"action":"grant","id":"t","version":1,"rights":["Read","Read"]}""");
        Action("missing-profile", """{"action":"grant","id":"t","version":0,"groupVersion":4,"selection":{"scopes":[{"id":"g"}]}}""");
        Action("keep-with-seconds", """{"action":"grant","id":"t","version":0,"groupVersion":4,"selection":{"profile":null,"adjust":true,"scopes":[{"id":"g","seconds":10,"keep":true}]}}""");
        Action("duplicate-setting", """{"action":"applySettings","version":2,"changes":[{"key":"k","value":"a"},{"key":"k","value":"b"}]}""");
        Action("missing-groups", """{"action":"saveGroups"}""");
        Action("nested-field", """{"action":"saveSettings","version":2,"changes":[{"key":"k","value":"a","extra":true}]}""");
        Action("too-deep", new string('[', 24) + "0" + new string(']', 24));
        Action("trailing-comma", """{"action":"show",}""");
        Action("two-values", """{"action":"show"}{}""");
        string minimal = ActionJson("""{"action":"pause"}""");
        Add("max-json", "action", Frame(minimal.PadRight(Protocol.MaxJson)));
        Add("oversized-json", "action", Frame(minimal.PadRight(Protocol.MaxJson + 1)), false);
        Add("old-rpc", "action", Frame(minimal.Replace("2.0", "1.0")), false);
        Add("empty-frame", "action", Frame(""), false);
        Add("bad-method", "action", Frame(minimal.Replace("panel.action", "control")), false);
        Add("short-header", "action", [0, 0, 0], false);
        Add("huge-length", "action", [255, 255, 255, 255, 1], false);
        Add("wrong-kind", "action", Frame(minimal, 2), false);
        Add("truncated", "action", Frame(minimal)[..^1], false);
        Add("extra-frame", "action", [.. Frame(minimal), .. Frame(minimal)], false);
        var invalidUtf = Frame(minimal);
        invalidUtf[^5] = 0xff;
        Add("invalid-utf8", "action", invalidUtf, false);
        await StateSamples(Add);
        Check(items.Select(s => s.Name).Distinct().Count() == items.Count);
        return items;
    }

    private static async Task StateSamples(Action<string, string, byte[], bool> add)
    {
        var runtime = new PanelRuntime(true, true, false, false, false, false, false, "test", "none",
            false, false, false, 2, false, 0, 0, 30, false, false, true, true);
        var view = new PanelView([], [], [], runtime);
        var state = new PanelState(GuiMode.Window, 9007199254740993, "sessions", false, "zh", "dark", view);
        var data = DesktopPayload.Encode(state);
        PanelFrame Meta(int length) => new(Lab, new("state", "application/json", length));
        add("state", "state", await Packet(Meta(data.Length), data), true);
        // Exercise exact block multiples and the attachment ceiling on both writers.
        foreach (int size in new[] { Protocol.ChunkSize, Protocol.MaxAttachment })
        {
            var empty = state with { Request = "" };
            var sized = DesktopPayload.Encode(empty with { Request = new string('x', size - DesktopPayload.Encode(empty).Length) });
            Check(sized.Length == size);
            add($"exact-{size}", "state", await Packet(Meta(size), sized), true);
        }
        var document = new GroupDocument(1, 3, [new("read", "查看", ["Read"])], [], []);
        var full = state with
        {
            Page = "settings", Request = "guide", Notice = new(5, 1), Guide = new("guide", "settings", null),
            View = view with
            {
                Sessions = [new("s", "actor", "lab", "test", "Test", 42, "standard", "ready", 123, false, false)],
                Tickets = [new("t", "actor", "lab", "test", "mock", "once", "pending", 1, 9000, 60, 1, 1, [Ability.Read])],
                Actors = [new("actor", "测试😀", ["Read"], 1, long.MaxValue, false, Items: [new("Read", "read", null, long.MaxValue)])]
            },
            Settings = new(7, [new("gui.theme", "gui", SettingKind.Choice, SettingEffect.Live,
                "system", "light", "dark", ["system", "light", "dark"])], "Logs", "Screenshots"),
            Groups = new(document, document, [new string('x', Protocol.ChunkSize * 2)])
        };
        var payload = DesktopPayload.Encode(full);
        var valid = await Packet(Meta(payload.Length), payload);
        add("multi-chunk", "state", valid, true);
        var raw = Encoding.UTF8.GetString(payload);
        foreach (var (name, broken) in new[]
        {
            ("missing-null-session", raw.Replace("\"session\":null,", "")),
            ("invalid-setting-kind", raw.Replace("\"kind\":\"choice\"", "\"kind\":2")),
            ("unknown-runtime-field", raw.Replace("\"runtime\":{", "\"runtime\":{\"unknown\":0,"))
        })
        {
            Check(raw != broken, $"State mutation failed: {name}");
            var bytes = Encoding.UTF8.GetBytes(broken);
            add(name, "state", await Packet(Meta(bytes.Length), bytes), false);
        }
        add("stale-state", "state", await Packet(Meta(data.Length) with { Scope = new("lab", "g2") }, data), false);
        add("too-large", "state", await Packet(Meta(Protocol.MaxAttachment + 1)), false);
        add("missing-content", "state", await Packet(Meta(1)), false);
        add("short-chunk", "state", await Packet(Meta(data.Length + 1), data), false);
        add("truncated-chunk", "state", valid[..^1], false);
        var content = Encoding.UTF8.GetString(data).Replace("\"runtime\":", "\"runtime\":null,\"runtime\":");
        var duplicate = Encoding.UTF8.GetBytes(content);
        add("duplicate-state", "state", await Packet(Meta(duplicate.Length), duplicate), false);
        var wrongKind = valid.ToArray();
        int firstChunk = sizeof(int) + BinaryPrimitives.ReadInt32BigEndian(valid);
        wrongKind[firstChunk + sizeof(int)] = 1;
        add("out-of-order", "state", wrongKind, false);
    }
}
