using System.Text.Json;
using System.Text.Json.Nodes;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    // One complete message, as seen by PanelHost or PanelClient in the synthetic connection.
    private static async Task<JsonNode> ReadSample(string kind, byte[] packet)
    {
        using var input = new MemoryStream(packet, writable: false);
        using var stream = new MessageStream(input);
        object body;
        if (kind is "hello" or "action")
        {
            var rpc = await stream.ReceiveAsync<RpcRequest>(default);
            Protocol.Require(rpc.Id == "r1");
            body = rpc.Bind(ChannelKind.Panel, kind == "hello");
            if (body is Hello hello) hello.Negotiate(ChannelKind.Panel, null);
            else Protocol.Require(body is PanelCommand);
        }
        else if (kind is "welcome" or "receipt")
        {
            var rpc = await stream.ReceiveAsync<RpcResponse>(default);
            Protocol.Require(rpc.Id == "r1");
            if (kind == "receipt") body = rpc.Read<PanelReceipt>();
            else
            {
                var welcome = rpc.Read<Welcome>();
                Protocol.Require(welcome.Channel == ChannelKind.Panel && welcome.Privilege == Privilege.Standard &&
                    welcome.Scope == Lab && welcome.Version == Protocol.ClientVersion);
                body = welcome;
            }
        }
        else
        {
            Protocol.Require(kind == "state");
            var frame = await stream.ReceiveAsync<PanelFrame>(default);
            Protocol.Require(frame.Scope == Lab && frame.Payload.AttachmentId == "state" && frame.Payload.MediaType == "application/json");
            var bytes = await stream.ReceiveContentAsync(frame.Payload, default);
            body = DesktopPayload.Decode<PanelState>(bytes);
        }
        Protocol.Require(input.Position == input.Length);
        return JsonNode.Parse(DesktopPayload.Encode(body))!;
    }

    private static async Task<List<Sample>> CheckedSamples()
    {
        var samples = await PanelSamples();
        foreach (var item in samples)
        {
            try
            {
                await ReadSample(item.Kind, item.Packet);
            }
            catch (IOException ex)
            {
                if (!item.Accepted) continue;
                throw new InvalidDataException($"Managed reader rejected {item.Name}: {ex.Message}", ex);
            }
            Check(item.Accepted, $"Managed reader accepted malformed {item.Name}");
        }
        return samples;
    }

    private static async Task<int> PanelExchange(string[] args)
    {
        if (args is not [("--panel-export" or "--panel-verify"), var path])
            throw new ArgumentException("Expected --panel-export or --panel-verify with a file path.");
        var samples = await CheckedSamples();
        var valid = samples.Where(s => s.Accepted).ToArray();
        if (args[0] == "--panel-export")
        {
            await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(samples));
            Console.WriteLine($"Managed baseline: {valid.Length} accepted, {samples.Count - valid.Length} rejected");
        }
        else
        {
            var result = JsonSerializer.Deserialize<Dictionary<string, byte[]>>(await File.ReadAllBytesAsync(path),
                new JsonSerializerOptions { AllowDuplicateProperties = false })!;
            Check(result.Count == valid.Length, "Unexpected number of native replies");
            foreach (var item in valid)
            {
                Check(result.TryGetValue(item.Name, out var packet), $"Missing native packet {item.Name}");
                var expected = await ReadSample(item.Kind, item.Packet);
                var actual = await ReadSample(item.Kind, packet!);
                Check(JsonNode.DeepEquals(expected, actual), $"Different managed value after native round trip: {item.Name}");
            }
            Console.WriteLine($"PASS managed -> native -> managed: {valid.Length} messages");
        }
        return 0;
    }
}
