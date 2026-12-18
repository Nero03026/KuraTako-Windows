using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Unicode;

namespace KuraTako.Core.Processes;

public sealed record CommandSpec(string ExecutablePath, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string? WorkingDirectory { get; init; }
    public string DisplayText => string.Join(' ', new[] { ExecutablePath }.Concat(Arguments).Select(Quote));
    private static string Quote(string v) => v.Length == 0 || v.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{v.Replace("\"", "\\\"")}\"" : v;
}

public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut = false)
{
    public bool Succeeded => ExitCode == 0 && !TimedOut;
}

public sealed class RingBuffer<T>(int capacity)
{
    private readonly T[] _items = new T[Math.Max(1, capacity)];
    private int _head;

    public int Capacity => _items.Length;
    public int Count { get; private set; }

    public void Add(T item)
    {
        if (Count < Capacity)
        {
            var idx = _head + Count++;
            _items[idx >= Capacity ? idx - Capacity : idx] = item;
        }
        else
        {
            _items[_head] = item;
            if (++_head == Capacity) _head = 0;
        }
    }

    public void AddRange(IEnumerable<T> items) { foreach (var item in items) Add(item); }
    public void Clear() { Array.Clear(_items); _head = Count = 0; }

    public List<T> ToList()
    {
        var list = new List<T>(Count);
        if (Count == 0) return list;
        var first = Math.Min(Count, Capacity - _head);
        list.AddRange(_items.AsSpan(_head, first));
        if (Count > first) list.AddRange(_items.AsSpan(0, Count - first));
        return list;
    }
}

public static class ConsoleText
{
    private const int MaxLineBytes = 1024 * 1024;
    private static readonly Lazy<Encoding> AnsiEncoding = new(CreateAnsiEncoding);
    public static Encoding Ansi => AnsiEncoding.Value;

    public static string DecodeLine(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > 0 && bytes[^1] == '\r') bytes = bytes[..^1];
        var text = Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Ansi.GetString(bytes);
        return AnsiText.Strip(text);
    }

    public static Task PumpLinesAsync(Stream stream, Action<string> onLine, CancellationToken cancellationToken = default) =>
        PumpLineBatchesAsync(stream, batch => { for (var i = 0; i < batch.Count; i++) onLine(batch[i]); }, cancellationToken);

    public static async Task PumpLineBatchesAsync(Stream stream, Action<IReadOnlyList<string>> onBatch, CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        var pending = new MemoryStream();
        var batch = new List<string>(32);
        var afterCr = false;
        try
        {
            while (true)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, 8192), cancellationToken).ConfigureAwait(false);
                if (read == 0) break;
                var span = buffer.AsSpan(0, read);
                for (var pos = 0; pos < read;)
                {
                    if (afterCr) { afterCr = false; if (span[pos] == '\n') { pos++; continue; } }
                    var nl = span[pos..].IndexOfAny((byte)'\n', (byte)'\r');
                    if (nl < 0) { AppendPending(pending, span[pos..]); break; }
                    var seg = span.Slice(pos, nl);
                    if (pending.Length == 0) { if (seg.Length > 0) AddDecoded(batch, seg); }
                    else
                    {
                        AppendPending(pending, seg);
                        AddDecoded(batch, pending.GetBuffer().AsSpan(0, (int)pending.Length));
                        pending.SetLength(0);
                    }
                    afterCr = span[pos + nl] == '\r';
                    pos += nl + 1;
                }
                if (batch.Count > 0) { onBatch(batch); batch.Clear(); }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        if (pending.Length > 0)
        {
            AddDecoded(batch, pending.GetBuffer().AsSpan(0, (int)pending.Length));
            if (batch.Count > 0) onBatch(batch);
        }
    }

    private static void AppendPending(MemoryStream pending, ReadOnlySpan<byte> seg)
    {
        var room = MaxLineBytes - (int)pending.Length;
        if (room > 0 && seg.Length > 0) pending.Write(seg[..Math.Min(seg.Length, room)]);
    }

    private static void AddDecoded(List<string> batch, ReadOnlySpan<byte> bytes)
    {
        var line = DecodeLine(bytes);
        if (line.Length > 0) batch.Add(line);
    }

    private static Encoding CreateAnsiEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var enc = Encoding.GetEncoding(0);
            return enc.CodePage == Encoding.UTF8.CodePage ? Encoding.Latin1 : enc;
        }
        catch (Exception e) when (e is NotSupportedException or ArgumentException) { return Encoding.Latin1; }
    }
}

public static class AnsiText
{
    public static string Strip(string text)
    {
        var span = text.AsSpan();
        var esc = span.IndexOf('\u001b');
        if (esc < 0) return text;
        var sb = new StringBuilder(text.Length);
        var pos = 0;
        while (esc >= 0)
        {
            var idx = pos + esc;
            if (idx > pos) sb.Append(span[pos..idx]);
            if (idx + 1 < span.Length && span[idx + 1] == '[')
            {
                var i = idx + 2;
                while (i < span.Length && span[i] is >= (char)0x30 and <= (char)0x3F) i++;
                while (i < span.Length && span[i] is >= (char)0x20 and <= (char)0x2F) i++;
                if (i < span.Length && span[i] is >= (char)0x40 and <= (char)0x7E) i++;
                pos = i;
            }
            else { sb.Append('\u001b'); pos = idx + 1; }
            if (pos >= span.Length) break;
            esc = span[pos..].IndexOf('\u001b');
        }
        if (pos < span.Length) sb.Append(span[pos..]);
        return sb.ToString();
    }
}

public static class ProcessRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    public static async Task<ProcessResult> RunAsync(CommandSpec spec, TimeSpan? timeout = null, CancellationToken cancellationToken = default,
        Action<string>? onLine = null)
    {
        using var process = new Process { StartInfo = CreateStartInfo(spec) };
        var output = new StringBuilder();
        var gate = new object();
        void OnBatch(IReadOnlyList<string> lines)
        {
            lock (gate)
            {
                for (var i = 0; i < lines.Count; i++) { output.AppendLine(lines[i]); onLine?.Invoke(lines[i]); }
            }
        }

        process.Start();
        var pumps = Task.WhenAll(
            ConsoleText.PumpLineBatchesAsync(process.StandardOutput.BaseStream, OnBatch),
            ConsoleText.PumpLineBatchesAsync(process.StandardError.BaseStream, OnBatch));

        using var timeoutCts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, cancellationToken);
        var timedOut = false;
        try { await process.WaitForExitAsync(linked.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { KillTree(process); cancellationToken.ThrowIfCancellationRequested(); timedOut = true; }
        await DrainAsync(pumps).ConfigureAwait(false);

        lock (gate) return new ProcessResult(timedOut ? -1 : process.ExitCode, output.ToString(), timedOut);
    }

    public static ProcessStartInfo CreateStartInfo(CommandSpec spec)
    {
        var psi = new ProcessStartInfo(spec.ExecutablePath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = spec.WorkingDirectory ?? Path.GetDirectoryName(spec.ExecutablePath) ?? string.Empty,
        };
        foreach (var arg in spec.Arguments) psi.ArgumentList.Add(arg);
        if (Path.GetDirectoryName(spec.ExecutablePath) is { Length: > 0 } exeDir)
        {
            var cur = psi.Environment.TryGetValue("PATH", out var p) ? p : null;
            psi.Environment["PATH"] = string.IsNullOrEmpty(cur) ? exeDir : exeDir + Path.PathSeparator + cur;
        }
        foreach (var (key, value) in spec.Environment) psi.Environment[key] = value;
        return psi;
    }

    public static Task DrainAsync(Task pumps, TimeSpan? maxWait = null) => Task.WhenAny(pumps, Task.Delay(maxWait ?? TimeSpan.FromSeconds(2)));

    public static void KillTree(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public static string SummarizeErrorOutput(string output)
    {
        var span = output.AsSpan();
        var at = FindFirstErrorMarker(span);
        if (at >= 0)
        {
            var eol = span[at..].IndexOfAny('\r', '\n');
            var end = eol < 0 ? span.Length : at + eol;
            var summary = span[at..end].TrimEnd();
            if (end < span.Length)
            {
                var next = NextNonEmptyLine(span[end..]);
                var fi = next.IndexOf("HINT:", StringComparison.Ordinal);
                if (fi < 0) fi = next.IndexOf("DETAIL:", StringComparison.Ordinal);
                if (fi >= 0) return string.Concat(summary, " ", next[fi..]);
            }
            return summary.ToString();
        }

        string? l0 = null, l1 = null, l2 = null;
        for (var pos = span.Length; pos > 0 && l2 is null;)
        {
            var nl = span[..pos].LastIndexOfAny('\r', '\n');
            var line = span[(nl + 1)..pos].Trim();
            pos = nl;
            if (line.IsEmpty) continue;
            if (l0 is null) l0 = line.ToString();
            else if (l1 is null) l1 = line.ToString();
            else l2 = line.ToString();
        }
        return l2 is not null ? $"{l2} | {l1} | {l0}" : l1 is not null ? $"{l1} | {l0}" : l0 ?? string.Empty;
    }

    /// <summary>SIMD scan on marker terminators (':' / ']'): rejects timestamps/normal brackets in 1 cycle.</summary>
    private static int FindFirstErrorMarker(ReadOnlySpan<char> span)
    {
        for (var pos = 0; pos < span.Length;)
        {
            var rel = span[pos..].IndexOfAny(':', ']');
            if (rel < 0) return -1;
            var idx = pos + rel;
            pos = idx + 1;
            if (idx < 5) continue;
            var prev = span[idx - 1] | 0x20;
            if (span[idx] == ':')
            {
                var start = idx - 5;
                if ((prev == 'r' && span.Slice(start, 6).Equals("ERROR:", StringComparison.OrdinalIgnoreCase)) ||
                    (prev == 'l' && span.Slice(start, 6).Equals("FATAL:", StringComparison.OrdinalIgnoreCase)) ||
                    (prev == 'c' && span.Slice(start, 6).Equals("PANIC:", StringComparison.OrdinalIgnoreCase)))
                    return start;
            }
            else if (prev == 'r' && idx >= 6 && span.Slice(idx - 6, 7).Equals("[ERROR]", StringComparison.OrdinalIgnoreCase))
                return idx - 6;
        }
        return -1;
    }

    private static ReadOnlySpan<char> NextNonEmptyLine(ReadOnlySpan<char> rest)
    {
        for (var i = 0; i < rest.Length;)
        {
            var nl = rest[i..].IndexOfAny('\r', '\n');
            var end = nl < 0 ? rest.Length : i + nl;
            var line = rest[i..end].Trim();
            if (!line.IsEmpty) return line;
            i = end + 1;
        }
        return default;
    }
}
