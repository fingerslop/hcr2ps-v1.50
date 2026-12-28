using System.Buffers.Binary;
using Hcr2Server.Protocol;

namespace Hcr2Server.Net;

// one game client. every message starts with its length as 4 bytes, big endian
public sealed class Connection(int id, Stream stream, Log log)
{
    private const int MaxMessageSize = 4 * 1024 * 1024;

    private long _lastTime;

    public int Id => id;
    public string PlayerId { get; set; } = "";

    // null when the client is gone
    public async Task<ProtoMessage?> ReadAsync(CancellationToken ct)
    {
        var header = new byte[4];
        if (await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, ct) < 4) return null;
        var length = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (length > MaxMessageSize) throw new InvalidDataException($"message of {length} bytes is too big");

        var data = new byte[length];
        await stream.ReadExactlyAsync(data, ct);
        var message = ProtoMessage.Parse(data);
        if (log.Packets) log.Packet($"#{id} > {message}");
        return message;
    }

    public async Task SendAsync(ProtoMessage message, CancellationToken ct)
    {
        if (log.Packets) log.Packet($"#{id} < {message}");
        var data = message.ToArray();
        var frame = new byte[4 + data.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, data.Length);
        data.CopyTo(frame, 4);
        await stream.WriteAsync(frame, ct);
        await stream.FlushAsync(ct);
    }

    // has to go up every time or the game thinks it's offline, even twice in the same second
    public long NextServerTime() => _lastTime = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), _lastTime + 1);
}
