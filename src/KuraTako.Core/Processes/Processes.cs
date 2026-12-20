using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Unicode;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Processes;

public sealed record CommandSpec(string ExecutablePath, IReadOnlyList<string> Arguments)
{
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();
    public string? WorkingDirectory { get; init; }
    public string DisplayText => string.Join(' ', new[] { ExecutablePath }.Concat(Arguments).Select(v => v.Length == 0 || v.Any(c => char.IsWhiteSpace(c) || c == '"') ? $"\"{v.Replace("\"", "\\\"")}\"" : v));
}

public sealed record ProcessResult(int ExitCode, string Output, bool TimedOut = false) { public bool Succeeded => ExitCode == 0 && !TimedOut; }

public sealed class RingBuffer<T>(int capacity)
{
    private readonly T[] _items = new T[Math.Max(1, capacity)];
    private int _head;
    public int Capacity => _items.Length;
    public int Count { get; private set; }
    public void Add(T item) { if (Count < Capacity) { var i = _head + Count++; _items[i >= Capacity ? i - Capacity : i] = item; } else { _items[_head] = item; if (++_head == Capacity) _head = 0; } }
    public void AddRange(IEnumerable<T> items) { foreach (var item in items) Add(item); }
    public void Clear() { Array.Clear(_items); _head = Count = 0; }
    public List<T> ToList() { var list = new List<T>(Count); if (Count == 0) return list; var first = Math.Min(Count, Capacity - _head); list.AddRange(_items.AsSpan(_head, first)); if (Count > first) list.AddRange(_items.AsSpan(0, Count - first)); return list; }
}

public static class ConsoleText
{
    private const int MaxLineBytes = 1024 * 1024;
    private static readonly Lazy<Encoding> AnsiEncoding = new(() => { try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); var enc = Encoding.GetEncoding(0); return enc.CodePage == Encoding.UTF8.CodePage ? Encoding.Latin1 : enc; } catch (Exception e) when (e is NotSupportedException or ArgumentException) { return Encoding.Latin1; } });
    public static Encoding Ansi => AnsiEncoding.Value;
    public static string DecodeLine(ReadOnlySpan<byte> bytes) { if (bytes.Length > 0 && bytes[^1] == '\r') bytes = bytes[..^1]; return AnsiText.Strip(Utf8.IsValid(bytes) ? Encoding.UTF8.GetString(bytes) : Ansi.GetString(bytes)); }
    public static Task PumpLinesAsync(Stream stream, Action<string> onLine, CancellationToken cancellationToken = default) => PumpLineBatchesAsync(stream, b => { for (var i = 0; i < b.Count; i++) onLine(b[i]); }, cancellationToken);

    public static async Task PumpLineBatchesAsync(Stream stream, Action<IReadOnlyList<string>> onBatch, CancellationToken cancellationToken = default)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(8192); var pending = new MemoryStream(); var batch = new List<string>(32); var afterCr = false;
        void Add(ReadOnlySpan<byte> b) { var l = DecodeLine(b); if (l.Length > 0) batch.Add(l); }
        void AppendPend(ReadOnlySpan<byte> s) { var room = MaxLineBytes - (int)pending.Length; if (room > 0 && s.Length > 0) pending.Write(s[..Math.Min(s.Length, room)]); }
        try
        {
            while (await stream.ReadAsync(buffer.AsMemory(0, 8192), cancellationToken).ConfigureAwait(false) is var read and > 0)
            {
                var span = buffer.AsSpan(0, read);
                for (var pos = 0; pos < read;)
                {
                    if (afterCr) { afterCr = false; if (span[pos] == '\n') { pos++; continue; } }
                    var nl = span[pos..].IndexOfAny((byte)'\n', (byte)'\r');
                    if (nl < 0) { AppendPend(span[pos..]); break; }
                    var seg = span.Slice(pos, nl);
                    if (pending.Length == 0) { if (seg.Length > 0) Add(seg); } else { AppendPend(seg); Add(pending.GetBuffer().AsSpan(0, (int)pending.Length)); pending.SetLength(0); }
                    afterCr = span[pos + nl] == '\r'; pos += nl + 1;
                }
                if (batch.Count > 0) { onBatch(batch); batch.Clear(); }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
        if (pending.Length > 0) { Add(pending.GetBuffer().AsSpan(0, (int)pending.Length)); if (batch.Count > 0) onBatch(batch); }
    }
}

public static class AnsiText
{
    public static string Strip(string text)
    {
        var span = text.AsSpan(); var esc = span.IndexOf('\u001b'); if (esc < 0) return text;
        var sb = new StringBuilder(text.Length); var pos = 0;
        while (esc >= 0)
        {
            var idx = pos + esc; if (idx > pos) sb.Append(span[pos..idx]);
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
        return pos < span.Length ? sb.Append(span[pos..]).ToString() : sb.ToString();
    }
}

public static class ProcessRunner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    public static Task DrainAsync(Task pumps, TimeSpan? maxWait = null) => Task.WhenAny(pumps, Task.Delay(maxWait ?? TimeSpan.FromSeconds(2)));
    public static void KillTree(Process process) { try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }

    public static async Task<ProcessResult> RunAsync(CommandSpec spec, TimeSpan? timeout = null, CancellationToken cancellationToken = default, Action<string>? onLine = null)
    {
        using var process = new Process { StartInfo = CreateStartInfo(spec) };
        var output = new StringBuilder(); var gate = new object();
        void OnBatch(IReadOnlyList<string> lines) { lock (gate) for (var i = 0; i < lines.Count; i++) { output.AppendLine(lines[i]); onLine?.Invoke(lines[i]); } }
        process.Start();
        var pumps = Task.WhenAll(ConsoleText.PumpLineBatchesAsync(process.StandardOutput.BaseStream, OnBatch), ConsoleText.PumpLineBatchesAsync(process.StandardError.BaseStream, OnBatch));
        using var tCts = new CancellationTokenSource(timeout ?? DefaultTimeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(tCts.Token, cancellationToken);
        var timedOut = false;
        try { await process.WaitForExitAsync(linked.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { KillTree(process); cancellationToken.ThrowIfCancellationRequested(); timedOut = true; }
        await DrainAsync(pumps).ConfigureAwait(false);
        lock (gate) return new(timedOut ? -1 : process.ExitCode, output.ToString(), timedOut);
    }

    public static ProcessStartInfo CreateStartInfo(CommandSpec spec)
    {
        var psi = new ProcessStartInfo(spec.ExecutablePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = spec.WorkingDirectory ?? Path.GetDirectoryName(spec.ExecutablePath) ?? string.Empty };
        foreach (var a in spec.Arguments) psi.ArgumentList.Add(a);
        if (Path.GetDirectoryName(spec.ExecutablePath) is { Length: > 0 } dir) psi.Environment["PATH"] = psi.Environment.TryGetValue("PATH", out var p) && !string.IsNullOrEmpty(p) ? dir + Path.PathSeparator + p : dir;
        foreach (var (k, v) in spec.Environment) psi.Environment[k] = v;
        return psi;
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
                var fi = next.IndexOf("HINT:", StringComparison.Ordinal); if (fi < 0) fi = next.IndexOf("DETAIL:", StringComparison.Ordinal);
                if (fi >= 0) return string.Concat(summary, " ", next[fi..]);
            }
            return summary.ToString();
        }
        string? l0 = null, l1 = null, l2 = null;
        for (var pos = span.Length; pos > 0 && l2 is null;)
        {
            var nl = span[..pos].LastIndexOfAny('\r', '\n'); var line = span[(nl + 1)..pos].Trim(); pos = nl;
            if (line.IsEmpty) continue;
            if (l0 is null) l0 = line.ToString(); else if (l1 is null) l1 = line.ToString(); else l2 = line.ToString();
        }
        return l2 is not null ? $"{l2} | {l1} | {l0}" : l1 is not null ? $"{l1} | {l0}" : l0 ?? string.Empty;
    }

    private static int FindFirstErrorMarker(ReadOnlySpan<char> s)
    {
        for (var pos = 0; pos < s.Length;)
        {
            var rel = s[pos..].IndexOfAny(':', ']'); if (rel < 0) return -1;
            var idx = pos + rel; pos = idx + 1; if (idx < 5) continue;
            var prev = s[idx - 1] | 0x20;
            if (s[idx] == ':') { var st = idx - 5; if ((prev == 'r' && s.Slice(st, 6).Equals("ERROR:", StringComparison.OrdinalIgnoreCase)) || (prev == 'l' && s.Slice(st, 6).Equals("FATAL:", StringComparison.OrdinalIgnoreCase)) || (prev == 'c' && s.Slice(st, 6).Equals("PANIC:", StringComparison.OrdinalIgnoreCase))) return st; }
            else if (prev == 'r' && idx >= 6 && s.Slice(idx - 6, 7).Equals("[ERROR]", StringComparison.OrdinalIgnoreCase)) return idx - 6;
        }
        return -1;
    }

    private static ReadOnlySpan<char> NextNonEmptyLine(ReadOnlySpan<char> rest)
    {
        for (var i = 0; i < rest.Length;) { var nl = rest[i..].IndexOfAny('\r', '\n'); var end = nl < 0 ? rest.Length : i + nl; var line = rest[i..end].Trim(); if (!line.IsEmpty) return line; i = end + 1; }
        return default;
    }
}

public sealed record RunningProgram(int Id, string ImagePath, string? CommandLine, IReadOnlyList<int> Ports)
{
    public string Name => RunningPrograms.FileName(ImagePath);
    public string? Arguments => RunningPrograms.ArgumentsOf(CommandLine);
    public string Describe() => $"{Name}（PID {Id}）" + (Ports.Count > 0 ? $"Port {string.Join("、", Ports)}" : string.Empty);
    public string Title => Arguments is { Length: > 0 } args ? $"{Path.GetFileNameWithoutExtension(Name)} {RunningPrograms.ShortArguments(args)}" : Name;
}

public interface IRunningPrograms { IReadOnlyList<RunningProgram> List(Func<string, bool> include); string RealPath(string directory); IReadOnlyList<RunningProgram> End(IReadOnlyList<RunningProgram> programs, TimeSpan timeout); }

public static class RunningPrograms
{
    public static RuntimeType? RuntimeOf(string imagePath) { var n = FileNameSpan(imagePath); foreach (var rt in Enum.GetValues<RuntimeType>()) if (n.Equals(rt.Metadata().Executable, StringComparison.OrdinalIgnoreCase)) return rt; return null; }
    public static string FileName(string path) => FileNameSpan(path).ToString();
    private static ReadOnlySpan<char> FileNameSpan(ReadOnlySpan<char> path) => path[(path.LastIndexOfAny('\\', '/') + 1)..];

    public static Func<string, bool> Inside(IEnumerable<string> directories)
    {
        var sep = Path.DirectorySeparatorChar; List<string> raw = [];
        foreach (var d in directories) if (!string.IsNullOrWhiteSpace(d)) try { var n = PathSafety.NormalizeFull(d); raw.Add(n[^1] == sep ? n : n + sep); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
        if (raw.Count == 0) return static _ => false;
        raw.Sort(PathSafety.PathComparer);
        List<string> kept = new(raw.Count);
        foreach (var dir in raw) if (kept.Count == 0 || !dir.StartsWith(kept[^1], PathSafety.PathComparison)) kept.Add(dir);
        var (prefixes, sepStr, a0, aN) = (kept.ToArray(), sep.ToString(), kept[0], kept[^1]);
        int lcpLen = 0, maxLcp = Math.Min(a0.Length, aN.Length);
        if (OperatingSystem.IsWindows()) while (lcpLen < maxLcp && char.ToUpperInvariant(a0[lcpLen]) == char.ToUpperInvariant(aN[lcpLen])) lcpLen++;
        else while (lcpLen < maxLcp && a0[lcpLen] == aN[lcpLen]) lcpLen++;
        var lcp = lcpLen > 0 ? a0[..lcpLen] : string.Empty;
        var winLcp = OperatingSystem.IsWindows() && lcp.Length >= 4 && char.IsAsciiLetter(lcp[0]) && lcp[1] == ':' && lcp[2] == '\\' && char.IsAsciiLetterOrDigit(lcp[3]);
        var (lcpDrive, lcpSeg0) = winLcp ? (lcp[0] | 0x20, lcp[3] | 0x20) : (0, 0);

        return path =>
        {
            if (string.IsNullOrEmpty(path)) return false;
            if (winLcp && path.Length >= 4 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && char.IsAsciiLetterOrDigit(path[3]) && ((path[0] | 0x20) != lcpDrive || (path[3] | 0x20) != lcpSeg0) && path.AsSpan(3).IndexOf("..", StringComparison.Ordinal) < 0) return false;
            if (string.IsNullOrWhiteSpace(path)) return false;
            ReadOnlySpan<char> full; try { full = PathSafety.NormalizeSpan(path); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
            if (lcp.Length > 1 && (full.Length < lcp.Length - 1 || !full.StartsWith(lcp.AsSpan(0, Math.Min(lcp.Length, full.Length)), PathSafety.PathComparison))) return false;
            int lo = 0, hi = prefixes.Length - 1, idx = -1;
            while (lo <= hi) { var mid = (lo + hi) >>> 1; if (CompareDirToPath(prefixes[mid], full, sep, sepStr) <= 0) { idx = mid; lo = mid + 1; } else hi = mid - 1; }
            if (idx < 0) return false;
            var p = prefixes[idx].AsSpan();
            return full.Length >= p.Length ? full.StartsWith(p, PathSafety.PathComparison) : full.Length + 1 == p.Length && full.Equals(p[..^1], PathSafety.PathComparison);
        };
    }

    private static int CompareDirToPath(ReadOnlySpan<char> dirWithSep, ReadOnlySpan<char> full, char sep, string sepStr)
    {
        var cmp = dirWithSep[..Math.Min(dirWithSep.Length, full.Length)].CompareTo(full[..Math.Min(dirWithSep.Length, full.Length)], PathSafety.PathComparison);
        if (cmp != 0) return cmp;
        if (dirWithSep.Length < full.Length) return -1;
        if (dirWithSep.Length == full.Length) return 0;
        if (full.Length > 0 && full[^1] == sep) return 1;
        var sepCmp = dirWithSep.Slice(full.Length, 1).CompareTo(sepStr.AsSpan(), PathSafety.PathComparison);
        return sepCmp != 0 ? sepCmp : dirWithSep.Length.CompareTo(full.Length + 1);
    }

    public static string? ArgumentsOf(string? cmd)
    {
        if (cmd is null) return null;
        var line = cmd.AsSpan().TrimStart();
        var end = !line.IsEmpty && line[0] == '"' ? (line[1..].IndexOf('"') is var q and >= 0 ? q + 2 : line.Length) : (line.IndexOfAny(' ', '\t') is var s and >= 0 ? s : line.Length);
        return line[end..].Trim().ToString();
    }

    public static string ShortArguments(string arguments)
    {
        var span = arguments.AsSpan(); var sb = new StringBuilder(span.Length); var first = true;
        for (var i = 0; i < span.Length;)
        {
            while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
            if (i >= span.Length) break;
            var start = i; var quoted = false;
            while (i < span.Length && (quoted || !char.IsWhiteSpace(span[i]))) { if (span[i] == '"') quoted = !quoted; i++; }
            var tok = span[start..i]; if (!first) sb.Append(' '); first = false;
            var bare = tok.Trim('"');
            var full = (bare.Length > 3 && char.IsAsciiLetter(bare[0]) && bare[1] == ':' && bare[2] is '\\' or '/') || bare.StartsWith(@"\\", StringComparison.Ordinal);
            if (!full || FileNameSpan(bare.TrimEnd(['\\', '/'])) is not { IsEmpty: false } name) { sb.Append(tok); continue; }
            if (name.Contains(' ')) sb.Append('"').Append(name).Append('"'); else sb.Append(name);
        }
        return sb.ToString();
    }

    public static bool SameAs(IReadOnlyList<RunningProgram> a, IReadOnlyList<RunningProgram> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++) if (a[i].Id != b[i].Id || !string.Equals(a[i].ImagePath, b[i].ImagePath, PathSafety.PathComparison) || a[i].CommandLine != b[i].CommandLine || !a[i].Ports.SequenceEqual(b[i].Ports)) return false;
        return true;
    }
}

public sealed class InstanceProcessManager(IPortOwnerLookup? portOwners = null)
{
    public const int MaxBufferedLines = 600;
    private const long MaxLogBytesBeforeRotation = 10 * 1024 * 1024;
    private const string Prefix = "[KuraTako]";
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan InitializationTimeout { get; init; } = TimeSpan.FromMinutes(3);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(10);

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Tracked> _processes = [];
    private readonly HashSet<Guid> _starting = [];
    private readonly Dictionary<Guid, InstanceLog> _logs = [];

    public event Action<Guid, IReadOnlyList<string>>? LogsAppended;
    public event Action<Guid, int>? ProcessExitedUnexpectedly;

    public bool IsActive(Guid id) { lock (_gate) return _processes.TryGetValue(id, out var t) && !HasExited(t.Process); }
    public int? ProcessId(Guid id) { lock (_gate) return _processes.TryGetValue(id, out var t) && !HasExited(t.Process) ? t.Process.Id : null; }
    public void PollExits() { List<Process> ps; lock (_gate) ps = _processes.Values.Select(t => t.Process).ToList(); foreach (var p in ps) HasExited(p); }

    public async Task<int> StartAsync(DatabaseInstance inst, InstanceDirectoryLayout layout, CancellationToken cancellationToken = default)
    {
        if (!PortScanner.IsValidPort(inst.Port)) throw EngineException.InvalidPort(inst.Port);
        lock (_gate) { if (_processes.TryGetValue(inst.Id, out var ex) && !HasExited(ex.Process)) return ex.Process.Id; if (!_starting.Add(inst.Id)) throw EngineException.ProcessExited(inst.Name, -1); }
        Tracked? tracked = null;
        try
        {
            layout.EnsureDirectoriesExist(); RotateLogIfLarge(inst.Id, layout);
            if (!PortScanner.IsPortAvailable(inst.Port)) throw EngineException.PortConflict(inst.Port, portOwners?.DescribeListener(inst.Port));
            var driver = EngineDriver.For(inst.Engine);
            if (!driver.IsInitialized(layout)) await InitializeAsync(driver, inst, layout, cancellationToken).ConfigureAwait(false);
            if (!inst.Options.LockCustomConfig || !File.Exists(layout.ConfigFile(inst.Engine))) driver.WriteConfig(inst, layout);
            var spec = driver.LaunchCommand(inst, layout);
            Log(inst.Id, layout, $"啟動命令：{spec.DisplayText}");
            var proc = new Process { StartInfo = ProcessRunner.CreateStartInfo(spec), EnableRaisingEvents = true };
            var local = tracked = new Tracked(proc);
            proc.Exited += (_, _) => _ = Task.Run(() => OnExitedAsync(inst.Id, layout, local));
            try { proc.Start(); } catch (System.ComponentModel.Win32Exception e) { proc.Dispose(); tracked = null; throw new EngineException(EngineErrorKind.BinaryNotFound, $"無法啟動 {spec.ExecutablePath}：{e.Message}", e); }
            void OnBatch(IReadOnlyList<string> lines) => Append(inst.Id, layout, lines.ToArray());
            tracked.OutputPumps = Task.WhenAll(ConsoleText.PumpLineBatchesAsync(proc.StandardOutput.BaseStream, OnBatch), ConsoleText.PumpLineBatchesAsync(proc.StandardError.BaseStream, OnBatch));
            lock (_gate) _processes[inst.Id] = tracked;
            var pid = proc.Id; TryDo(() => AtomicFile.WriteAllText(layout.PidFile, pid.ToString(CultureInfo.InvariantCulture)));
            var deadline = Stopwatch.StartNew(); var delay = TimeSpan.FromMilliseconds(50);
            while (deadline.Elapsed < StartupTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (HasExited(proc)) { await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false); var code = SafeExitCode(proc); Forget(inst.Id, layout, tracked); tracked = null; throw EngineException.ProcessExited(inst.Name, code); }
                if (await driver.HealthCheckAsync(inst, cancellationToken).ConfigureAwait(false))
                {
                    if (await driver.PostStartAsync(inst, cancellationToken).ConfigureAwait(false) is { } note) Log(inst.Id, layout, note);
                    bool ready; lock (_gate) { ready = _processes.TryGetValue(inst.Id, out var cur) && cur == tracked && !tracked.StopRequested; if (ready) tracked.Ready = true; }
                    if (!ready || HasExited(proc)) { var code = SafeExitCode(proc); await CleanupStartedAsync(inst.Id, layout, tracked).ConfigureAwait(false); tracked = null; throw EngineException.ProcessExited(inst.Name, code); }
                    Log(inst.Id, layout, $"服務已就緒（PID {pid}，Port {inst.Port}）。"); tracked = null; return pid;
                }
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromMilliseconds(Math.Min(500, delay.TotalMilliseconds * 2));
            }
            Log(inst.Id, layout, $"等待 {StartupTimeout.TotalSeconds:0} 秒仍未就緒，已終止行程。");
            await CleanupStartedAsync(inst.Id, layout, tracked).ConfigureAwait(false); tracked = null;
            throw EngineException.StartupTimeout(inst.Name);
        }
        catch (OperationCanceledException) when (tracked is not null) { await CleanupStartedAsync(inst.Id, layout, tracked).ConfigureAwait(false); throw; }
        finally { lock (_gate) _starting.Remove(inst.Id); }
    }

    private async Task CleanupStartedAsync(Guid id, InstanceDirectoryLayout l, Tracked t) { ProcessRunner.KillTree(t.Process); await ProcessRunner.DrainAsync(t.OutputPumps).ConfigureAwait(false); Forget(id, l, t); }

    private async Task InitializeAsync(EngineDriver driver, DatabaseInstance inst, InstanceDirectoryLayout l, CancellationToken ct)
    {
        if (driver.InitializeCommand(inst, l) is not { } cmd) return;
        Append(inst.Id, l, [$"{Prefix} 首次啟動，正在初始化 {inst.Engine.DisplayName()} 資料目錄…", $"{Prefix} {cmd.DisplayText}"]);
        if (Directory.Exists(l.DataDirectory)) Directory.Delete(l.DataDirectory, true);
        if (inst.Engine != DatabaseEngineType.MariaDb) Directory.CreateDirectory(l.DataDirectory);
        ProcessResult res; try { res = await ProcessRunner.RunAsync(cmd, InitializationTimeout, ct).ConfigureAwait(false); } catch (System.ComponentModel.Win32Exception e) { throw EngineException.InitializationFailed(e.Message); }
        Append(inst.Id, l, res.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(AnsiText.Strip).ToList());
        if (!res.Succeeded || !driver.IsInitialized(l))
        {
            var detail = res.TimedOut ? $"超過 {InitializationTimeout.TotalSeconds:0} 秒未完成" : ProcessRunner.SummarizeErrorOutput(res.Output);
            if (string.IsNullOrWhiteSpace(detail)) detail = $"exit code {res.ExitCode}";
            Log(inst.Id, l, $"初始化失敗：{detail}"); throw EngineException.InitializationFailed(detail);
        }
        Directory.CreateDirectory(l.DataDirectory); Log(inst.Id, l, "資料目錄初始化完成。");
    }

    public async Task StopAsync(DatabaseInstance inst, InstanceDirectoryLayout l, CancellationToken cancellationToken = default)
    {
        Tracked? tracked; lock (_gate) { _processes.TryGetValue(inst.Id, out tracked); if (tracked is not null) tracked.StopRequested = true; }
        var proc = tracked?.Process ?? OpenVerified(ReadPid(l), inst);
        if (proc is null || HasExited(proc)) { if (tracked is not null) Forget(inst.Id, l, tracked); TryDo(() => File.Delete(l.PidFile)); return; }
        var pid = proc.Id; Log(inst.Id, l, $"正在停止服務（PID {pid}）…");
        var method = await EngineDriver.For(inst.Engine).RequestGracefulStopAsync(inst, l, pid, cancellationToken).ConfigureAwait(false);
        if (method is not null) Log(inst.Id, l, $"已送出關閉要求（{method}）。");
        if (method is null || !await WaitForExitAsync(proc, StopTimeout).ConfigureAwait(false))
        {
            Log(inst.Id, l, method is not null ? $"等待 {StopTimeout.TotalSeconds:0} 秒仍未結束，強制終止行程。" : inst.Engine == DatabaseEngineType.Memcached ? "Memcached 不寫入磁碟，直接結束行程。" : "無法送出關閉要求，強制終止行程。");
            ProcessRunner.KillTree(proc); await WaitForExitAsync(proc, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        if (tracked is not null) await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
        Log(inst.Id, l, "服務已停止。");
        if (tracked is not null) Forget(inst.Id, l, tracked); else proc.Dispose();
        TryDo(() => File.Delete(l.PidFile)); CloseLogWriter(inst.Id);
    }

    public int? Adopt(DatabaseInstance inst, InstanceDirectoryLayout l)
    {
        if (ProcessId(inst.Id) is { } ex) return ex;
        var proc = OpenVerified(ReadPid(l), inst); if (proc is null) return null;
        var tracked = new Tracked(proc) { Ready = true };
        try { proc.EnableRaisingEvents = true; proc.Exited += (_, _) => _ = Task.Run(() => OnExitedAsync(inst.Id, l, tracked)); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { proc.Dispose(); return null; }
        lock (_gate) _processes[inst.Id] = tracked;
        if (HasExited(proc)) { Forget(inst.Id, l, tracked); return null; }
        Log(inst.Id, l, $"已接管仍在執行的服務（PID {proc.Id}）。之後的伺服器輸出不會出現在此日誌。"); return proc.Id;
    }

    public static bool MatchesServerBinary(string actualPath, DatabaseInstance inst) { try { return string.Equals(Path.GetFullPath(actualPath), Path.GetFullPath(inst.ServerBinaryPath), PathSafety.PathComparison); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; } }
    public IReadOnlyList<string> Logs(Guid id, InstanceDirectoryLayout l) { lock (_gate) return LogFor(id, l).Buffer.ToList(); }
    public void ClearLogs(Guid id, InstanceDirectoryLayout l) { lock (_gate) { var log = LogFor(id, l); log.Buffer.Clear(); log.CloseWriter(); TryDo(() => File.WriteAllText(l.ServiceLogFile, string.Empty)); } }
    public void DropLogs(Guid id) { lock (_gate) if (_logs.Remove(id, out var log)) log.CloseWriter(); }
    private void Log(Guid id, InstanceDirectoryLayout l, string msg) => Append(id, l, [$"{Prefix} {msg}"]);

    private void Append(Guid id, InstanceDirectoryLayout l, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        lock (_gate)
        {
            var log = LogFor(id, l); log.Buffer.AddRange(lines);
            try { if (log.Writer is null) { Directory.CreateDirectory(Path.GetDirectoryName(l.ServiceLogFile)!); log.Writer = new(new FileStream(l.ServiceLogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), AtomicFile.Utf8NoBom); } for (var i = 0; i < lines.Count; i++) log.Writer.WriteLine(lines[i]); log.Writer.Flush(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.CloseWriter(); }
        }
        LogsAppended?.Invoke(id, lines);
    }

    private InstanceLog LogFor(Guid id, InstanceDirectoryLayout l) { if (_logs.TryGetValue(id, out var log)) return log; log = new(new(MaxBufferedLines)); log.Buffer.AddRange(ReadTail(l.ServiceLogFile, MaxBufferedLines)); return _logs[id] = log; }
    private void CloseLogWriter(Guid id) { lock (_gate) if (_logs.TryGetValue(id, out var log)) log.CloseWriter(); }
    private void RotateLogIfLarge(Guid id, InstanceDirectoryLayout l) => TryDo(() => { var i = new FileInfo(l.ServiceLogFile); if (!i.Exists || i.Length < MaxLogBytesBeforeRotation) return; CloseLogWriter(id); File.Move(l.ServiceLogFile, Path.Combine(l.LogsDirectory, "service.1.log"), true); });

    public static List<string> ReadTail(string path, int maxLines, int maxBytes = 256 * 1024)
    {
        if (maxLines <= 0 || maxBytes <= 0 || !File.Exists(path)) return [];
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (s.Length == 0) return [];
            var cap = (int)Math.Min(s.Length, maxBytes);
            for (var win = Math.Min(cap, Math.Max(4096, Math.Min(maxLines, 4096) * 96)); ; win = Math.Min(cap, win * 4))
            {
                var atCap = win >= cap; var lines = ReadTailWindow(s, win, maxLines, s.Length > win, atCap);
                if (lines.Count >= maxLines || atCap) return lines;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<string> ReadTailWindow(FileStream s, int toRead, int maxLines, bool skipFirst, bool allowPartialFirst)
    {
        var rented = ArrayPool<byte>.Shared.Rent(toRead);
        try
        {
            s.Seek(-toRead, SeekOrigin.End); var filled = 0;
            while (filled < toRead) { var n = s.Read(rented, filled, toRead - filled); if (n == 0) break; filled += n; }
            var span = rented.AsSpan(0, filled);
            if (!skipFirst && span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];
            var fastUtf8 = span.IndexOf((byte)0x1B) < 0 && Utf8.IsValid(span);
            var lines = new List<string>(Math.Min(maxLines, 64));
            for (var pos = span.Length; pos > 0 && lines.Count < maxLines;)
            {
                var nl = span[..pos].LastIndexOfAny((byte)'\r', (byte)'\n'); var start = nl + 1;
                if (nl < 0 && skipFirst && (!allowPartialFirst || lines.Count > 0)) break;
                if (pos > start) { var l = fastUtf8 ? Encoding.UTF8.GetString(span[start..pos]) : ConsoleText.DecodeLine(span[start..pos]); if (l.Length > 0) lines.Add(l); }
                pos = nl;
            }
            lines.Reverse(); return lines;
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private async Task OnExitedAsync(Guid id, InstanceDirectoryLayout l, Tracked t)
    {
        await ProcessRunner.DrainAsync(t.OutputPumps).ConfigureAwait(false);
        lock (_gate) if (!_processes.TryGetValue(id, out var cur) || cur != t || !t.Ready || t.StopRequested) return;
        var code = SafeExitCode(t.Process); Log(id, l, $"服務行程已結束（exit code {code}）。");
        Forget(id, l, t); TryDo(() => File.Delete(l.PidFile)); CloseLogWriter(id); ProcessExitedUnexpectedly?.Invoke(id, code);
    }

    private void Forget(Guid id, InstanceDirectoryLayout l, Tracked t) { lock (_gate) if (_processes.TryGetValue(id, out var cur) && cur == t) _processes.Remove(id); if (HasExited(t.Process)) TryDo(() => File.Delete(l.PidFile)); t.Process.Dispose(); }
    private static Process? OpenVerified(int? pid, DatabaseInstance inst) { if (pid is not > 0) return null; Process? p = null; try { p = Process.GetProcessById(pid.Value); if (!p.HasExited && p.MainModule?.FileName is { } path && MatchesServerBinary(path, inst)) return p; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { } p?.Dispose(); return null; }
    public static int? ReadPid(InstanceDirectoryLayout l) { try { return File.Exists(l.PidFile) && int.TryParse(File.ReadAllText(l.PidFile).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null; } catch (IOException) { return null; } }
    private static void TryDo(Action a) { try { a(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    private static bool HasExited(Process p) { try { return p.HasExited; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; } }
    private static int SafeExitCode(Process p) { try { return p.ExitCode; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return -1; } }
    private static async Task<bool> WaitForExitAsync(Process p, TimeSpan timeout) { if (HasExited(p)) return true; using var cts = new CancellationTokenSource(timeout); try { await p.WaitForExitAsync(cts.Token).ConfigureAwait(false); return true; } catch (OperationCanceledException) { return HasExited(p); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; } }

    private sealed class Tracked(Process process) { public Process Process { get; } = process; public bool Ready { get; set; } public bool StopRequested { get; set; } public Task OutputPumps { get; set; } = Task.CompletedTask; }
    private sealed class InstanceLog(RingBuffer<string> buffer) { public RingBuffer<string> Buffer { get; } = buffer; public StreamWriter? Writer { get; set; } public void CloseWriter() { Writer?.Dispose(); Writer = null; } }
}
