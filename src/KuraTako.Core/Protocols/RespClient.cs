using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KuraTako.Core.Protocols;

public enum RespReplyKind { Simple, Error, Integer, Bulk, Null, Array, Closed }

public sealed record RespReply(RespReplyKind Kind, string Text)
{
    public bool IsError => Kind == RespReplyKind.Error;
}

/// <summary>
/// Minimal RESP2 client for loopback Redis / Valkey: enough for PING, AUTH and SHUTDOWN, so stopping an
/// instance does not depend on redis-cli being shipped next to the server (it often isn't on Windows).
/// </summary>
public static class RespClient
{
    public static byte[] Encode(IReadOnlyList<string> args)
    {
        var sb = new StringBuilder();
        sb.Append('*').Append(args.Count).Append("\r\n");
        foreach (var arg in args)
            sb.Append('$').Append(Encoding.UTF8.GetByteCount(arg)).Append("\r\n").Append(arg).Append("\r\n");
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    /// <summary>
    /// Sends AUTH (when <paramref name="password"/> is set) and then <paramref name="command"/> to 127.0.0.1.
    /// Returns the command's reply, the AUTH error if authentication failed, or <see cref="RespReplyKind.Closed"/>
    /// if the server closed the connection without replying (which is what a successful SHUTDOWN does).
    /// </summary>
    /// <exception cref="SocketException">Nothing is listening on the port.</exception>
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

    /// <summary>Reads one reply. Exposed for tests; works on any stream.</summary>
    public static Task<RespReply> ReadReplyAsync(Stream stream, CancellationToken cancellationToken = default) =>
        new RespReader(stream).ReadReplyAsync(cancellationToken);

    private sealed class RespReader(Stream stream)
    {
        private readonly byte[] _buffer = new byte[4096];
        private int _start;
        private int _end;

        public async Task<RespReply> ReadReplyAsync(CancellationToken ct)
        {
            string? line;
            try
            {
                line = await ReadLineAsync(ct).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return new RespReply(RespReplyKind.Closed, string.Empty);
            }
            if (line is null || line.Length == 0) return new RespReply(RespReplyKind.Closed, string.Empty);

            var payload = line[1..];
            switch (line[0])
            {
                case '+': return new RespReply(RespReplyKind.Simple, payload);
                case '-': return new RespReply(RespReplyKind.Error, payload);
                case ':': return new RespReply(RespReplyKind.Integer, payload);
                case '*': return new RespReply(payload == "-1" ? RespReplyKind.Null : RespReplyKind.Array, payload);
                case '$':
                    if (!int.TryParse(payload, out var length) || length < 0) return new RespReply(RespReplyKind.Null, string.Empty);
                    var bytes = await ReadExactAsync(length + 2, ct).ConfigureAwait(false);
                    return bytes is null
                        ? new RespReply(RespReplyKind.Closed, string.Empty)
                        : new RespReply(RespReplyKind.Bulk, Encoding.UTF8.GetString(bytes, 0, length));
                default:
                    return new RespReply(RespReplyKind.Error, $"無法解析的回應：{line}");
            }
        }

        private async Task<string?> ReadLineAsync(CancellationToken ct)
        {
            while (true)
            {
                for (var i = _start; i + 1 < _end; i++)
                {
                    if (_buffer[i] != '\r' || _buffer[i + 1] != '\n') continue;
                    var line = Encoding.UTF8.GetString(_buffer, _start, i - _start);
                    _start = i + 2;
                    return line;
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
                Buffer.BlockCopy(_buffer, _start, result, copied, n);
                _start += n;
                copied += n;
            }
            return result;
        }

        private async Task<bool> FillAsync(CancellationToken ct)
        {
            if (_start > 0)
            {
                Buffer.BlockCopy(_buffer, _start, _buffer, 0, _end - _start);
                _end -= _start;
                _start = 0;
            }
            if (_end == _buffer.Length) throw new IOException("RESP 回應行過長。");
            var read = await stream.ReadAsync(_buffer.AsMemory(_end), ct).ConfigureAwait(false);
            if (read == 0) return false;
            _end += read;
            return true;
        }
    }
}
