using System.Buffers.Binary;
using CuaMux.Contracts;
using CuaMux.Transport;

namespace CuaMux.ProtocolTests;

internal static partial class Suite
{
    private sealed class Fragmented(byte[] source) : MemoryStream(source)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default) =>
            base.ReadAsync(buffer[..Math.Min(buffer.Length, 3)], token);
    }

    private static void FrameCases()
    {
        Test("big-endian length counts type and UTF-8 bytes, fragmented and coalesced frames", async () =>
        {
            using var stream = new MemoryStream();
            using var output = new MessageStream(stream);
            await output.SendAsync(Request("ClientClick"), default);
            int length = (int)stream.Length;
            await output.SendAsync(Response("Result"), default);
            var bytes = stream.ToArray();
            Check(BinaryPrimitives.ReadInt32BigEndian(bytes) == length - 4 && bytes[4] == 1);
            using var input = new MessageStream(new Fragmented(bytes));
            Check((await input.ReceiveAsync<RpcRequest>(default)).Id == "click-1");
            Check((await input.ReceiveAsync<RpcResponse>(default)).Id == "1");
        });

        Test("zero, oversize, unknown type and truncated frames", async () =>
        {
            foreach (int length in new[] { 0, 1, -1, Protocol.MaxJson + 2, int.MaxValue })
            {
                byte[] header = [0, 0, 0, 0];
                BinaryPrimitives.WriteInt32BigEndian(header, length);
                using var pipe = new MessageStream(new MemoryStream(header));
                await Reject<ProtocolException>(() => pipe.ReceiveAsync<RpcRequest>(default).AsTask(), "INVALID_FRAME");
            }
            foreach (byte[] bytes in new byte[][] { [0,0,0,2,3,5], [0,0,0,2,2,5], [0,0,0,2,1,255] })
            {
                using var pipe = new MessageStream(new MemoryStream(bytes));
                await Reject<ProtocolException>(() => pipe.ReceiveAsync<RpcRequest>(default).AsTask());
            }
            foreach (byte[] bytes in new byte[][] { [0,0], [0,0,0,5,1,123] })
            {
                using var pipe = new MessageStream(new MemoryStream(bytes));
                await Reject<EndOfStreamException>(() => pipe.ReceiveAsync<RpcRequest>(default).AsTask());
            }
            Throws<ProtocolException>(() => Wire.Encode(new string('x', Protocol.MaxJson)));
        });

        Test("attachment limits and incomplete binary chunks", async () =>
        {
            using var pipe = new MessageStream(new MemoryStream([0,0,0,2,2,0]));
            await Reject<ProtocolException>(() => pipe.ReceiveContentAsync(
                new("a", "image/png", Protocol.MaxAttachment + 1), default).AsTask(), "ATTACHMENT_LIMIT");
            await Reject<ProtocolException>(() => pipe.ReceiveContentAsync(
                new("a", "image/png", 20), default).AsTask(), "INVALID_CHUNK");
            using var truncated = new MessageStream(new MemoryStream([0,0,0,4,2,1]));
            await Reject<EndOfStreamException>(() => truncated.ReceiveContentAsync(
                new("a", "image/jpeg", 3), default).AsTask());
        });
    }
}
