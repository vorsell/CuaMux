using System.Buffers.Binary;
using CuaMux.Contracts;

namespace CuaMux.Transport;

// One reader per direction. A response and all its binary chunks form one write transaction.
public sealed class MessageStream(Stream stream) : IDisposable
{
    private const byte Json = 1, Binary = 2;
    private readonly SemaphoreSlim writer = new(1);
    private readonly byte[] header = new byte[5];

    public async ValueTask SendAsync<T>(T message, CancellationToken token, ReadOnlyMemory<byte> content = default)
    {
        Protocol.Require(content.Length <= Protocol.MaxAttachment, "ATTACHMENT_LIMIT");
        var json = Wire.Encode(message);
        await writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await WriteFrameAsync(Json, json, token).ConfigureAwait(false);
            while (!content.IsEmpty)
            {
                int count = Math.Min(content.Length, Protocol.ChunkSize);
                await WriteFrameAsync(Binary, content[..count], token).ConfigureAwait(false);
                content = content[count..];
            }
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        catch
        {
            // A partial packet cannot safely be resumed by another writer.
            stream.Dispose();
            throw;
        }
        finally { writer.Release(); }
    }

    private async ValueTask WriteFrameAsync(byte kind, ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        var prefix = new byte[5];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length + 1);
        prefix[4] = kind;
        await stream.WriteAsync(prefix, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
    }

    private async ValueTask<int> ReadHeaderAsync(byte kind, int max, CancellationToken token)
    {
        await stream.ReadExactlyAsync(header.AsMemory(0, 4), token).ConfigureAwait(false);
        uint size = BinaryPrimitives.ReadUInt32BigEndian(header);
        Protocol.Require(size > 1 && size <= max + 1, "INVALID_FRAME");
        await stream.ReadExactlyAsync(header.AsMemory(4, 1), token).ConfigureAwait(false);
        Protocol.Require(header[4] == kind, "INVALID_FRAME");
        return (int)size - 1;
    }

    public async ValueTask<T> ReceiveAsync<T>(CancellationToken token) where T : class
    {
        int count = await ReadHeaderAsync(Json, Protocol.MaxJson, token).ConfigureAwait(false);
        var bytes = new byte[count];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return Wire.Decode<T>(bytes);
    }

    public async ValueTask<byte[]> ReceiveContentAsync(Attachment? description, CancellationToken token)
    {
        if (description == null) return [];
        description.Validate();
        var buffer = new byte[description.ByteLength];
        for (int at = 0; at < buffer.Length;)
        {
            int expected = Math.Min(Protocol.ChunkSize, buffer.Length - at);
            int count = await ReadHeaderAsync(Binary, expected, token).ConfigureAwait(false);
            Protocol.Require(count == expected, "INVALID_CHUNK");
            await stream.ReadExactlyAsync(buffer.AsMemory(at, count), token).ConfigureAwait(false);
            at += count;
        }
        return buffer;
    }

    public void Dispose() => stream.Dispose();
}
