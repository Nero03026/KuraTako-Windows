using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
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
    public static byte[] Serialize(BsonDocument document) { var w = new Buf(); try { WriteDoc(ref w, document, 0); return w.ToArray(); } finally { w.Dispose(); } }
    public static BsonDocument Deserialize(ReadOnlySpan<byte> data) { var offset = 0; return (BsonDocument)ReadDoc(data, ref offset, false, 0); }

    private static void WriteDoc(ref Buf w, IEnumerable<KeyValuePair<string, object?>> entries, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("BSON 巢狀層級過深。");
        var start = w.Reserve(4);
        foreach (var (k, v) in entries)
        {
            if (k.Contains('\0')) throw new ArgumentException("BSON key cannot contain NUL.", nameof(k));
            switch (v)
            {
                case null: w.Byte(0x0A); w.CStr(k); break;
                case string s: w.Byte(0x02); w.CStr(k); var n = Encoding.UTF8.GetByteCount(s); w.I32(n + 1); w.Utf8(s, n); w.Byte(0); break;
                case bool b: w.Byte(0x08); w.CStr(k); w.Byte(b ? (byte)1 : (byte)0); break;
                case int i: w.Byte(0x10); w.CStr(k); w.I32(i); break;
                case long l: w.Byte(0x12); w.CStr(k); w.I64(l); break;
                case double d: w.Byte(0x01); w.CStr(k); w.F64(d); break;
                case BsonDocument doc: w.Byte(0x03); w.CStr(k); WriteDoc(ref w, doc, depth + 1); break;
                case IEnumerable<object?> list: w.Byte(0x04); w.CStr(k); WriteDoc(ref w, list.Select((x, idx) => new KeyValuePair<string, object?>(idx.ToString(CultureInfo.InvariantCulture), x)), depth + 1); break;
                default: throw new NotSupportedException($"不支援的 BSON 值型別：{v.GetType().Name}");
            }
        }
        w.Byte(0); w.PatchI32(start, w.Pos - start);
    }

    private static object ReadDoc(ReadOnlySpan<byte> data, ref int o, bool asArray, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("BSON 巢狀層級過深。");
        var start = o; var len = I32(data, ref o);
        if (len < 5 || (long)start + len > data.Length) throw new FormatException("BSON 文件長度無效。");
        var end = start + len; var body = data[..end];
        List<object?>? list = asArray ? [] : null; BsonDocument? doc = asArray ? null : [];
        while (o < end - 1)
        {
            var type = body[o++];
            if ((uint)o >= (uint)body.Length || body[o..].IndexOf((byte)0) is var nul && nul < 0) throw new FormatException("BSON 鍵名被截斷或未結束。");
            var key = Encoding.UTF8.GetString(body.Slice(o, nul)); o += nul + 1;
            var val = ReadVal(body, ref o, type, depth);
            if (asArray) list!.Add(val); else doc!.Add(key, val);
        }
        if (o != end - 1 || body[o] != 0) throw new FormatException("BSON 文件結尾無效。");
        o = end; return asArray ? list! : doc!;
    }

    private static object? ReadVal(ReadOnlySpan<byte> d, ref int o, byte type, int depth) => type switch
    {
        0x01 => BinaryPrimitives.ReadDoubleLittleEndian(Take(d, ref o, 8)),
        0x02 => I32(d, ref o) is var n && n >= 1 && Take(d, ref o, n) is var r && r[^1] == 0 ? Encoding.UTF8.GetString(r[..^1]) : throw new FormatException("BSON 字串無效或缺少 NUL 結尾。"),
        0x03 => ReadDoc(d, ref o, false, depth + 1),
        0x04 => ReadDoc(d, ref o, true, depth + 1),
        0x05 => I32(d, ref o) is var bn && bn >= 0 && Take(d, ref o, 1).Length == 1 ? Take(d, ref o, bn).ToArray() : throw new FormatException("BSON 二進位長度無效。"),
        0x07 => Take(d, ref o, 12).ToArray(),
        0x08 => Take(d, ref o, 1)[0] != 0,
        0x09 => BinaryPrimitives.ReadInt64LittleEndian(Take(d, ref o, 8)) is var ms and >= -62135596800000L and <= 253402300799999L ? DateTimeOffset.FromUnixTimeMilliseconds(ms) : throw new FormatException("BSON 日期超出範圍。"),
        0x0A or 0x7F or 0xFF => null,
        0x10 => I32(d, ref o),
        0x11 => BinaryPrimitives.ReadUInt64LittleEndian(Take(d, ref o, 8)),
        0x12 => BinaryPrimitives.ReadInt64LittleEndian(Take(d, ref o, 8)),
        0x13 => Take(d, ref o, 16).ToArray(),
        _ => throw new FormatException($"不支援的 BSON 型別 0x{type:X2}。"),
    };

    private static int I32(ReadOnlySpan<byte> d, ref int o) => BinaryPrimitives.ReadInt32LittleEndian(Take(d, ref o, 4));
    private static ReadOnlySpan<byte> Take(ReadOnlySpan<byte> d, ref int o, int len) { if (o < 0 || len < 0 || (long)o + len > d.Length) throw new FormatException("BSON 資料被截斷。"); var s = d.Slice(o, len); o += len; return s; }

    private ref struct Buf()
    {
        private byte[] _b = ArrayPool<byte>.Shared.Rent(256);
        public int Pos { get; private set; }
        private void Grow(int extra) { if (Pos + extra <= _b.Length) return; var n = ArrayPool<byte>.Shared.Rent(Math.Max(_b.Length * 2, Pos + extra)); _b.AsSpan(0, Pos).CopyTo(n); ArrayPool<byte>.Shared.Return(_b); _b = n; }
        public int Reserve(int n) { Grow(n); var p = Pos; Pos += n; return p; }
        public void Byte(byte v) { Grow(1); _b[Pos++] = v; }
        public void I32(int v) { Grow(4); BinaryPrimitives.WriteInt32LittleEndian(_b.AsSpan(Pos), v); Pos += 4; }
        public void PatchI32(int off, int v) => BinaryPrimitives.WriteInt32LittleEndian(_b.AsSpan(off), v);
        public void I64(long v) { Grow(8); BinaryPrimitives.WriteInt64LittleEndian(_b.AsSpan(Pos), v); Pos += 8; }
        public void F64(double v) { Grow(8); BinaryPrimitives.WriteDoubleLittleEndian(_b.AsSpan(Pos), v); Pos += 8; }
        public void Utf8(string s, int n) { Grow(n); Encoding.UTF8.GetBytes(s.AsSpan(), _b.AsSpan(Pos, n)); Pos += n; }
        public void CStr(string s) { var n = Encoding.UTF8.GetByteCount(s); Utf8(s, n); Byte(0); }
        public byte[] ToArray() => _b.AsSpan(0, Pos).ToArray();
        public void Dispose() { if (_b is not null) { ArrayPool<byte>.Shared.Return(_b); _b = null!; } }
    }
}

public static class MongoWireClient
{
    private const int OpMsg = 2013, MaxReplyBytes = 16 * 1024 * 1024;
    public static bool IsOk(BsonDocument? reply) => reply?["ok"] switch { double d => d == 1, int i => i == 1, long l => l == 1, bool b => b, _ => false };

    public static byte[] EncodeOpMsg(BsonDocument command, int requestId)
    {
        var body = Bson.Serialize(command);
        var msg = new byte[21 + body.Length]; var s = msg.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s, msg.Length); BinaryPrimitives.WriteInt32LittleEndian(s[4..], requestId); BinaryPrimitives.WriteInt32LittleEndian(s[12..], OpMsg);
        body.CopyTo(s[21..]); return msg;
    }

    public static BsonDocument DecodeOpMsg(ReadOnlySpan<byte> msg)
    {
        if (msg.Length < 21 || BinaryPrimitives.ReadInt32LittleEndian(msg) != msg.Length || BinaryPrimitives.ReadInt32LittleEndian(msg[12..]) != OpMsg) throw new FormatException("不是 OP_MSG 回應。");
        if (msg[20] != 0) throw new FormatException("不支援的 OP_MSG 區段類型。");
        var end = (BinaryPrimitives.ReadUInt32LittleEndian(msg[16..]) & 1) != 0 ? msg.Length - 4 : msg.Length;
        return end >= 26 ? Bson.Deserialize(msg[21..end]) : throw new FormatException("OP_MSG 訊息長度無效。");
    }

    public static async Task<BsonDocument?> RunCommandAsync(int port, BsonDocument command, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(5));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
        var stream = client.GetStream();
        await stream.WriteAsync(EncodeOpMsg(command, Random.Shared.Next(1, int.MaxValue)), cts.Token).ConfigureAwait(false);
        try
        {
            var hdr = new byte[4];
            if (!await ReadExactAsync(stream, hdr, cts.Token).ConfigureAwait(false)) return null;
            var len = BinaryPrimitives.ReadInt32LittleEndian(hdr);
            if (len is < 21 or > MaxReplyBytes) throw new FormatException("MongoDB 回應長度無效。");
            var msg = new byte[len]; hdr.CopyTo(msg, 0);
            return await ReadExactAsync(stream, msg.AsMemory(4), cts.Token).ConfigureAwait(false) ? DecodeOpMsg(msg) : null;
        }
        catch (IOException) { return null; }
    }

    private static async Task<bool> ReadExactAsync(NetworkStream s, Memory<byte> buf, CancellationToken ct) { for (var r = 0; r < buf.Length;) { var n = await s.ReadAsync(buf[r..], ct).ConfigureAwait(false); if (n == 0) return false; r += n; } return true; }
}

public enum RespReplyKind { Simple, Error, Integer, Bulk, Null, Array, Closed }
public sealed record RespReply(RespReplyKind Kind, string Text);

public static class RespClient
{
    private const int MaxBulkBytes = 16 * 1024 * 1024;
    public static Task<RespReply> ReadReplyAsync(Stream stream, CancellationToken cancellationToken = default) => new RespReader(stream).ReadReplyAsync(cancellationToken);

    public static byte[] Encode(IReadOnlyList<string> args)
    {
        Span<int> lens = args.Count <= 16 ? stackalloc int[args.Count] : new int[args.Count];
        var total = 3 + Digits(args.Count);
        for (var i = 0; i < args.Count; i++) total += 5 + Digits(lens[i] = Encoding.UTF8.GetByteCount(args[i])) + lens[i];
        var buf = new byte[total];
        var pos = Header(buf, 0, (byte)'*', args.Count);
        for (var i = 0; i < args.Count; i++) { pos = Header(buf, pos, (byte)'$', lens[i]); pos += Encoding.UTF8.GetBytes(args[i].AsSpan(), buf.AsSpan(pos)); buf[pos++] = (byte)'\r'; buf[pos++] = (byte)'\n'; }
        return buf;
    }

    private static int Header(byte[] b, int p, byte tag, int v) { b[p++] = tag; Utf8Formatter.TryFormat(v, b.AsSpan(p), out var w); p += w; b[p++] = (byte)'\r'; b[p++] = (byte)'\n'; return p; }
    private static int Digits(int n) => n < 10 ? 1 : n < 100 ? 2 : n < 1000 ? 3 : n < 10_000 ? 4 : n < 100_000 ? 5 : n < 1_000_000 ? 6 : n < 10_000_000 ? 7 : n < 100_000_000 ? 8 : n < 1_000_000_000 ? 9 : 10;

    public static async Task<RespReply> SendAsync(int port, string? password, IReadOnlyList<string> command, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(3));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
        var stream = client.GetStream(); var reader = new RespReader(stream);
        if (!string.IsNullOrEmpty(password)) { await stream.WriteAsync(Encode(["AUTH", password]), cts.Token).ConfigureAwait(false); var auth = await reader.ReadReplyAsync(cts.Token).ConfigureAwait(false); if (auth.Kind is RespReplyKind.Error or RespReplyKind.Closed) return auth; }
        await stream.WriteAsync(Encode(command), cts.Token).ConfigureAwait(false);
        return await reader.ReadReplyAsync(cts.Token).ConfigureAwait(false);
    }

    private sealed class RespReader(Stream stream)
    {
        private readonly byte[] _buf = new byte[4096];
        private int _start, _end, _scanned;

        public async Task<RespReply> ReadReplyAsync(CancellationToken ct)
        {
            string? line; try { line = await ReadLineAsync(ct).ConfigureAwait(false); } catch (IOException) { return new(RespReplyKind.Closed, string.Empty); }
            if (string.IsNullOrEmpty(line)) return new(RespReplyKind.Closed, string.Empty);
            var p = line[1..];
            return line[0] switch
            {
                '+' => new(RespReplyKind.Simple, p), '-' => new(RespReplyKind.Error, p), ':' => new(RespReplyKind.Integer, p),
                '*' => new(p == "-1" ? RespReplyKind.Null : RespReplyKind.Array, p), '$' => await ReadBulkAsync(p, ct).ConfigureAwait(false),
                _ => new(RespReplyKind.Error, $"無法解析的回應：{line}"),
            };
        }

        private async Task<RespReply> ReadBulkAsync(string payload, CancellationToken ct)
        {
            if (payload == "-1") return new(RespReplyKind.Null, string.Empty);
            if (!int.TryParse(payload, NumberStyles.None, CultureInfo.InvariantCulture, out var len) || len > MaxBulkBytes) return new(RespReplyKind.Error, $"無效的 RESP 長度：{payload}");
            byte[]? bytes; try { bytes = await ReadExactAsync(len + 2, ct).ConfigureAwait(false); } catch (IOException) { return new(RespReplyKind.Closed, string.Empty); }
            return bytes is null ? new(RespReplyKind.Closed, string.Empty) : bytes[len] == '\r' && bytes[len + 1] == '\n' ? new(RespReplyKind.Bulk, Encoding.UTF8.GetString(bytes, 0, len)) : new(RespReplyKind.Error, "RESP 字串缺少結尾 CRLF。");
        }

        private async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            _scanned = _start;
            while (true)
            {
                while (_scanned < _end)
                {
                    var rel = _buf.AsSpan(_scanned, _end - _scanned).IndexOf((byte)'\r');
                    if (rel < 0) { _scanned = _end; break; }
                    var idx = _scanned + rel; if (idx + 1 >= _end) { _scanned = idx; break; }
                    if (_buf[idx + 1] == '\n') { var line = Encoding.UTF8.GetString(_buf, _start, idx - _start); _start = _scanned = idx + 2; return line; }
                    _scanned = idx + 1;
                }
                if (!await FillAsync(ct).ConfigureAwait(false)) return null;
            }
        }

        private async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
        {
            var res = new byte[count];
            for (var c = 0; c < count;) { if (_start == _end && !await FillAsync(ct).ConfigureAwait(false)) return null; var n = Math.Min(count - c, _end - _start); Buffer.BlockCopy(_buf, _start, res, c, n); _start = _scanned = _start + n; c += n; }
            return res;
        }

        private async Task<bool> FillAsync(CancellationToken ct)
        {
            if (_start > 0 && (_start == _end || _end == _buf.Length)) { var rem = _end - _start; if (rem > 0) Buffer.BlockCopy(_buf, _start, _buf, 0, rem); _scanned = Math.Max(0, _scanned - _start); _end = rem; _start = 0; }
            if (_end == _buf.Length) throw new IOException("RESP 回應行過長。");
            var read = await stream.ReadAsync(_buf.AsMemory(_end), ct).ConfigureAwait(false);
            if (read == 0) return false; _end += read; return true;
        }
    }
}
