using System.Diagnostics;
using System.Globalization;
using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Processes;

/// <summary>
/// Starts, stops and adopts database server processes, and keeps each instance's log
/// (<c>logs\service.log</c> plus an in-memory tail). Thread-safe; events are raised on thread-pool threads.
/// </summary>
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
    private readonly Dictionary<Guid, InstanceLog> _logs = [];

    /// <summary>New log lines for an instance.</summary>
    public event Action<Guid, IReadOnlyList<string>>? LogsAppended;

    /// <summary>A running server exited without <see cref="StopAsync"/> being called (crash or external kill).</summary>
    public event Action<Guid, int>? ProcessExitedUnexpectedly;

    public bool IsActive(Guid id)
    {
        lock (_gate) return _processes.TryGetValue(id, out var t) && !HasExited(t.Process);
    }

    public int? ProcessId(Guid id)
    {
        lock (_gate) return _processes.TryGetValue(id, out var t) && !HasExited(t.Process) ? t.Process.Id : null;
    }

    // MARK: - Start

    /// <summary>Port check → first-run initialization → config → launch → wait until the port accepts connections.</summary>
    /// <returns>The server's PID.</returns>
    /// <exception cref="EngineException">Any failure, with a user-facing message.</exception>
    public async Task<int> StartAsync(DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken cancellationToken = default)
    {
        if (!PortScanner.IsValidPort(instance.Port)) throw EngineException.InvalidPort(instance.Port);
        if (IsActive(instance.Id)) return ProcessId(instance.Id) ?? 0;
        layout.EnsureDirectoriesExist();
        RotateLogIfLarge(instance.Id, layout);

        if (!PortScanner.IsPortAvailable(instance.Port))
            throw EngineException.PortConflict(instance.Port, portOwners?.DescribeListener(instance.Port));

        var driver = EngineDriver.For(instance.Engine);
        if (!driver.IsInitialized(layout)) await InitializeAsync(driver, instance, layout, cancellationToken).ConfigureAwait(false);

        if (!instance.Options.LockCustomConfig || !File.Exists(layout.ConfigFile(instance.Engine)))
            driver.WriteConfig(instance, layout);

        var spec = driver.LaunchCommand(instance, layout);
        Append(instance.Id, layout, [$"{Prefix} 啟動命令：{spec.DisplayText}"]);

        var process = new Process { StartInfo = ProcessRunner.CreateStartInfo(spec), EnableRaisingEvents = true };
        var tracked = new Tracked(process, owned: true);
        process.Exited += (_, _) => OnExited(instance.Id, layout, tracked);

        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            process.Dispose();
            throw new EngineException(EngineErrorKind.BinaryNotFound, $"無法啟動 {spec.ExecutablePath}：{e.Message}", e);
        }
        void OnLine(string line) => Append(instance.Id, layout, [line]);
        tracked.OutputPumps = Task.WhenAll(
            ConsoleText.PumpLinesAsync(process.StandardOutput.BaseStream, OnLine),
            ConsoleText.PumpLinesAsync(process.StandardError.BaseStream, OnLine));
        lock (_gate) _processes[instance.Id] = tracked;
        var pid = process.Id;
        TryWritePid(layout, pid);

        var deadline = Stopwatch.StartNew();
        var delay = TimeSpan.FromMilliseconds(50);
        while (deadline.Elapsed < StartupTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (HasExited(process))
            {
                await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
                var code = SafeExitCode(process);
                Forget(instance.Id, layout, tracked);
                throw EngineException.ProcessExited(instance.Name, code);
            }
            if (await driver.HealthCheckAsync(instance, cancellationToken).ConfigureAwait(false))
            {
                if (await driver.PostStartAsync(instance, cancellationToken).ConfigureAwait(false) is { } note)
                    Append(instance.Id, layout, [$"{Prefix} {note}"]);
                lock (_gate)
                {
                    if (_processes.TryGetValue(instance.Id, out var current) && current == tracked) tracked.Ready = true;
                }
                if (!tracked.Ready || HasExited(process))
                    throw EngineException.ProcessExited(instance.Name, SafeExitCode(process));
                Append(instance.Id, layout, [$"{Prefix} 服務已就緒（PID {pid}，Port {instance.Port}）。"]);
                return pid;
            }
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromMilliseconds(Math.Min(500, delay.TotalMilliseconds * 2));
        }

        Append(instance.Id, layout, [$"{Prefix} 等待 {StartupTimeout.TotalSeconds:0} 秒仍未就緒，已終止行程。"]);
        ProcessRunner.KillTree(process);
        await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);
        Forget(instance.Id, layout, tracked);
        throw EngineException.StartupTimeout(instance.Name);
    }

    private async Task InitializeAsync(EngineDriver driver, DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken cancellationToken)
    {
        var command = driver.InitializeCommand(instance, layout);
        if (command is null) return;

        Append(instance.Id, layout, [$"{Prefix} 首次啟動，正在初始化 {instance.Engine.DisplayName()} 資料目錄…", $"{Prefix} {command.DisplayText}"]);
        // A failed earlier attempt can leave partial files behind; every initializer requires an empty directory.
        if (Directory.Exists(layout.DataDirectory)) Directory.Delete(layout.DataDirectory, recursive: true);
        if (instance.Engine != DatabaseEngineType.MariaDb) Directory.CreateDirectory(layout.DataDirectory);

        ProcessResult result;
        try
        {
            result = await ProcessRunner.RunAsync(command, InitializationTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw EngineException.InitializationFailed(e.Message);
        }
        Append(instance.Id, layout, SplitLines(result.Output));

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

    // MARK: - Stop

    /// <summary>
    /// Engine-specific graceful shutdown, then up to <see cref="StopTimeout"/> to exit, then kill the process tree.
    /// A PID from <c>run.pid</c> is only acted on if it still runs this instance's server executable.
    /// </summary>
    public async Task StopAsync(DatabaseInstance instance, InstanceDirectoryLayout layout, CancellationToken cancellationToken = default)
    {
        Tracked? tracked;
        lock (_gate)
        {
            _processes.TryGetValue(instance.Id, out tracked);
            if (tracked is not null) tracked.StopRequested = true;
        }

        var process = tracked?.Process ?? OpenVerified(ReadPid(layout), instance);
        if (process is null || HasExited(process))
        {
            if (tracked is not null) Forget(instance.Id, layout, tracked);
            TryDelete(layout.PidFile);
            return;
        }

        var pid = process.Id;
        Append(instance.Id, layout, [$"{Prefix} 正在停止服務（PID {pid}）…"]);
        var method = await EngineDriver.For(instance.Engine)
            .RequestGracefulStopAsync(instance, layout, pid, cancellationToken).ConfigureAwait(false);
        var requested = method is not null;
        if (requested) Append(instance.Id, layout, [$"{Prefix} 已送出關閉要求（{method}）。"]);

        if (!requested || !await WaitForExitAsync(process, StopTimeout).ConfigureAwait(false))
        {
            Append(instance.Id, layout, [requested
                ? $"{Prefix} 等待 {StopTimeout.TotalSeconds:0} 秒仍未結束，強制終止行程。"
                : instance.Engine == DatabaseEngineType.Memcached
                    ? $"{Prefix} Memcached 不寫入磁碟，直接結束行程。"
                    : $"{Prefix} 無法送出關閉要求，強制終止行程。"]);
            ProcessRunner.KillTree(process);
            await WaitForExitAsync(process, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        if (tracked is not null) await ProcessRunner.DrainAsync(tracked.OutputPumps).ConfigureAwait(false);

        Append(instance.Id, layout, [$"{Prefix} 服務已停止。"]);
        if (tracked is not null) Forget(instance.Id, layout, tracked);
        else process.Dispose();
        TryDelete(layout.PidFile);
        CloseLogWriter(instance.Id);
    }

    // MARK: - Adoption

    /// <summary>
    /// After an app restart: adopts a server left running (quit behavior "keep running") if <c>run.pid</c>
    /// names a live process whose executable is exactly this instance's server binary. Its output can no
    /// longer be captured, but exits are still reported.
    /// </summary>
    public int? Adopt(DatabaseInstance instance, InstanceDirectoryLayout layout)
    {
        if (ProcessId(instance.Id) is { } existing) return existing;
        var process = OpenVerified(ReadPid(layout), instance);
        if (process is null) return null;

        var tracked = new Tracked(process, owned: false) { Ready = true };
        try
        {
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => OnExited(instance.Id, layout, tracked);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            process.Dispose();
            return null;
        }
        lock (_gate) _processes[instance.Id] = tracked;
        if (HasExited(process))
        {
            Forget(instance.Id, layout, tracked);
            return null;
        }
        Append(instance.Id, layout, [$"{Prefix} 已接管仍在執行的服務（PID {process.Id}）。之後的伺服器輸出不會出現在此日誌。"]);
        return process.Id;
    }

    /// <summary>True if <paramref name="actualPath"/> is the instance's server binary (full path, case-insensitive on Windows).</summary>
    public static bool MatchesServerBinary(string actualPath, DatabaseInstance instance)
    {
        try
        {
            return string.Equals(Path.GetFullPath(actualPath), Path.GetFullPath(instance.ServerBinaryPath), PathSafety.PathComparison);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    // MARK: - Logs

    public IReadOnlyList<string> Logs(Guid id, InstanceDirectoryLayout layout)
    {
        lock (_gate) return LogFor(id, layout).Buffer.ToList();
    }

    public void ClearLogs(Guid id, InstanceDirectoryLayout layout)
    {
        lock (_gate)
        {
            var log = LogFor(id, layout);
            log.Buffer.Clear();
            log.Writer?.Dispose();
            log.Writer = null;
            try { File.WriteAllText(layout.ServiceLogFile, string.Empty); }
            catch (IOException) { }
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
                log.Writer ??= OpenLogWriter(layout.ServiceLogFile);
                foreach (var line in lines) log.Writer.WriteLine(line);
                log.Writer.Flush();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log.Writer?.Dispose();
                log.Writer = null;
            }
        }
        LogsAppended?.Invoke(id, lines);
    }

    private InstanceLog LogFor(Guid id, InstanceDirectoryLayout layout)
    {
        if (_logs.TryGetValue(id, out var log)) return log;
        log = new InstanceLog(new RingBuffer<string>(MaxBufferedLines));
        log.Buffer.AddRange(ReadTail(layout.ServiceLogFile, MaxBufferedLines));
        _logs[id] = log;
        return log;
    }

    private void CloseLogWriter(Guid id)
    {
        lock (_gate)
        {
            if (!_logs.TryGetValue(id, out var log)) return;
            log.Writer?.Dispose();
            log.Writer = null;
        }
    }

    private void RotateLogIfLarge(Guid id, InstanceDirectoryLayout layout)
    {
        try
        {
            var info = new FileInfo(layout.ServiceLogFile);
            if (!info.Exists || info.Length < MaxLogBytesBeforeRotation) return;
            CloseLogWriter(id);
            File.Move(layout.ServiceLogFile, Path.Combine(layout.LogsDirectory, "service.1.log"), overwrite: true);
        }
        catch (IOException) { }
    }

    private static StreamWriter OpenLogWriter(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        return new StreamWriter(stream, AtomicFile.Utf8NoBom);
    }

    /// <summary>Last <paramref name="maxLines"/> lines of a log file without reading all of it.</summary>
    public static List<string> ReadTail(string path, int maxLines, int maxBytes = 256 * 1024)
    {
        try
        {
            if (!File.Exists(path)) return [];
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var skipFirst = false;
            if (stream.Length > maxBytes)
            {
                stream.Seek(-maxBytes, SeekOrigin.End);
                skipFirst = true; // probably starts mid-line
            }
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var lines = SplitLines(reader.ReadToEnd());
            if (skipFirst && lines.Count > 0) lines.RemoveAt(0);
            return lines.Count > maxLines ? lines.GetRange(lines.Count - maxLines, maxLines) : lines;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // MARK: - Internals

    private void OnExited(Guid id, InstanceDirectoryLayout layout, Tracked tracked)
    {
        // Let the output pumps drain, so the last lines (often the crash reason) are logged before the event.
        ProcessRunner.DrainAsync(tracked.OutputPumps).GetAwaiter().GetResult();
        bool report;
        lock (_gate)
        {
            if (!_processes.TryGetValue(id, out var current) || current != tracked) return;
            report = tracked.Ready && !tracked.StopRequested;
        }
        if (!report) return;
        var code = SafeExitCode(tracked.Process);
        Append(id, layout, [$"{Prefix} 服務行程已結束（exit code {code}）。"]);
        Forget(id, layout, tracked);
        TryDelete(layout.PidFile);
        CloseLogWriter(id);
        ProcessExitedUnexpectedly?.Invoke(id, code);
    }

    private void Forget(Guid id, InstanceDirectoryLayout layout, Tracked tracked)
    {
        lock (_gate)
        {
            if (_processes.TryGetValue(id, out var current) && current == tracked) _processes.Remove(id);
        }
        if (HasExited(tracked.Process)) TryDelete(layout.PidFile);
        tracked.Process.Dispose();
    }

    private static Process? OpenVerified(int? pid, DatabaseInstance instance)
    {
        if (pid is not > 0) return null;
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid.Value);
            if (process.HasExited) { process.Dispose(); return null; }
            var path = process.MainModule?.FileName;
            if (path is not null && MatchesServerBinary(path, instance)) return process;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        process?.Dispose();
        return null;
    }

    public static int? ReadPid(InstanceDirectoryLayout layout)
    {
        try
        {
            return File.Exists(layout.PidFile) && int.TryParse(File.ReadAllText(layout.PidFile).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ? pid : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void TryWritePid(InstanceDirectoryLayout layout, int pid)
    {
        try { AtomicFile.WriteAllText(layout.PidFile, pid.ToString(CultureInfo.InvariantCulture)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return true; }
    }

    private static int SafeExitCode(Process process)
    {
        try { return process.ExitCode; }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return -1; }
    }

    private static async Task<bool> WaitForExitAsync(Process process, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (!HasExited(process))
        {
            if (watch.Elapsed >= timeout) return false;
            await Task.Delay(100).ConfigureAwait(false);
        }
        return true;
    }

    private static List<string> SplitLines(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(AnsiText.Strip).ToList();

    private sealed class Tracked(Process process, bool owned)
    {
        public Process Process { get; } = process;
        /// <summary>True if we launched it (and capture its output); false if adopted from run.pid.</summary>
        public bool Owned { get; } = owned;
        public bool Ready { get; set; }
        public bool StopRequested { get; set; }
        /// <summary>Completes when stdout and stderr reach EOF; already complete for adopted processes.</summary>
        public Task OutputPumps { get; set; } = Task.CompletedTask;
    }

    private sealed class InstanceLog(RingBuffer<string> buffer)
    {
        public RingBuffer<string> Buffer { get; } = buffer;
        public StreamWriter? Writer { get; set; }
    }
}
