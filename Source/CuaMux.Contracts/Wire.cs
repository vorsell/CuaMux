using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuaMux.Contracts;

public sealed record RpcRequest(string Jsonrpc, string Id, string Method, JsonElement Params)
{
    public IBody Bind(ChannelKind channel, bool handshake = false)
    {
        Protocol.Require(Jsonrpc == "2.0" && Params.ValueKind == JsonValueKind.Object, "INVALID_REQUEST");
        Protocol.CheckId(Id);
        if (handshake)
        {
            Protocol.Require(Method == "hello", "HANDSHAKE_REQUIRED");
            var hello = Wire.Body<Hello>(Params);
            Protocol.Require(hello.Channel == channel, "WRONG_CHANNEL");
            return hello;
        }

        return (channel, Method) switch
        {
            (ChannelKind.Executor, "execute") => Wire.Body<Execute>(Params),
            (ChannelKind.Control, "control") => Wire.Body<Control>(Params),
            (ChannelKind.Client, "client.open") => Wire.Body<ClientOpen>(Params),
            (ChannelKind.Client, "client.command") => Wire.Body<ClientCommand>(Params),
            (ChannelKind.Client, "input.click") => Wire.Body<ClientClick>(Params),
            (ChannelKind.Panel, "panel.action") => Wire.Body<PanelCommand>(Params),
            (ChannelKind.Panel, "panel.status") => Wire.Body<PanelStatus>(Params),
            _ => throw new ProtocolException("METHOD_NOT_ALLOWED")
        };
    }
}

public sealed record RpcError(int Code, string Message);
public sealed record RpcResponse(string Jsonrpc, string Id, JsonElement? Result = null, RpcError? Error = null)
{
    public void Validate()
    {
        Protocol.CheckId(Id);
        Protocol.Require(Jsonrpc == "2.0" && ((Result != null) != (Error != null)), "INVALID_RESPONSE");
        if (Result != null) Protocol.Require(Result.Value.ValueKind == JsonValueKind.Object);
        if (Error != null) Protocol.Require(Error.Code < 0 && Error.Message.Length is > 0 and <= 80);
    }

    public T Read<T>() where T : IBody
    {
        Validate();
        if (Error != null) throw new ProtocolException(Error.Code == -32001 ? "VERSION_CONFLICT" : "PEER_REJECTED");
        return Wire.Body<T>(Result!.Value);
    }
}

// JSON-RPC 2.0 profile. IDs must be strings, notifications and RPC batches are excluded.
public static class Wire
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 24,
        Converters = { new StrictEnums() }
    };

    public static JsonElement Value<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    public static RpcRequest Request<T>(string id, string method, T body) where T : IBody
    {
        body.Validate();
        return new("2.0", id, method, JsonSerializer.SerializeToElement(body, Options));
    }

    public static RpcResponse Success<T>(string id, T body) where T : IBody
    {
        body.Validate();
        return new("2.0", id, JsonSerializer.SerializeToElement(body, Options));
    }

    public static byte[] Encode<T>(T message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Options);
        Protocol.Require(bytes.Length <= Protocol.MaxJson, "MESSAGE_LIMIT");
        return bytes;
    }

    public static T Decode<T>(ReadOnlySpan<byte> bytes) where T : class
    {
        Protocol.Require(bytes.Length is > 0 and <= Protocol.MaxJson, "MESSAGE_LIMIT");
        return DecodePayload<T>(bytes);
    }

    internal static T DecodePayload<T>(ReadOnlySpan<byte> bytes) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, Options) ?? throw new ProtocolException("EMPTY_MESSAGE");
        }
        catch (JsonException) { throw new ProtocolException("INVALID_JSON"); }
    }

    internal static T Body<T>(JsonElement value) where T : IBody
    {
        try
        {
            var body = value.Deserialize<T>(Options) ?? throw new ProtocolException("EMPTY_BODY");
            body.Validate();
            return body;
        }
        catch (JsonException) { throw new ProtocolException("INVALID_PARAMS"); }
    }

    // Enum ordinal numbers, aliases and comma-separated flag combinations are not protocol names.
    private sealed class StrictEnums : JsonConverterFactory
    {
        public override bool CanConvert(Type type) => type.IsEnum;
        public override JsonConverter CreateConverter(Type type, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(StrictEnum<>).MakeGenericType(type))!;
    }

    private sealed class StrictEnum<T> : JsonConverter<T> where T : struct, Enum
    {
        private static readonly Dictionary<string, T> Values = Enum.GetValues<T>().ToDictionary(Name);
        private static string Name(T value) => JsonNamingPolicy.CamelCase.ConvertName(Enum.GetName(value)
            ?? throw new ProtocolException("INVALID_ENUM"));
        public override T Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.String && Values.TryGetValue(reader.GetString()!, out var value)
                ? value : throw new JsonException();
        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WriteStringValue(Name(value));
    }
}
