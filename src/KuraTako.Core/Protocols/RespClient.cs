using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KuraTako.Core.Protocols;

public enum RespReplyKind { Simple, Error, Integer, Bulk, Null, Array, Closed }
public sealed record RespReply(RespReplyKind Kind, string Text);

public static class RespClient
{
    private const int MaxBulkBytes = 16 * 1024 * 1024;

    public static byte[] Encode(IReadOnlyList<string> args)
    {
        Span<int> lens = args.Count <= 16 ? stackalloc int[args.Count] : new int[args.Count];
        var total = 3 + Digits(args.Count);
        for (var i = 0; i < args.Count; i++) total += 5 + Digits(lens[i] = Encoding.UTF8.GetByteCount(args[i])) + lens[i];

        var buf = new byte[total];
        var pos = WriteHeader(buf, 0, (byte)'*', args.Count);
        for (var i = 0; i < args.Count; i++)
        {
            pos = WriteHeader(buf, pos, (byte)'$', lens[i]);
            pos += Encoding.UTF8.GetBytes(args[i].AsSpan(), buf.AsSpan(pos));
            buf[pos++] = (byte)'\r'; buf[pos++] = (byte)'\n';
        }
        return buf;
    }

    private static int WriteHeader(byte[] buf, int pos, byte tag, int value)
    {
        buf[pos++] = tag;
        Utf8Formatter.TryFormat(value, buf.AsSpan(pos), out var w);
        pos += w;
        buf[pos++] = (byte)'\r'; buf[pos++] = (byte)'\n';
        return pos;
    }

    private static int Digits(int n) => n < 10 ? 1 : n < 100 ? 2 : n < 1000 ? 3 : n < 10_000 ? 4 : n < 100_000 ? 5 : n < 1_000_000 ? 6 : n < 10_000_000 ? 7 : n < 100_000_000 ? 8 : n < 1_000_000_000 ? 9 : 10;

    public static async Task<RespReply> SendAsync(int port, string? password, IReadOnlyList<string> command,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(3));
        using var client = new TcpClient(AddressFamily.InterNetwork);
        await client.ConnectAsync(IPAddress.Loopback, port, cts.Token).ConfigureAwait(false);
        var stream = client.GetStream();
        var reader = new RespReader(stream);

        if (!string.IsNullOrEmpty(password))
        {
            await stream.WriteAsync(Encode(["AUTH", password]), cts.Token).ConfigureAwait(false);
            var auth = await reader.ReadReplyAsync(cts.Token).ConfigureAwait(false);
            if (auth.Kind is RespReplyKind.Error or RespReplyKind.Closed) return auth;
        }
        await stream.WriteAsync(Encode(command), cts.Token).ConfigureAwait(false);
        return await reader.ReadReplyAsync(cts.Token).ConfigureAwait(false);
    }

    public static Task<RespReply> ReadReplyAsync(Stream stream, CancellationToken cancellationToken = default) =>
        new RespReader(stream).ReadReplyAsync(cancellationToken);

    private sealed class RespReader(Stream stream)
    {
        private readonly byte[] _buf = new byte[4096];
        private int _start, _end, _scanned;

        public async Task<RespReply> ReadReplyAsync(CancellationToken ct)
        {
            string? line;
            try { line = await ReadLineAsync(ct).ConfigureAwait(false); }
            catch (IOException) { return new(RespReplyKind.Closed, string.Empty); }
            if (string.IsNullOrEmpty(line)) return new(RespReplyKind.Closed, string.Empty);

            var payload = line[1..];
            return line[0] switch
            {
                '+' => new(RespReplyKind.Simple, payload),
                '-' => new(RespReplyKind.Error, payload),
                ':' => new(RespReplyKind.Integer, payload),
                '*' => new(payload == "-1" ? RespReplyKind.Null : RespReplyKind.Array, payload),
                '$' => await ReadBulkAsync(payload, ct).ConfigureAwait(false),
                _ => new(RespReplyKind.Error, $"無法解析的回應：{line}"),
            };
        }

        private async Task<RespReply> ReadBulkAsync(string payload, CancellationToken ct)
        {
            if (payload == "-1") return new(RespReplyKind.Null, string.Empty);
            if (!int.TryParse(payload, NumberStyles.None, CultureInfo.InvariantCulture, out var length) || length > MaxBulkBytes)
                return new(RespReplyKind.Error, $"無效的 RESP 長度：{payload}");
            byte[]? bytes;
            try { bytes = await ReadExactAsync(length + 2, ct).ConfigureAwait(false); }
            catch (IOException) { return new(RespReplyKind.Closed, string.Empty); }
            if (bytes is null) return new(RespReplyKind.Closed, string.Empty);
            return bytes[length] == '\r' && bytes[length + 1] == '\n'
                ? new(RespReplyKind.Bulk, Encoding.UTF8.GetString(bytes, 0, length))
                : new(RespReplyKind.Error, "RESP 字串缺少結尾 CRLF。");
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
                    var idx = _scanned + rel;
                    if (idx + 1 >= _end) { _scanned = idx; break; }
                    if (_buf[idx + 1] == '\n')
                    {
                        var line = Encoding.UTF8.GetString(_buf, _start, idx - _start);
                        _start = _scanned = idx + 2;
                        return line;
                    }
                    _scanned = idx + 1;
                }
                if (!await FillAsync(ct).ConfigureAwait(false)) return null;
            }
        }

        private async Task<byte[]?> ReadExactAsync(int count, CancellationToken ct)
        {
            var result = new byte[count];
            var copied = 0;
            while (copied < count)
            {
                if (_start == _end && !await FillAsync(ct).ConfigureAwait(false)) return null;
                var n = Math.Min(count - copied, _end - _start);
                Buffer.BlockCopy(_buf, _start, result, copied, n);
                _start = _scanned = _start + n;
                copied += n;
            }
            return result;
        }

        private async Task<bool> FillAsync(CancellationToken ct)
        {
            if (_start > 0 && (_start == _end || _end == _buf.Length))
            {
                var rem = _end - _start;
                if (rem > 0) Buffer.BlockCopy(_buf, _start, _buf, 0, rem);
                _scanned = Math.Max(0, _scanned - _start);
                _end = rem; _start = 0;
            }
            if (_end == _buf.Length) throw new IOException("RESP 回應行過長。");
            var read = await stream.ReadAsync(_buf.AsMemory(_end), ct).ConfigureAwait(false);
            if (read == 0) return false;
            _end += read;
            return true;
        }
    }
}
