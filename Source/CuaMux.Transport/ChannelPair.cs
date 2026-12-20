using CuaMux.Contracts;

namespace CuaMux.Transport;

public sealed class ChannelPair(Stream data, Stream control,Stream? signals=null) : IDisposable
{
    public MessageStream? Signals { get; } = signals==null ? null:new(signals);
    public MessageStream Data { get; } = new(data);
    public MessageStream Control { get; } = new(control);

    public async Task<Welcome> ConnectAsync(Scope scope, Privilege expected, CancellationToken token)
    {
        async Task<Welcome> Exchange(MessageStream stream, ChannelKind role)
        {
            var hello = new Hello(role, Protocol.VersionFor(role), scope);
            var request = Wire.Request(Protocol.NewId(), "hello", hello);
            await stream.SendAsync(request, token);
            var response = await stream.ReceiveAsync<RpcResponse>(token);
            Protocol.Require(response.Id == request.Id, "WRONG_HANDSHAKE_ID");
            var welcome = response.Read<Welcome>();
            welcome.Match(hello, expected);
            return welcome;
        }

        var dataHello = await Exchange(Data, ChannelKind.Executor);
        var controlHello = await Exchange(Control, ChannelKind.Control);
        Protocol.Require(dataHello.Capabilities == controlHello.Capabilities, "CAPABILITY_MISMATCH");
        return dataHello;
    }

    public async Task AcceptAsync(Scope expected, Privilege privilege, Capabilities capabilities, CancellationToken token)
    {
        async Task Exchange(MessageStream stream, ChannelKind role)
        {
            var request = await stream.ReceiveAsync<RpcRequest>(token);
            var hello = (Hello)request.Bind(role, handshake: true);
            ProtocolVersion version;
            try { version = hello.Negotiate(role, expected); }
            catch (ProtocolException ex) when (ex.Message == "VERSION_CONFLICT")
            {
                await stream.SendAsync(new RpcResponse("2.0", request.Id, Error: new(-32001, "VERSION_CONFLICT")), token);
                throw;
            }
            await stream.SendAsync(Wire.Success(request.Id, new Welcome(role, version, expected, privilege, capabilities)), token);
        }
        await Exchange(Data, ChannelKind.Executor);
        await Exchange(Control, ChannelKind.Control);
    }

    public void Dispose() { Data.Dispose(); Control.Dispose(); Signals?.Dispose(); }
}
