using System.Collections.ObjectModel;
using System.Diagnostics;
using KuraTako.App.Platform;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;

namespace KuraTako.App.ViewModels;

/// <summary>
/// The app's single state hub (counterpart of the macOS InstanceStore). Every UI action goes through it.
/// Owned by the UI thread; background work marshals results back through the dispatcher.
/// </summary>
public sealed class AppState : ObservableObject
{
    private readonly DispatcherQueue _dispatcher;
    private readonly string _settingsFile;
    private readonly DispatcherQueueTimer _monitor;
    private bool _isScanning;
    private bool _hasScannedBinaries;
    private AppSettings _settings;
    private ScoopJob? _scoopJob;
    private Task _scoopTask = Task.CompletedTask;

    public AppState(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        // KURATAKO_HOME: development / testing override that isolates settings and data from the real profile.
        var home = Environment.GetEnvironmentVariable(HomeVariable);
        _settingsFile = new StoragePaths(home).SettingsFile;
        _settings = InstanceRepository.LoadSettings(_settingsFile);
        Paths = new StoragePaths(string.IsNullOrWhiteSpace(home) ? _settings.CustomDataDirectory : home);
        Paths.EnsureBaseDirectoriesExist();
        Repository = new InstanceRepository(Paths);
        Scanner = new BinaryScanner(Paths);
        Processes = new InstanceProcessManager(new WindowsPortOwnerLookup());
        Processes.LogsAppended += (id, lines) => OnUi(() => Find(id)?.AppendLogs(lines));
        Processes.ProcessExitedUnexpectedly += (id, code) => OnUi(() =>
        {
            if (Find(id) is not { } vm) return;
            vm.MarkStopped();
            if (code != 0)
            {
                vm.Status = InstanceStatus.Error;
                vm.LastError = $"服務行程異常結束（exit code {code}），請查看日誌。";
            }
            OnPropertyChanged(nameof(RunningCount));
        });

        _monitor = dispatcher.CreateTimer();
        _monitor.Interval = TimeSpan.FromSeconds(3);
        _monitor.Tick += async (_, _) => await RefreshResourcesAsync();
    }

    public const string HomeVariable = "KURATAKO_HOME";

    public StoragePaths Paths { get; }
    public InstanceRepository Repository { get; }
    public BinaryScanner Scanner { get; }
    public InstanceProcessManager Processes { get; }
    public ObservableCollection<InstanceViewModel> Instances { get; } = [];
    public ObservableCollection<InstalledBinary> Binaries { get; } = [];
    public IReadOnlyList<string> ScoopRoots { get; private set; } = [];

    public AppSettings Settings
    {
        get => _settings;
        private set => Set(ref _settings, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set => Set(ref _isScanning, value);
    }

    /// <summary>False until the first scan finishes, so views don't flash a "nothing installed" state at launch.</summary>
    public bool HasScannedBinaries
    {
        get => _hasScannedBinaries;
        private set => Set(ref _hasScannedBinaries, value);
    }

    public int RunningCount => Instances.Count(i => i.Status == InstanceStatus.Running);
    public bool AnyActive => Instances.Any(i => i.Status != InstanceStatus.Stopped && i.Status != InstanceStatus.Error);

    /// <summary>User-facing messages for the window's notification bar: (text, isError).</summary>
    public event Action<string, bool>? Notified;

    public void Notify(string message, bool isError = false) => Notified?.Invoke(message, isError);

    public InstanceViewModel? Find(Guid id) => Instances.FirstOrDefault(i => i.Id == id);

    // MARK: - Startup

    public async Task InitializeAsync()
    {
        foreach (var instance in Repository.LoadInstances())
            Instances.Add(new InstanceViewModel(instance, Processes.Logs(instance.Id, Paths.InstanceLayout(instance.Id))));

        // Adopt servers left running by "keep running in background".
        var snapshot = Instances.Select(vm => vm.Instance).ToList();
        var adopted = await Task.Run(() => snapshot
            .Select(i => (i.Id, Pid: Processes.Adopt(i, Paths.InstanceLayout(i.Id))))
            .Where(x => x.Pid is not null)
            .ToList());
        foreach (var (id, pid) in adopted)
        {
            if (Find(id) is not { } vm) continue;
            vm.Status = InstanceStatus.Running;
            vm.Pid = pid;
            vm.StartedAt = ProcessStartTime(pid!.Value);
        }
        OnPropertyChanged(nameof(RunningCount));

        await RescanBinariesAsync();
        await Task.WhenAll(Instances.Where(i => i.Instance.Options.AutoStart && i.CanStart).ToList().Select(StartAsync));
        _monitor.Start();
    }

    // MARK: - Lifecycle

    public async Task StartAsync(InstanceViewModel vm)
    {
        if (!vm.CanStart) return;
        vm.Status = InstanceStatus.Starting;
        vm.LastError = null;
        var instance = vm.Instance;
        try
        {
            var pid = await Task.Run(() => Processes.StartAsync(instance, Paths.InstanceLayout(instance.Id)));
            vm.Pid = pid;
            vm.StartedAt = DateTimeOffset.Now;
            vm.Status = InstanceStatus.Running;
            await RefreshResourcesAsync();
        }
        catch (Exception e) when (e is EngineException or IOException or UnauthorizedAccessException)
        {
            vm.MarkStopped();
            vm.Status = InstanceStatus.Error;
            vm.LastError = e.Message;
            Notify($"{instance.Name}：{e.Message}", isError: true);
        }
        OnPropertyChanged(nameof(RunningCount));
    }

    public async Task StopAsync(InstanceViewModel vm)
    {
        if (vm.Status is InstanceStatus.Stopped or InstanceStatus.Stopping) return;
        vm.Status = InstanceStatus.Stopping;
        var instance = vm.Instance;
        await Task.Run(() => Processes.StopAsync(instance, Paths.InstanceLayout(instance.Id)));
        vm.MarkStopped();
        vm.LastError = null;
        OnPropertyChanged(nameof(RunningCount));
    }

    public async Task RestartAsync(InstanceViewModel vm)
    {
        await StopAsync(vm);
        await StartAsync(vm);
    }

    public Task StartAllAsync() => Task.WhenAll(Instances.Where(i => i.CanStart).ToList().Select(StartAsync));

    public Task StopAllAsync() => Task.WhenAll(Instances.Where(i => i.IsActive).ToList().Select(StopAsync));

    public async Task TestConnectionAsync(InstanceViewModel vm)
    {
        if (vm.IsTestingConnection) return;
        vm.IsTestingConnection = true;
        try
        {
            var instance = vm.Instance;
            var result = await Task.Run(() => EngineDriver.For(instance.Engine).TestConnectionAsync(instance));
            vm.ConnectionTestSucceeded = result.Succeeded;
            vm.ConnectionTestText = $"{(result.Succeeded ? "✓" : "✗")} {result.Detail}（{result.LatencyMs} ms，{result.CheckedAt:HH:mm:ss}）";
        }
        finally
        {
            vm.IsTestingConnection = false;
        }
    }

    public void ClearLogs(InstanceViewModel vm)
    {
        Processes.ClearLogs(vm.Id, Paths.InstanceLayout(vm.Id));
        vm.Logs.Clear();
    }

    // MARK: - Instance CRUD

    public int SuggestPort(DatabaseEngineType engine) =>
        PortScanner.NextAvailablePort(engine.DefaultPort(), Instances.Select(i => i.Instance.Port).ToHashSet());

    /// <exception cref="ArgumentException">Invalid port or one another instance already uses (message is user-facing).</exception>
    public InstanceViewModel CreateInstance(InstalledBinary binary, string name, int port, InstanceOptions options)
    {
        if (!PortScanner.IsValidPort(port)) throw new ArgumentException(EngineException.InvalidPort(port).Message);
        if (Instances.FirstOrDefault(i => i.Instance.Port == port) is { } clash)
            throw new ArgumentException($"Port {port} 已由實例「{clash.Name}」使用，請改用其他 Port。");

        var trimmed = name.Trim();
        var instance = new DatabaseInstance
        {
            Id = Guid.NewGuid(),
            Name = trimmed.Length == 0 ? $"{binary.Engine.DisplayName()} {binary.Version}" : trimmed,
            Engine = binary.Engine,
            Version = binary.Version,
            BinarySource = binary.Source,
            BinaryRootPath = binary.RootDirectory,
            ServerBinaryPath = binary.ServerBinaryPath,
            ClientBinaryPath = binary.ClientBinaryPath,
            Port = port,
            Options = options,
        };
        Repository.SaveInstance(instance);
        EngineDriver.For(instance.Engine).WriteConfig(instance, Paths.InstanceLayout(instance.Id));
        var vm = new InstanceViewModel(instance, []);
        Instances.Add(vm);
        return vm;
    }

    public void UpdateOptions(InstanceViewModel vm, Func<InstanceOptions, InstanceOptions> change)
    {
        var updated = vm.Instance with { Options = change(vm.Instance.Options) };
        Repository.SaveInstance(updated);
        vm.Instance = updated;
    }

    public async Task DeleteInstanceAsync(InstanceViewModel vm)
    {
        await StopAsync(vm);
        try
        {
            await Task.Run(() => Repository.DeleteInstance(vm.Id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify($"無法完整刪除「{vm.Name}」的資料夾：{e.Message}", isError: true);
        }
        Instances.Remove(vm);
        OnPropertyChanged(nameof(RunningCount));
    }

    // MARK: - Binaries

    public int ReferenceCount(InstalledBinary binary) => InstancesUsing(binary).Count();

    public IEnumerable<InstanceViewModel> InstancesUsing(InstalledBinary binary) => Instances.Where(i =>
        i.Engine == binary.Engine &&
        (string.Equals(i.Instance.ServerBinaryPath, binary.ServerBinaryPath, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(i.Instance.BinaryRootPath, binary.RootDirectory, StringComparison.OrdinalIgnoreCase)));

    public async Task RescanBinariesAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        try
        {
            var settings = Settings;
            ScoopRoots = settings.AutoScanScoop ? BinaryScanner.DefaultScoopRoots() : [];
            var roots = ScoopRoots;
            var found = await Task.Run(() => Scanner.ScanAsync(roots, settings.CustomBinaryDirectories));
            Binaries.Clear();
            foreach (var binary in found) Binaries.Add(binary);
            OnPropertyChanged(nameof(ScoopRoots));
        }
        finally
        {
            IsScanning = false;
            HasScannedBinaries = true;
        }
    }

    /// <returns>What was found in the folder; empty if nothing usable (the folder is then not saved).</returns>
    public async Task<IReadOnlyList<InstalledBinary>> AddCustomDirectoryAsync(string directory)
    {
        var found = await Task.Run(() => Scanner.DetectAsync(directory));
        if (found.Count == 0) return found;
        var root = found[0].RootDirectory;
        if (!Settings.CustomBinaryDirectories.Contains(root, StringComparer.OrdinalIgnoreCase))
            SaveSettings(Settings with { CustomBinaryDirectories = [.. Settings.CustomBinaryDirectories, root] });
        await RescanBinariesAsync();
        return found;
    }

    public async Task RemoveCustomDirectoryAsync(InstalledBinary binary)
    {
        if (ReferenceCount(binary) > 0)
        {
            Notify($"仍有實例正在使用 {binary.Engine.DisplayName()} {binary.Version}，請先刪除這些實例。", isError: true);
            return;
        }
        SaveSettings(Settings with
        {
            CustomBinaryDirectories = Settings.CustomBinaryDirectories
                .Where(d => !string.Equals(d, binary.RootDirectory, StringComparison.OrdinalIgnoreCase)).ToList(),
        });
        await RescanBinariesAsync();
    }

    // MARK: - Scoop installs

    /// <summary>The latest Scoop run started from the UI (running or finished), or null if none yet.</summary>
    public ScoopJob? ScoopJob
    {
        get => _scoopJob;
        private set => Set(ref _scoopJob, value);
    }

    public bool IsScoopBusy => ScoopJob is { IsRunning: true };

    /// <summary>Where Scoop is, or would be, installed for this user.</summary>
    public string ScoopInstallRoot => ScoopCli.UserRoot();

    public bool IsScoopInstalled => ScoopCli.IsInstalled(ScoopInstallRoot);

    public bool IsScoopPackageInstalled(ScoopPackage package) =>
        BinaryScanner.DefaultScoopRoots().Any(root => ScoopCli.IsInstalled(root, package));

    /// <summary>Raised on the UI thread when a Scoop run ends (succeeded, failed or canceled).</summary>
    public event Action<ScoopJob>? ScoopJobFinished;

    public Task InstallScoopAsync() => StartScoopJob("Scoop", installScoop: true, package: null);

    /// <summary>Installs the package, installing Scoop first when it is missing.</summary>
    public Task InstallScoopPackageAsync(ScoopPackage package) =>
        StartScoopJob(package.DisplayName, installScoop: !IsScoopInstalled, package);

    /// <summary>Stops the running Scoop job, if any, and waits for it to wind down.</summary>
    public Task CancelScoopJobAsync()
    {
        ScoopJob?.Cancel();
        return _scoopTask;
    }

    private Task StartScoopJob(string title, bool installScoop, ScoopPackage? package)
    {
        if (IsScoopBusy)
        {
            Notify("另一項 Scoop 安裝正在進行，請等它完成後再試。", isError: true);
            return _scoopTask;
        }
        var job = new ScoopJob(title);
        ScoopJob = job;
        OnPropertyChanged(nameof(IsScoopBusy));
        // What Scoop installs must show up in the version center.
        if (!Settings.AutoScanScoop) SaveSettings(Settings with { AutoScanScoop = true });
        _scoopTask = RunScoopJobAsync(job, installScoop, package);
        return _scoopTask;
    }

    private async Task RunScoopJobAsync(ScoopJob job, bool installScoop, ScoopPackage? package)
    {
        var root = ScoopInstallRoot;
        var powerShell = ScoopCli.PowerShellPath();
        var steps = new List<(CommandSpec Command, Func<bool> Done)>();
        if (installScoop) steps.Add((ScoopCli.InstallScoop(root, powerShell), () => ScoopCli.IsInstalled(root)));
        if (package is not null) steps.Add((ScoopCli.InstallPackage(root, package, powerShell), () => ScoopCli.IsInstalled(root, package)));

        try
        {
            foreach (var (command, done) in steps)
            {
                var result = await Task.Run(() => ProcessRunner.RunAsync(command, ScoopCli.Timeout, job.CancellationToken,
                    line => OnUi(() => job.Append(line))));
                if (result.TimedOut)
                {
                    job.Finish(ScoopJobState.Failed, $"安裝逾時（超過 {ScoopCli.Timeout.TotalMinutes:0} 分鐘），請檢查網路後再試一次。");
                    return;
                }
                if (!result.Succeeded || !done())
                {
                    job.Finish(ScoopJobState.Failed, ScoopCli.SummarizeFailure(result.Output));
                    return;
                }
            }
            job.Finish(ScoopJobState.Succeeded, package switch
            {
                null => "現在可以在版本中心一鍵安裝各個資料庫版本。",
                { Name: "mongosh" } => "MongoDB 實例的「開啟 CLI」現在可以使用了。",
                _ => $"已加入 {package.Engine.DisplayName()} 的版本清單，可以建立實例了。",
            });
        }
        catch (OperationCanceledException)
        {
            job.Finish(ScoopJobState.Canceled, "已取消安裝。下次安裝時，Scoop 會自動清除未完成的部分。");
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            job.Finish(ScoopJobState.Failed, $"無法啟動 Windows PowerShell：{e.Message}");
        }
        finally
        {
            OnPropertyChanged(nameof(IsScoopBusy));
            OnPropertyChanged(nameof(IsScoopInstalled));
            await RescanBinariesAsync();
            foreach (var vm in Instances) vm.RefreshCli();
            ScoopJobFinished?.Invoke(job);
        }
    }

    // MARK: - Settings

    public void SaveSettings(AppSettings settings)
    {
        Settings = settings;
        try
        {
            InstanceRepository.SaveSettings(_settingsFile, settings);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notify($"無法儲存設定：{e.Message}", isError: true);
        }
    }

    // MARK: - Internals

    private async Task RefreshResourcesAsync()
    {
        var running = Instances.Where(i => i.Status == InstanceStatus.Running && i.Pid is not null).Select(i => (i.Id, Pid: i.Pid!.Value)).ToList();
        if (running.Count == 0) return;
        var memory = await Task.Run(() => running.Select(r => (r.Id, Bytes: WorkingSet(r.Pid))).ToList());
        foreach (var (id, bytes) in memory)
        {
            if (Find(id) is not { Status: InstanceStatus.Running } vm) continue;
            vm.MemoryBytes = bytes;
            vm.Tick();
        }
    }

    private static long WorkingSet(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.WorkingSet64;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return 0;
        }
    }

    private static DateTimeOffset? ProcessStartTime(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return process.StartTime;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private void OnUi(Action action)
    {
        if (_dispatcher.HasThreadAccess) action();
        else _dispatcher.TryEnqueue(() => action());
    }
}
