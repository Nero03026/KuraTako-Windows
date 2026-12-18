using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KuraTako.Core.Protocols;

public sealed class BsonDocument : List<KeyValuePair<string, object?>>
{
    public void Add(string key, object? value) => Add(new KeyValuePair<string, object?>(key, value));
    public object? this[string key] => this.FirstOrDefault(kv => kv.Key == key).Value;
}

public static class Bson
{
    private const int MaxDepth = 64;

    public static byte[] Serialize(BsonDocument document)
    {
        var w = new BufferWriter();
        try { WriteDocument(ref w, document, 0); return w.ToArray(); }
        finally { w.Dispose(); }
    }

    public static BsonDocument Deserialize(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        return (BsonDocument)ReadDocument(data, ref offset, false, 0);
    }

    private static void WriteDocument(ref BufferWriter w, BsonDocument doc, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("BSON 巢狀層級過深。");
        var start = w.Reserve(4);
        foreach (var (key, value) in doc) WriteElement(ref w, key, value, depth);
        w.WriteByte(0);
        w.PatchInt32(start, w.Position - start);
    }

    private static void WriteArray(ref BufferWriter w, IEnumerable<object?> list, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("BSON 巢狀層級過深。");
        var start = w.Reserve(4);
        var idx = 0;
        foreach (var item in list) WriteElement(ref w, (idx++).ToString(CultureInfo.InvariantCulture), item, depth);
        w.WriteByte(0);
        w.PatchInt32(start, w.Position - start);
    }

    private static void WriteElement(ref BufferWriter w, string key, object? value, int depth)
    {
        if (key.Contains('\0')) throw new ArgumentException("BSON key cannot contain NUL.", nameof(key));
        switch (value)
        {
            case null: w.WriteByte(0x0A); w.WriteCString(key); break;
            case string s:
                w.WriteByte(0x02); w.WriteCString(key);
                var len = Encoding.UTF8.GetByteCount(s);
                w.WriteInt32(len + 1); w.WriteUtf8(s, len); w.WriteByte(0);
                break;
            case bool b: w.WriteByte(0x08); w.WriteCString(key); w.WriteByte(b ? (byte)1 : (byte)0); break;
            case int i: w.WriteByte(0x10); w.WriteCString(key); w.WriteInt32(i); break;
            case long l: w.WriteByte(0x12); w.WriteCString(key); w.WriteInt64(l); break;
            case double d: w.WriteByte(0x01); w.WriteCString(key); w.WriteDouble(d); break;
            case BsonDocument doc: w.WriteByte(0x03); w.WriteCString(key); WriteDocument(ref w, doc, depth + 1); break;
            case IEnumerable<object?> list: w.WriteByte(0x04); w.WriteCString(key); WriteArray(ref w, list, depth + 1); break;
            default: throw new NotSupportedException($"不支援的 BSON 值型別：{value.GetType().Name}");
        }
    }

    private static object ReadDocument(ReadOnlySpan<byte> data, ref int offset, bool asArray, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("BSON 巢狀層級過深。");
        var start = offset;
        var length = ReadInt32(data, ref offset);
        var endLong = (long)start + length;
        if (length < 5 || endLong > data.Length) throw new FormatException("BSON 文件長度無效。");
        var end = (int)endLong;
        var body = data[..end];
        List<object?>? list = asArray ? [] : null;
        BsonDocument? doc = asArray ? null : [];

        while (offset < end - 1)
        {
            var type = body[offset++];
            var key = ReadCString(body, ref offset);
            var val = ReadValue(body, ref offset, type, depth);
            if (asArray) list!.Add(val); else doc!.Add(key, val);
        }
        if (offset != end - 1 || body[offset] != 0) throw new FormatException("BSON 文件結尾無效。");
        offset = end;
        return asArray ? list! : doc!;
    }

    private static object? ReadValue(ReadOnlySpan<byte> data, ref int offset, byte type, int depth) => type switch
    {
        0x01 => BinaryPrimitives.ReadDoubleLittleEndian(Take(data, ref offset, 8)),
        0x02 => ReadBsonString(data, ref offset),
        0x03 => ReadDocument(data, ref offset, false, depth + 1),
        0x04 => ReadDocument(data, ref offset, true, depth + 1),
        0x05 => ReadBinary(data, ref offset),
        0x07 => Take(data, ref offset, 12).ToArray(),
        0x08 => Take(data, ref offset, 1)[0] != 0,
        0x09 => ReadDate(data, ref offset),
        0x0A or 0x7F or 0xFF => null,
        0x10 => ReadInt32(data, ref offset),
        0x11 => BinaryPrimitives.ReadUInt64LittleEndian(Take(data, ref offset, 8)),
        0x12 => BinaryPrimitives.ReadInt64LittleEndian(Take(data, ref offset, 8)),
        0x13 => Take(data, ref offset, 16).ToArray(),
        _ => throw new FormatException($"不支援的 BSON 型別 0x{type:X2}。"),
    };

    private static string ReadBsonString(ReadOnlySpan<byte> data, ref int offset)
    {
        var len = ReadInt32(data, ref offset);
        if (len < 1) throw new FormatException("BSON 字串長度無效。");
        var raw = Take(data, ref offset, len);
        if (raw[^1] != 0) throw new FormatException("BSON 字串缺少 NUL 結尾。");
        return Encoding.UTF8.GetString(raw[..^1]);
    }

    private static byte[] ReadBinary(ReadOnlySpan<byte> data, ref int offset)
    {
        var len = ReadInt32(data, ref offset);
        if (len < 0) throw new FormatException("BSON 二進位長度無效。");
        _ = Take(data, ref offset, 1);
        return Take(data, ref offset, len).ToArray();
    }

    private static DateTimeOffset ReadDate(ReadOnlySpan<byte> data, ref int offset)
    {
        var ms = BinaryPrimitives.ReadInt64LittleEndian(Take(data, ref offset, 8));
        return ms is >= -62135596800000L and <= 253402300799999L
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : throw new FormatException("BSON 日期超出範圍。");
    }

    private static int ReadInt32(ReadOnlySpan<byte> data, ref int offset) =>
        BinaryPrimitives.ReadInt32LittleEndian(Take(data, ref offset, 4));

    private static string ReadCString(ReadOnlySpan<byte> data, ref int offset)
    {
        if ((uint)offset >= (uint)data.Length) throw new FormatException("BSON 鍵名被截斷。");
        var nul = data[offset..].IndexOf((byte)0);
        if (nul < 0) throw new FormatException("BSON 鍵名未結束。");
        var s = Encoding.UTF8.GetString(data.Slice(offset, nul));
        offset += nul + 1;
        return s;
    }

    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> data, ref int offset, int length)
    {
        if (offset < 0 || length < 0 || (long)offset + length > data.Length) throw new FormatException("BSON 資料被截斷。");
        var slice = data.Slice(offset, length);
        offset += length;
        return slice;
    }

    private ref struct BufferWriter
    {
        private byte[] _buf;
        public int Position { get; private set; }
        public BufferWriter() => _buf = ArrayPool<byte>.Shared.Rent(256);

        private void Ensure(int extra)
        {
            if (Position + extra <= _buf.Length) return;
            var next = ArrayPool<byte>.Shared.Rent(Math.Max(_buf.Length * 2, Position + extra));
            _buf.AsSpan(0, Position).CopyTo(next);
            ArrayPool<byte>.Shared.Return(_buf);
            _buf = next;
        }

        public int Reserve(int count) { Ensure(count); var p = Position; Position += count; return p; }
        public void WriteByte(byte b) { Ensure(1); _buf[Position++] = b; }
        public void WriteInt32(int v) { Ensure(4); BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(Position), v); Position += 4; }
        public void PatchInt32(int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(_buf.AsSpan(off), v);
        public void WriteInt64(long v) { Ensure(8); BinaryPrimitives.WriteInt64LittleEndian(_buf.AsSpan(Position), v); Position += 8; }
        public void WriteDouble(double v) { Ensure(8); BinaryPrimitives.WriteDoubleLittleEndian(_buf.AsSpan(Position), v); Position += 8; }
        public void WriteUtf8(string s, int len) { Ensure(len); Encoding.UTF8.GetBytes(s.AsSpan(), _buf.AsSpan(Position, len)); Position += len; }
        public void WriteCString(string s) { var n = Encoding.UTF8.GetByteCount(s); Ensure(n + 1); Encoding.UTF8.GetBytes(s.AsSpan(), _buf.AsSpan(Position, n)); Position += n; _buf[Position++] = 0; }
        public byte[] ToArray() => _buf.AsSpan(0, Position).ToArray();
        public void Dispose() { if (_buf is not null) { ArrayPool<byte>.Shared.Return(_buf); _buf = null!; } }
    }
}

public static class MongoWireClient
{
    private const int OpMsg = 2013;
    private const int MaxReplyBytes = 16 * 1024 * 1024;

    public static byte[] EncodeOpMsg(BsonDocument command, int requestId)
    {
        var body = Bson.Serialize(command);
        var msg = new byte[21 + body.Length];
        var span = msg.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(span, msg.Length);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], requestId);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], OpMsg);
        body.CopyTo(span[21..]);
        return msg;
    }

    public static BsonDocument DecodeOpMsg(ReadOnlySpan<byte> message)
    {
        if (message.Length < 21 || BinaryPrimitives.ReadInt32LittleEndian(message) != message.Length ||
            BinaryPrimitives.ReadInt32LittleEndian(message[12..]) != OpMsg)
            throw new FormatException("不是 OP_MSG 回應。");
        if (message[20] != 0) throw new FormatException("不支援的 OP_MSG 區段類型。");
        var bodyEnd = (BinaryPrimitives.ReadUInt32LittleEndian(message[16..]) & 1) != 0 ? message.Length - 4 : message.Length;
        if (bodyEnd < 26) throw new FormatException("OP_MSG 訊息長度無效。");
        return Bson.Deserialize(message[21..bodyEnd]);
    }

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
            var msg = new byte[length];
            header.CopyTo(msg, 0);
            return await ReadExactAsync(stream, msg.AsMemory(4), cts.Token).ConfigureAwait(false) ? DecodeOpMsg(msg) : null;
        }
        catch (IOException) { return null; }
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
        for (var read = 0; read < buffer.Length;)
        {
            var n = await stream.ReadAsync(buffer[read..], ct).ConfigureAwait(false);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }
}
