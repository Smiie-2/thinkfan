using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThinkFan.Ipc;

public sealed class IpcProtocolException(string message, Exception? innerException = null) : Exception(message, innerException);

/// <summary>Encodes and decodes one UTF-8 JSON message per line.</summary>
public static class MessageCodec
{
    public const int DefaultMaxLineBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static string SerializeLine(IpcMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return JsonSerializer.Serialize<IpcMessage>(message, Options) + "\n";
    }

    public static IpcMessage ParseLine(string line, int maxLineBytes = DefaultMaxLineBytes)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (maxLineBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
        var json = line.TrimEnd('\r', '\n');
        if (Encoding.UTF8.GetByteCount(json) > maxLineBytes)
            throw new IpcProtocolException($"Message exceeds the {maxLineBytes}-byte line limit.");
        if (string.IsNullOrWhiteSpace(json)) throw new IpcProtocolException("Message line is empty.");

        try
        {
            return JsonSerializer.Deserialize<IpcMessage>(json, Options)
                ?? throw new IpcProtocolException("Message line contains JSON null.");
        }
        catch (IpcProtocolException) { throw; }
        catch (JsonException ex) { throw new IpcProtocolException("Message line is not a valid protocol message.", ex); }
    }

    /// <summary>Reads one line from a stream, enforcing the byte limit before allocating an unbounded line.</summary>
    public static async ValueTask<IpcMessage?> ReadAsync(Stream stream, int maxLineBytes = DefaultMaxLineBytes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (maxLineBytes < 1) throw new ArgumentOutOfRangeException(nameof(maxLineBytes));
        var bytes = new List<byte>(Math.Min(maxLineBytes, 1024));
        var oneByte = new byte[1];
        while (true)
        {
            var count = await stream.ReadAsync(oneByte.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (count == 0)
            {
                if (bytes.Count == 0) return null;
                throw new IpcProtocolException("Message ended before the newline terminator.");
            }
            if (oneByte[0] == (byte)'\n') break;
            if (bytes.Count >= maxLineBytes) throw new IpcProtocolException($"Message exceeds the {maxLineBytes}-byte line limit.");
            bytes.Add(oneByte[0]);
        }
        return ParseLine(Encoding.UTF8.GetString(bytes.ToArray()), maxLineBytes);
    }

    public static async ValueTask WriteAsync(Stream stream, IpcMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var bytes = Encoding.UTF8.GetBytes(SerializeLine(message));
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
