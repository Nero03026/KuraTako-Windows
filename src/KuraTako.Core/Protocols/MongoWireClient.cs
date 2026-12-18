using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KuraTako.Core.Protocols;

/// <summary>
/// Ordered BSON document. Supported values: string, int, long, double, bool, null, nested
/// <see cref="BsonDocument"/> and arrays (<see cref="IReadOnlyList{T}"/> of object?). Reading also yields
/// byte[] for binary / ObjectId / Decimal128, <see cref="DateTimeOffset"/> for dates and ulong for timestamps.
/// </summary>
public sealed class BsonDocument : List<KeyValuePair<string, object?>>
{
    public void Add(string key, object? value) => Add(new KeyValuePair<string, object?>(key, value));

    public object? this[string key] => this.FirstOrDefault(kv => kv.Key == key).Value;

    public bool ContainsKey(string key) => this.Any(kv => kv.Key == key);
}

public static class Bson
{
    public static byte[] Serialize(BsonDocument document)
    {
        using var ms = new MemoryStream();
        WriteDocument(ms, document.Select(kv => (kv.Key, kv.Value)));
        return ms.ToArray();
    }

    public static BsonDocument Deserialize(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        var doc = ReadDocument(data, ref offset, asArray: false) as BsonDocument;
        return doc!;
    }

    private static void WriteDocument(MemoryStream ms, IEnumerable<(string Key, object? Value)> elements)
    {
        var start = ms.Position;
        Span<byte> int32 = stackalloc byte[4];
        ms.Write(int32); // length placeholder
        foreach (var (key, value) in elements) WriteElement(ms, key, value);
        ms.WriteByte(0);
        var end = ms.Position;
        BinaryPrimitives.WriteInt32LittleEndian(int32, checked((int)(end - start)));
        ms.Position = start;
        ms.Write(int32);
        ms.Position = end;
    }

    private static void WriteElement(MemoryStream ms, string key, object? value)
    {
        if (key.Contains('\0')) throw new ArgumentException("BSON key cannot contain NUL.", nameof(key));
        Span<byte> buf = stackalloc byte[8];
        switch (value)
        {
            case null:
                ms.WriteByte(0x0A); WriteCString(ms, key);
                break;
            case string s:
                ms.WriteByte(0x02); WriteCString(ms, key);
                var bytes = Encoding.UTF8.GetBytes(s);
                BinaryPrimitives.WriteInt32LittleEndian(buf, bytes.Length + 1);
                ms.Write(buf[..4]); ms.Write(bytes); ms.WriteByte(0);
                break;
            case bool b:
                ms.WriteByte(0x08); WriteCString(ms, key); ms.WriteByte(b ? (byte)1 : (byte)0);
                break;
            case int i:
                ms.WriteByte(0x10); WriteCString(ms, key);
                BinaryPrimitives.WriteInt32LittleEndian(buf, i); ms.Write(buf[..4]);
                break;
            case long l:
                ms.WriteByte(0x12); WriteCString(ms, key);
                BinaryPrimitives.WriteInt64LittleEndian(buf, l); ms.Write(buf);
                break;
            case double d:
                ms.WriteByte(0x01); WriteCString(ms, key);
                BinaryPrimitives.WriteDoubleLittleEndian(buf, d); ms.Write(buf);
                break;
            case BsonDocument doc:
                ms.WriteByte(0x03); WriteCString(ms, key);
                WriteDocument(ms, doc.Select(kv => (kv.Key, kv.Value)));
                break;
            case IEnumerable<object?> list:
                ms.WriteByte(0x04); WriteCString(ms, key);
                WriteDocument(ms, list.Select((v, idx) => (idx.ToString(System.Globalization.CultureInfo.InvariantCulture), v)));
                break;
            default:
                throw new NotSupportedException($"不支援的 BSON 值型別：{value.GetType().Name}");
        }
    }

    private static void WriteCString(MemoryStream ms, string value)
    {
        ms.Write(Encoding.UTF8.GetBytes(value));
        ms.WriteByte(0);
    }

    private static object ReadDocument(ReadOnlySpan<byte> data, ref int offset, bool asArray)
    {
        var length = ReadInt32(data, ref offset);
        var end = offset - 4 + length;
        if (length < 5 || end > data.Length) throw new FormatException("BSON 文件長度無效。");
        var doc = new BsonDocument();
        var list = new List<object?>();
        while (offset < end - 1)
        {
            var type = data[offset++];
            var key = ReadCString(data, ref offset);
            var value = ReadValue(data, ref offset, type);
            if (asArray) list.Add(value); else doc.Add(key, value);
        }
        if (data[offset] != 0) throw new FormatException("BSON 文件結尾無效。");
        offset = end;
        return asArray ? list : doc;
    }

    private static object? ReadValue(ReadOnlySpan<byte> data, ref int offset, byte type)
    {
        switch (type)
        {
            case 0x01: { var v = BinaryPrimitives.ReadDoubleLittleEndian(Slice(data, offset, 8)); offset += 8; return v; }
            case 0x02:
            {
                var len = ReadInt32(data, ref offset);
                if (len < 1) throw new FormatException("BSON 字串長度無效。");
                var s = Encoding.UTF8.GetString(Slice(data, offset, len - 1));
                offset += len;
                return s;
            }
            case 0x03: return ReadDocument(data, ref offset, asArray: false);
            case 0x04: return ReadDocument(data, ref offset, asArray: true);
            case 0x05:
            {
                var len = ReadInt32(data, ref offset);
                var bytes = Slice(data, offset + 1, len).ToArray();
                offset += 1 + len;
                return bytes;
            }
            case 0x07: { var v = Slice(data, offset, 12).ToArray(); offset += 12; return v; }
            case 0x08: return Slice(data, offset++, 1)[0] != 0;
            case 0x09:
            {
                var ms = BinaryPrimitives.ReadInt64LittleEndian(Slice(data, offset, 8));
                offset += 8;
                return DateTimeOffset.FromUnixTimeMilliseconds(ms);
            }
            case 0x0A or 0x7F or 0xFF: return null;
            case 0x10: return ReadInt32(data, ref offset);
            case 0x11: { var v = BinaryPrimitives.ReadUInt64LittleEndian(Slice(data, offset, 8)); offset += 8; return v; }
            case 0x12: { var v = BinaryPrimitives.ReadInt64LittleEndian(Slice(data, offset, 8)); offset += 8; return v; }
            case 0x13: { var v = Slice(data, offset, 16).ToArray(); offset += 16; return v; }
            default: throw new FormatException($"不支援的 BSON 型別 0x{type:X2}。");
        }
    }

    private static int ReadInt32(ReadOnlySpan<byte> data, ref int offset)
    {
        var v = BinaryPrimitives.ReadInt32LittleEndian(Slice(data, offset, 4));
        offset += 4;
        return v;
    }

    private static string ReadCString(ReadOnlySpan<byte> data, ref int offset)
    {
        var nul = data[offset..].IndexOf((byte)0);
        if (nul < 0) throw new FormatException("BSON 鍵名未結束。");
        var s = Encoding.UTF8.GetString(data.Slice(offset, nul));
        offset += nul + 1;
        return s;
    }

    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> data, int offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > data.Length) throw new FormatException("BSON 資料被截斷。");
        return data.Slice(offset, length);
    }
}

/// <summary>
/// Sends single commands to a loopback mongod over OP_MSG (MongoDB 3.6+), so shutdown and replica-set
/// initiation don't depend on mongosh, which is a separate download on Windows.
/// </summary>
public static class MongoWireClient
{
    private const int OpMsg = 2013;
    private const int MaxReplyBytes = 16 * 1024 * 1024;

    public static byte[] EncodeOpMsg(BsonDocument command, int requestId)
    {
        var body = Bson.Serialize(command);
        var message = new byte[16 + 4 + 1 + body.Length];
        var span = message.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, message.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], requestId);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], 0);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], OpMsg);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 0); // flagBits
        span[20] = 0; // section kind 0: body
        body.CopyTo(span[21..]);
        return message;
    }

    /// <summary>Parses an OP_MSG reply (header included) into its body document.</summary>
    public static BsonDocument DecodeOpMsg(ReadOnlySpan<byte> message)
    {
        if (message.Length < 21 || BinaryPrimitives.ReadInt32LittleEndian(message[12..]) != OpMsg)
            throw new FormatException("不是 OP_MSG 回應。");
        if (message[20] != 0) throw new FormatException("不支援的 OP_MSG 區段類型。");
        return Bson.Deserialize(message[21..]);
    }

    /// <summary>
    /// Runs <paramref name="command"/> (which must include <c>$db</c>) against 127.0.0.1:<paramref name="port"/>.
    /// Returns null if the server closed the connection without replying, as a successful shutdown does.
    /// </summary>
    /// <exception cref="SocketException">Nothing is listening on the port.</exception>
    public static async Task<BsonDocument?> RunCommandAsync(int port, BsonDocument command,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
        var stream = client.GetStream();
        await stream.WriteAsync(EncodeOpMsg(command, Random.Shared.Next(1, int.MaxValue)), cts.Token).ConfigureAwait(false);

        try
        {
            var header = new byte[4];
            if (!await ReadExactAsync(stream, header, cts.Token).ConfigureAwait(false)) return null;
            var length = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (length is < 21 or > MaxReplyBytes) throw new FormatException("MongoDB 回應長度無效。");
            var message = new byte[length];
            header.CopyTo(message, 0);
            if (!await ReadExactAsync(stream, message.AsMemory(4), cts.Token).ConfigureAwait(false)) return null;
            return DecodeOpMsg(message);
        }
        catch (IOException)
        {
            return null;
        }
    }

    public static bool IsOk(BsonDocument? reply) => reply?["ok"] switch
    {
        double d => d == 1,
        int i => i == 1,
        long l => l == 1,
        bool b => b,
        _ => false,
    };

    private static async Task<bool> ReadExactAsync(NetworkStream stream, Memory<byte> buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[read..], ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
