using System.IO;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ZLimiter.Core.Ipc;

/// <summary>
/// Length-prefixed JSON framing shared by the pipe server and client.
/// Wire format: [4-byte big-endian length][UTF-8 JSON payload].
/// Keeping framing in one place guarantees both ends agree.
/// </summary>
public static class IpcCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    // A single message is capped so a corrupt length prefix can't allocate gigabytes.
    private const int MaxMessageBytes = 32 * 1024 * 1024;

    public static async Task WriteMessageAsync<T>(Stream stream, T message, CancellationToken ct)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, json.Length);

        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(json, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one framed message. Returns default(T) if the stream closed cleanly
    /// before a full header arrived (peer disconnected).
    /// </summary>
    public static async Task<T?> ReadMessageAsync<T>(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        if (!await ReadExactAsync(stream, header, ct).ConfigureAwait(false))
            return default;

        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length < 0 || length > MaxMessageBytes)
            throw new InvalidDataException($"IPC frame length {length} is out of range.");

        byte[] payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, ct).ConfigureAwait(false))
            throw new EndOfStreamException("IPC peer disconnected mid-message.");

        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }

    private static async Task<bool> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset), ct).ConfigureAwait(false);
            if (read == 0)
                return offset != 0 ? throw new EndOfStreamException("Truncated IPC frame.") : false;
            offset += read;
        }
        return true;
    }

    public static string ToJson<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
    public static T? FromJson<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonOptions);
}
