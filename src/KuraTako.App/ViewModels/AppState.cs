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

public sealed class AppState : ObservableObject
{
    public const string HomeVariable = "KURATAKO_HOME";

    private readonly DispatcherQueue _dispatcher;
    private readonly string _settingsFile;
    private readonly DispatcherQueueTimer _monitor;
    private HashSet<string> _installedScoopPackages = new(StringComparer.OrdinalIgnoreCase);
    private Task _scoopTask = Task.CompletedTask;

    public AppState(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        var home = Environment.GetEnvironmentVariable(HomeVariable);
        _settingsFile = new StoragePaths(home).SettingsFile;
        Settings = InstanceRepository.LoadSettings(_settingsFile);
        Paths = new StoragePaths(string.IsNullOrWhiteSpace(home) ? Settings.CustomDataDirectory : home);
        Paths.EnsureBaseDirectoriesExist();
        Repository = new InstanceRepository(Paths);
        Scanner = new BinaryScanner(Paths);
        Processes = new InstanceProcessManager(new WindowsPortOwnerLookup());
        Processes.LogsAppended += (id, lines) => OnUi(() => Find(id)?.AppendLogs(lines));
        Processes.ProcessExitedUnexpectedly += (id, code) => OnUi(() =>
        {
            if (Find(id) is not { } vm) return;
            vm.MarkStopped();
            if (code != 0) { vm.Status = InstanceStatus.Error; vm.LastError = $"服務行程異常結束（exit code {code}），請查看日誌。"; }
            OnPropertyChanged(nameof(RunningCount));
        });

        _monitor = dispatcher.CreateTimer();
        _monitor.Interval = TimeSpan.FromSeconds(3);
        _monitor.Tick += async (_, _) => await RefreshResourcesAsync();
    }

    public StoragePaths Paths { get; }
    public InstanceRepository Repository { get; }
    public BinaryScanner Scanner { get; }
    public InstanceProcessManager Processes { get; }
    public BatchObservableCollection<InstanceViewModel> Instances { get; } = [];
    public BatchObservableCollection<InstalledBinary> Binaries { get; } = [];
    public IReadOnlyList<string> ScoopRoots { get; private set; } = [];

    public AppSettings Settings { get; private set => Set(ref field, value); } = null!;
    public bool IsScanning { get; private set => Set(ref field, value); }
    public bool HasScannedBinaries { get; private set => Set(ref field, value); }
    public ScoopJob? ScoopJob { get; private set => Set(ref field, value); }

    public int RunningCount => Instances.Count(i => i.Status == InstanceStatus.Running);
    public bool AnyActive => Instances.Any(i => i.Status is not (InstanceStatus.Stopped or InstanceStatus.Error));
    public bool IsScoopBusy => ScoopJob is { IsRunning: true };
    public string ScoopInstallRoot => ScoopCli.UserRoot();
    public bool IsScoopInstalled => ScoopCli.IsInstalled(ScoopInstallRoot);
    public bool IsScoopPackageInstalled(ScoopPackage package) => _installedScoopPackages.Contains(package.Name);

    public event Action<string, bool>? Notified;
    public event Action<ScoopJob>? ScoopJobFinished;
    public void Notify(string message, bool isError = false) => Notified?.Invoke(message, isError);
    public InstanceViewModel? Find(Guid id) => Instances.FirstOrDefault(i => i.Id == id);

    public async Task InitializeAsync()
    {
        var loaded = await Task.Run(() =>
            Repository.LoadInstances().Select(i => (Instance: i, Logs: Processes.Logs(i.Id, Paths.InstanceLayout(i.Id)), Pid: Processes.Adopt(i, Paths.InstanceLayout(i.Id)))).ToList());
        var vms = loaded.Select(x =>
        {
            var vm = new InstanceViewModel(x.Instance, x.Logs);
            if (x.Pid is { } pid) { vm.Status = InstanceStatus.Running; vm.Pid = pid; vm.StartedAt = ProcessStartTime(pid); }
            return vm;
        }).ToList();
        Instances.ReplaceAll(vms);
        OnPropertyChanged(nameof(RunningCount));

        await RescanBinariesAsync();
        await Task.WhenAll(Instances.Where(i => i.Instance.Options.AutoStart && i.CanStart).ToList().Select(StartAsync));
        _monitor.Start();
    }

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

    public async Task RestartAsync(InstanceViewModel vm) { await StopAsync(vm); await StartAsync(vm); }
    public Task StartAllAsync() => Task.WhenAll(Instances.Where(i => i.CanStart).ToList().Select(StartAsync));
    public Task StopAllAsync() => Task.WhenAll(Instances.Where(i => i.IsActive).ToList().Select(StopAsync));

    public async Task TestConnectionAsync(InstanceViewModel vm)
    {
        if (vm.IsTestingConnection) return;
        vm.IsTestingConnection = true;
        try
        {
            var inst = vm.Instance;
            var res = await Task.Run(() => EngineDriver.For(inst.Engine).TestConnectionAsync(inst));
            vm.ConnectionTestText = $"{(res.Succeeded ? "✓" : "✗")} {res.Detail}（{res.LatencyMs} ms，{res.CheckedAt:HH:mm:ss}）";
        }
        finally { vm.IsTestingConnection = false; }
    }

    public void ClearLogs(InstanceViewModel vm) { Processes.ClearLogs(vm.Id, Paths.InstanceLayout(vm.Id)); vm.Logs.Clear(); }
    public int SuggestPort(DatabaseEngineType engine) => PortScanner.NextAvailablePort(engine.DefaultPort(), Instances.Select(i => i.Instance.Port).ToHashSet());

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
            Engine = binary.Engine, Version = binary.Version, BinarySource = binary.Source,
            BinaryRootPath = binary.RootDirectory, ServerBinaryPath = binary.ServerBinaryPath, ClientBinaryPath = binary.ClientBinaryPath,
            Port = port, Options = options,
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
        try { await Task.Run(() => Repository.DeleteInstance(vm.Id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify($"無法完整刪除「{vm.Name}」的資料夾：{e.Message}", isError: true); }
        Instances.Remove(vm);
        OnPropertyChanged(nameof(RunningCount));
    }

    public int ReferenceCount(InstalledBinary binary) => Instances.Count(i =>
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
            var (roots, found, installedPkgs) = await Task.Run(async () =>
            {
                var allRoots = BinaryScanner.DefaultScoopRoots();
                var scanRoots = settings.AutoScanScoop ? allRoots : [];
                var binaries = await Scanner.ScanAsync(scanRoots, settings.CustomBinaryDirectories).ConfigureAwait(false);
                var pkgs = new HashSet<string>(
                    ScoopCatalog.All.Where(p => allRoots.Any(r => ScoopCli.IsInstalled(r, p))).Select(p => p.Name),
                    StringComparer.OrdinalIgnoreCase);
                return (scanRoots, binaries, pkgs);
            });
            ScoopRoots = roots;
            _installedScoopPackages = installedPkgs;
            Binaries.ReplaceAll(found);
            OnPropertyChanged(nameof(ScoopRoots));
        }
        finally { IsScanning = false; HasScannedBinaries = true; }
    }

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
        if (ReferenceCount(binary) > 0) { Notify($"仍有實例正在使用 {binary.Engine.DisplayName()} {binary.Version}，請先刪除這些實例。", isError: true); return; }
        SaveSettings(Settings with { CustomBinaryDirectories = Settings.CustomBinaryDirectories.Where(d => !string.Equals(d, binary.RootDirectory, StringComparison.OrdinalIgnoreCase)).ToList() });
        await RescanBinariesAsync();
    }

    public Task InstallScoopAsync() => StartScoopJob("Scoop", installScoop: true, package: null);
    public Task InstallScoopPackageAsync(ScoopPackage package) => StartScoopJob(package.DisplayName, installScoop: !IsScoopInstalled, package);
    public Task CancelScoopJobAsync() { ScoopJob?.Cancel(); return _scoopTask; }

    private Task StartScoopJob(string title, bool installScoop, ScoopPackage? package)
    {
        if (IsScoopBusy) { Notify("另一項 Scoop 安裝正在進行，請等它完成後再試。", isError: true); return _scoopTask; }
        var job = new ScoopJob(title);
        ScoopJob = job;
        OnPropertyChanged(nameof(IsScoopBusy));
        if (!Settings.AutoScanScoop) SaveSettings(Settings with { AutoScanScoop = true });
        return _scoopTask = RunScoopJobAsync(job, installScoop, package);
    }

    private async Task RunScoopJobAsync(ScoopJob job, bool installScoop, ScoopPackage? package)
    {
        var root = ScoopInstallRoot;
        var ps = ScoopCli.PowerShellPath();
        List<(CommandSpec Command, Func<bool> Done)> steps = [];
        if (installScoop) steps.Add((ScoopCli.InstallScoop(root, ps), () => ScoopCli.IsInstalled(root)));
        if (package is not null) steps.Add((ScoopCli.InstallPackage(root, package, ps), () => ScoopCli.IsInstalled(root, package)));

        try
        {
            foreach (var (cmd, done) in steps)
            {
                var res = await Task.Run(() => ProcessRunner.RunAsync(cmd, ScoopCli.Timeout, job.CancellationToken, line => OnUi(() => job.Append(line))));
                if (res.TimedOut) { job.Finish(ScoopJobState.Failed, $"安裝逾時（超過 {ScoopCli.Timeout.TotalMinutes:0} 分鐘），請檢查網路後再試一次。"); return; }
                if (!res.Succeeded || !done()) { job.Finish(ScoopJobState.Failed, ScoopCli.SummarizeFailure(res.Output)); return; }
            }
            job.Finish(ScoopJobState.Succeeded, package switch
            {
                null => "現在可以在版本中心一鍵安裝各個資料庫版本。",
                { Name: "mongosh" } => "MongoDB 實例的「開啟 CLI」現在可以使用了。",
                _ => $"已加入 {package.Engine.DisplayName()} 的版本清單，可以建立實例了。",
            });
        }
        catch (OperationCanceledException) { job.Finish(ScoopJobState.Canceled, "已取消安裝。下次安裝時，Scoop 會自動清除未完成的部分。"); }
        catch (System.ComponentModel.Win32Exception e) { job.Finish(ScoopJobState.Failed, $"無法啟動 Windows PowerShell：{e.Message}"); }
        finally
        {
            OnPropertyChanged(nameof(IsScoopBusy));
            OnPropertyChanged(nameof(IsScoopInstalled));
            await RescanBinariesAsync();
            foreach (var vm in Instances) vm.RefreshCli();
            ScoopJobFinished?.Invoke(job);
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        Settings = settings;
        try { InstanceRepository.SaveSettings(_settingsFile, settings); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify($"無法儲存設定：{e.Message}", isError: true); }
    }

    private async Task RefreshResourcesAsync()
    {
        var running = Instances.Where(i => i.Status == InstanceStatus.Running && i.Pid is not null).Select(i => (i.Id, Pid: i.Pid!.Value)).ToList();
        if (running.Count == 0) return;
        var memory = await Task.Run(() => running.Select(r => (r.Id, Bytes: WorkingSet(r.Pid))).ToList());
        foreach (var (id, bytes) in memory)
            if (Find(id) is { Status: InstanceStatus.Running } vm) { vm.MemoryBytes = bytes; vm.Tick(); }
    }

    private static long WorkingSet(int pid) { try { using var p = Process.GetProcessById(pid); return p.WorkingSet64; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return 0; } }
    private static DateTimeOffset? ProcessStartTime(int pid) { try { using var p = Process.GetProcessById(pid); return p.StartTime; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; } }
    private void OnUi(Action action) { if (_dispatcher.HasThreadAccess) action(); else _dispatcher.TryEnqueue(() => action()); }
}
