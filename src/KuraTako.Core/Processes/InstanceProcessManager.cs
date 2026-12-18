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

    /// <summary>
    /// Reports processes that ended without a stop request (<see cref="ProcessExitedUnexpectedly"/>). Process.Exited
    /// alone can come late: a killed Redis for Windows sets its exit code at once but takes over a minute to finish
    /// ending (its heap is a large mapped file), and only then is its handle signaled. Asking HasExited, which reads the
    /// exit code, raises Exited right away; call this periodically.
    /// </summary>
    public void PollExits()
    {
        List<Process> tracked;
        lock (_gate) tracked = _processes.Values.Select(t => t.Process).ToList();
        foreach (var process in tracked) HasExited(process);
    }
    public int? ProcessId(Guid id) { lock (_gate) return _processes.TryGetValue(id, out var t) && !HasExited(t.Process) ? t.Process.Id : null; }

    public async Task<int> StartAsync(DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken cancellationToken = default)
    {
        if (!PortScanner.IsValidPort(instance.Port)) throw EngineException.InvalidPort(instance.Port);
        lock (_gate)
        {
            if (_processes.TryGetValue(instance.Id, out var existing) && !HasExited(existing.Process)) return existing.Process.Id;
            if (!_starting.Add(instance.Id)) throw EngineException.ProcessExited(instance.Name, -1);
        }

        Tracked? tracked = null;
        try
        {
            layout.EnsureDirectoriesExist();
            RotateLogIfLarge(instance.Id, layout);
            if (!PortScanner.IsPortAvailable(instance.Port))
                throw EngineException.PortConflict(instance.Port, portOwners?.DescribeListener(instance.Port));

            var driver = EngineDriver.For(instance.Engine);
            if (!driver.IsInitialized(layout)) await InitializeAsync(driver, instance, layout, cancellationToken).ConfigureAwait(false);
            if (!instance.Options.LockCustomConfig || !File.Exists(layout.ConfigFile(instance.Engine))) driver.WriteConfig(instance, layout);

            var spec = driver.LaunchCommand(instance, layout);
            Append(instance.Id, layout, [$"{Prefix} 啟動命令：{spec.DisplayText}"]);

            var process = new Process { StartInfo = ProcessRunner.CreateStartInfo(spec), EnableRaisingEvents = true };
            tracked = new Tracked(process);
            var local = tracked;
            process.Exited += (_, _) => _ = Task.Run(() => OnExitedAsync(instance.Id, layout, local));

            try { process.Start(); }
            catch (System.ComponentModel.Win32Exception e) { process.Dispose(); tracked = null; throw new EngineException(EngineErrorKind.BinaryNotFound, $"無法啟動 {spec.ExecutablePath}：{e.Message}", e); }

            void OnBatch(IReadOnlyList<string> lines) => Append(instance.Id, layout, lines.ToArray());
            tracked.OutputPumps = Task.WhenAll(
                ConsoleText.PumpLineBatchesAsync(process.StandardOutput.BaseStream, OnBatch),
                ConsoleText.PumpLineBatchesAsync(process.StandardError.BaseStream, OnBatch));
            lock (_gate) _processes[instance.Id] = tracked;
            var pid = process.Id;
            TryDo(() => AtomicFile.WriteAllText(layout.PidFile, pid.ToString(CultureInfo.InvariantCulture)));

            var deadline = Stopwatch.StartNew();
            var delay = TimeSpan.FromMilliseconds(50);
            while (deadline.Elapsed < StartupTimeout)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (HasExited(process))
                {
                    await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
                    var code = SafeExitCode(process);
                    Forget(instance.Id, layout, tracked); tracked = null;
                    throw EngineException.ProcessExited(instance.Name, code);
                }
                if (await driver.HealthCheckAsync(instance, cancellationToken).ConfigureAwait(false))
                {
                    if (await driver.PostStartAsync(instance, cancellationToken).ConfigureAwait(false) is { } note) Append(instance.Id, layout, [$"{Prefix} {note}"]);
                    bool ready;
                    lock (_gate) { ready = _processes.TryGetValue(instance.Id, out var cur) && cur == tracked && !tracked.StopRequested; if (ready) tracked.Ready = true; }
                    if (!ready || HasExited(process))
                    {
                        var code = SafeExitCode(process);
                        await CleanupStartedAsync(instance.Id, layout, tracked).ConfigureAwait(false); tracked = null;
                        throw EngineException.ProcessExited(instance.Name, code);
                    }
                    Append(instance.Id, layout, [$"{Prefix} 服務已就緒（PID {pid}，Port {instance.Port}）。"]);
                    tracked = null;
                    return pid;
                }
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay = TimeSpan.FromMilliseconds(Math.Min(500, delay.TotalMilliseconds * 2));
            }

            Append(instance.Id, layout, [$"{Prefix} 等待 {StartupTimeout.TotalSeconds:0} 秒仍未就緒，已終止行程。"]);
            await CleanupStartedAsync(instance.Id, layout, tracked).ConfigureAwait(false); tracked = null;
            throw EngineException.StartupTimeout(instance.Name);
        }
        catch (OperationCanceledException) when (tracked is not null)
        {
            await CleanupStartedAsync(instance.Id, layout, tracked).ConfigureAwait(false);
            throw;
        }
        finally { lock (_gate) _starting.Remove(instance.Id); }
    }

    private async Task CleanupStartedAsync(Guid id, InstanceDirectoryLayout layout, Tracked tracked)
    {
        ProcessRunner.KillTree(tracked.Process);
        await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
        Forget(id, layout, tracked);
    }

    private async Task InitializeAsync(EngineDriver driver, DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken ct)
    {
        var command = driver.InitializeCommand(instance, layout);
        if (command is null) return;
        Append(instance.Id, layout, [$"{Prefix} 首次啟動，正在初始化 {instance.Engine.DisplayName()} 資料目錄…", $"{Prefix} {command.DisplayText}"]);
        if (Directory.Exists(layout.DataDirectory)) Directory.Delete(layout.DataDirectory, recursive: true);
        if (instance.Engine != DatabaseEngineType.MariaDb) Directory.CreateDirectory(layout.DataDirectory);

        ProcessResult result;
        try { result = await ProcessRunner.RunAsync(command, InitializationTimeout, ct).ConfigureAwait(false); }
        catch (System.ComponentModel.Win32Exception e) { throw EngineException.InitializationFailed(e.Message); }
        Append(instance.Id, layout, result.Output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(AnsiText.Strip).ToList());

        if (!result.Succeeded || !driver.IsInitialized(layout))
        {
            var detail = result.TimedOut ? $"超過 {InitializationTimeout.TotalSeconds:0} 秒未完成" : ProcessRunner.SummarizeErrorOutput(result.Output);
            if (string.IsNullOrWhiteSpace(detail)) detail = $"exit code {result.ExitCode}";
            Append(instance.Id, layout, [$"{Prefix} 初始化失敗：{detail}"]);
            throw EngineException.InitializationFailed(detail);
        }
        Directory.CreateDirectory(layout.DataDirectory);
        Append(instance.Id, layout, [$"{Prefix} 資料目錄初始化完成。"]);
    }

    public async Task StopAsync(DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken cancellationToken = default)
    {
        Tracked? tracked;
        lock (_gate) { _processes.TryGetValue(instance.Id, out tracked); if (tracked is not null) tracked.StopRequested = true; }

        var process = tracked?.Process ?? OpenVerified(ReadPid(layout), instance);
        if (process is null || HasExited(process))
        {
            if (tracked is not null) Forget(instance.Id, layout, tracked);
            TryDo(() => File.Delete(layout.PidFile));
            return;
        }

        var pid = process.Id;
        Append(instance.Id, layout, [$"{Prefix} 正在停止服務（PID {pid}）…"]);
        var method = await EngineDriver.For(instance.Engine).RequestGracefulStopAsync(instance, layout, pid, cancellationToken).ConfigureAwait(false);
        var requested = method is not null;
        if (requested) Append(instance.Id, layout, [$"{Prefix} 已送出關閉要求（{method}）。"]);

        if (!requested || !await WaitForExitAsync(process, StopTimeout).ConfigureAwait(false))
        {
            Append(instance.Id, layout, [requested
                ? $"{Prefix} 等待 {StopTimeout.TotalSeconds:0} 秒仍未結束，強制終止行程。"
                : instance.Engine == DatabaseEngineType.Memcached ? $"{Prefix} Memcached 不寫入磁碟，直接結束行程。" : $"{Prefix} 無法送出關閉要求，強制終止行程。"]);
            ProcessRunner.KillTree(process);
            await WaitForExitAsync(process, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        if (tracked is not null) await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);

        Append(instance.Id, layout, [$"{Prefix} 服務已停止。"]);
        if (tracked is not null) Forget(instance.Id, layout, tracked); else process.Dispose();
        TryDo(() => File.Delete(layout.PidFile));
        CloseLogWriter(instance.Id);
    }

    public int? Adopt(DatabaseInstance instance, InstanceDirectoryLayout layout)
    {
        if (ProcessId(instance.Id) is { } existing) return existing;
        var process = OpenVerified(ReadPid(layout), instance);
        if (process is null) return null;

        var tracked = new Tracked(process) { Ready = true };
        try { process.EnableRaisingEvents = true; process.Exited += (_, _) => _ = Task.Run(() => OnExitedAsync(instance.Id, layout, tracked)); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { process.Dispose(); return null; }

        lock (_gate) _processes[instance.Id] = tracked;
        if (HasExited(process)) { Forget(instance.Id, layout, tracked); return null; }
        Append(instance.Id, layout, [$"{Prefix} 已接管仍在執行的服務（PID {process.Id}）。之後的伺服器輸出不會出現在此日誌。"]);
        return process.Id;
    }

    public static bool MatchesServerBinary(string actualPath, DatabaseInstance instance)
    {
        try { return string.Equals(Path.GetFullPath(actualPath), Path.GetFullPath(instance.ServerBinaryPath), PathSafety.PathComparison); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public IReadOnlyList<string> Logs(Guid id, InstanceDirectoryLayout layout) { lock (_gate) return LogFor(id, layout).Buffer.ToList(); }

    public void ClearLogs(Guid id, InstanceDirectoryLayout layout)
    {
        lock (_gate)
        {
            var log = LogFor(id, layout);
            log.Buffer.Clear();
            log.CloseWriter();
            TryDo(() => File.WriteAllText(layout.ServiceLogFile, string.Empty));
        }
    }

    private void Append(Guid id, InstanceDirectoryLayout layout, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0) return;
        lock (_gate)
        {
            var log = LogFor(id, layout);
            log.Buffer.AddRange(lines);
            try
            {
                if (log.Writer is null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(layout.ServiceLogFile)!);
                    log.Writer = new StreamWriter(new FileStream(layout.ServiceLogFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), AtomicFile.Utf8NoBom);
                }
                for (var i = 0; i < lines.Count; i++) log.Writer.WriteLine(lines[i]);
                log.Writer.Flush();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log.CloseWriter(); }
        }
        LogsAppended?.Invoke(id, lines);
    }

    private InstanceLog LogFor(Guid id, InstanceDirectoryLayout layout)
    {
        if (_logs.TryGetValue(id, out var log)) return log;
        log = new InstanceLog(new RingBuffer<string>(MaxBufferedLines));
        log.Buffer.AddRange(ReadTail(layout.ServiceLogFile, MaxBufferedLines));
        return _logs[id] = log;
    }

    private void CloseLogWriter(Guid id) { lock (_gate) if (_logs.TryGetValue(id, out var log)) log.CloseWriter(); }

    private void RotateLogIfLarge(Guid id, InstanceDirectoryLayout layout) => TryDo(() =>
    {
        var info = new FileInfo(layout.ServiceLogFile);
        if (!info.Exists || info.Length < MaxLogBytesBeforeRotation) return;
        CloseLogWriter(id);
        File.Move(layout.ServiceLogFile, Path.Combine(layout.LogsDirectory, "service.1.log"), overwrite: true);
    });

    /// <summary>Reads the last <paramref name="maxLines"/> lines via adaptive tail window and reverse byte scan.</summary>
    public static List<string> ReadTail(string path, int maxLines, int maxBytes = 256 * 1024)
    {
        if (maxLines <= 0 || maxBytes <= 0 || !File.Exists(path)) return [];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0) return [];
            var cap = (int)Math.Min(stream.Length, maxBytes);
            var window = Math.Min(cap, Math.Max(4096, Math.Min(maxLines, 4096) * 96));
            while (true)
            {
                var lines = ReadTailWindow(stream, window, maxLines, stream.Length > window);
                if (lines.Count >= maxLines || window >= cap) return lines;
                window = Math.Min(cap, window * 4);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static List<string> ReadTailWindow(FileStream stream, int toRead, int maxLines, bool skipFirst)
    {
        var rented = ArrayPool<byte>.Shared.Rent(toRead);
        try
        {
            stream.Seek(-toRead, SeekOrigin.End);
            var filled = 0;
            while (filled < toRead) { var n = stream.Read(rented, filled, toRead - filled); if (n == 0) break; filled += n; }
            var span = rented.AsSpan(0, filled);
            if (!skipFirst && span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF) span = span[3..];
            var fastUtf8 = span.IndexOf((byte)0x1B) < 0 && Utf8.IsValid(span);
            var lines = new List<string>(Math.Min(maxLines, 64));
            for (var pos = span.Length; pos > 0 && lines.Count < maxLines;)
            {
                var nl = span[..pos].LastIndexOfAny((byte)'\r', (byte)'\n');
                var start = nl + 1;
                if (nl < 0 && skipFirst && lines.Count > 0) break;
                if (pos > start)
                {
                    var line = fastUtf8 ? Encoding.UTF8.GetString(span[start..pos]) : ConsoleText.DecodeLine(span[start..pos]);
                    if (line.Length > 0) lines.Add(line);
                }
                pos = nl;
            }
            lines.Reverse();
            return lines;
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private async Task OnExitedAsync(Guid id, InstanceDirectoryLayout layout, Tracked tracked)
    {
        await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
        bool report;
        lock (_gate) { if (!_processes.TryGetValue(id, out var cur) || cur != tracked) return; report = tracked.Ready && !tracked.StopRequested; }
        if (!report) return;
        var code = SafeExitCode(tracked.Process);
        Append(id, layout, [$"{Prefix} 服務行程已結束（exit code {code}）。"]);
        Forget(id, layout, tracked);
        TryDo(() => File.Delete(layout.PidFile));
        CloseLogWriter(id);
        ProcessExitedUnexpectedly?.Invoke(id, code);
    }

    private void Forget(Guid id, InstanceDirectoryLayout layout, Tracked tracked)
    {
        lock (_gate) { if (_processes.TryGetValue(id, out var cur) && cur == tracked) _processes.Remove(id); }
        if (HasExited(tracked.Process)) TryDo(() => File.Delete(layout.PidFile));
        tracked.Process.Dispose();
    }

    private static Process? OpenVerified(int? pid, DatabaseInstance instance)
    {
        if (pid is not > 0) return null;
        Process? p = null;
        try
        {
            p = Process.GetProcessById(pid.Value);
            if (!p.HasExited && p.MainModule?.FileName is { } path && MatchesServerBinary(path, instance)) return p;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        p?.Dispose();
        return null;
    }

    public static int? ReadPid(InstanceDirectoryLayout layout)
    {
        try { return File.Exists(layout.PidFile) && int.TryParse(File.ReadAllText(layout.PidFile).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null; }
        catch (IOException) { return null; }
    }

    private static void TryDo(Action action) { try { action(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    private static bool HasExited(Process p) { try { return p.HasExited; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; } }
    private static int SafeExitCode(Process p) { try { return p.ExitCode; } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return -1; } }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout)
    {
        if (HasExited(process)) return true;
        using var cts = new CancellationTokenSource(timeout);
        try { await process.WaitForExitAsync(cts.Token).ConfigureAwait(false); return true; }
        catch (OperationCanceledException) { return HasExited(process); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private sealed class Tracked(Process process)
    {
        public Process Process { get; } = process;
        public bool Ready { get; set; }
        public bool StopRequested { get; set; }
        public Task OutputPumps { get; set; } = Task.CompletedTask;
    }

    private sealed class InstanceLog(RingBuffer<string> buffer)
    {
        public RingBuffer<string> Buffer { get; } = buffer;
        public StreamWriter? Writer { get; set; }
        public void CloseWriter() { Writer?.Dispose(); Writer = null; }
    }
}
