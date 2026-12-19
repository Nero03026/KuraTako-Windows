using System.Diagnostics;
using KuraTako.App.Platform;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Networking;
using KuraTako.Core.Processes;
using KuraTako.Core.Runtimes;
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
    private HashSet<string> _unfinishedScoopPackages = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _removableScoopPackages = new(StringComparer.OrdinalIgnoreCase);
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
            if (code != 0)
            {
                vm.Status = InstanceStatus.Error;
                vm.LastError = $"服務行程異常結束（exit code {code}），請查看日誌。";
                Notify($"{vm.Name}：{vm.LastError}", isError: true);
            }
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
    public BatchObservableCollection<InstalledRuntime> Runtimes { get; } = [];
    public IReadOnlyList<string> ScoopRoots { get; private set; } = [];

    public AppSettings Settings { get; private set => Set(ref field, value); } = null!;
    public bool IsScanning { get; private set => Set(ref field, value); }
    public bool HasScannedBinaries { get; private set => Set(ref field, value); }
    public ScoopJob? ScoopJob { get; private set => Set(ref field, value); }
    /// <summary>The Version Center shows PHP and Node.js rather than the databases; kept while the app runs.</summary>
    public bool VersionCenterShowsRuntimes { get; set; }
    /// <summary>
    /// No vcruntime140.dll in the system folder: PHP for Windows needs the Visual C++ Redistributable, whose
    /// installer requires administrator rights, so KuraTako can only point to it.
    /// </summary>
    public bool IsVcRuntimeMissing { get; private set => Set(ref field, value); }

    public int RunningCount => Instances.Count(i => i.Status == InstanceStatus.Running);
    public bool AnyActive => Instances.Any(i => i.Status is not (InstanceStatus.Stopped or InstanceStatus.Error));
    public bool IsScoopBusy => ScoopJob is { IsRunning: true };
    public string ScoopInstallRoot => ScoopCli.UserRoot();
    public bool IsScoopInstalled => ScoopCli.IsInstalled(ScoopInstallRoot);
    public bool IsScoopPackageInstalled(ScoopPackage package) => _installedScoopPackages.Contains(package.Name);
    /// <summary>A failed install of the package is left in the user's Scoop (<see cref="ScoopCli.IsUnfinished"/>).</summary>
    public bool IsScoopPackageUnfinished(ScoopPackage package) => _unfinishedScoopPackages.Contains(package.Name);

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

    /// <summary>
    /// For logoff and shutdown, where Windows may end the process as soon as the UI thread returns: stops every
    /// database on the thread pool and blocks until they are down or <paramref name="limit"/> has passed.
    /// </summary>
    public void StopAllBlocking(TimeSpan limit)
    {
        var active = Instances.Where(i => i.IsActive).Select(i => i.Instance).ToList();
        if (active.Count == 0) return;
        var stops = Task.Run(() => Task.WhenAll(active.Select(i => Processes.StopAsync(i, Paths.InstanceLayout(i.Id)))));
        try { stops.Wait(limit); }
        catch (AggregateException) { }
    }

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

    public BinaryRemoval? RemovalFor(InstalledBinary binary) => BinaryRemoval.For(binary, ScoopInstallRoot, Paths);
    public BinaryRemoval? RemovalFor(InstalledRuntime runtime) => BinaryRemoval.For(runtime, ScoopInstallRoot, Paths);
    /// <summary>Removing the package from the user's Scoop, installed or <see cref="IsScoopPackageUnfinished">unfinished</see>.</summary>
    public BinaryRemoval? RemovalFor(ScoopPackage package) =>
        _removableScoopPackages.Contains(package.Name) ? BinaryRemoval.ForScoopPackage(package.Name, ScoopInstallRoot) : null;
    public List<InstanceViewModel> InstancesUsing(BinaryRemoval removal) => Instances.Where(i => removal.IsUsedBy(i.Instance)).ToList();

    /// <summary>Removes an installed version as <see cref="RemovalFor(InstalledBinary)"/> describes; the caller has confirmed.</summary>
    public Task RemoveBinaryAsync(InstalledBinary binary) =>
        RemovalFor(binary) is { } removal ? RemoveAsync(removal, $"{binary.Engine.DisplayName()} {binary.Version}") : Task.CompletedTask;

    /// <summary>Removes a PHP or Node.js version as <see cref="RemovalFor(InstalledRuntime)"/> describes; the caller has confirmed.</summary>
    public Task RemoveRuntimeAsync(InstalledRuntime runtime) =>
        RemovalFor(runtime) is { } removal ? RemoveAsync(removal, runtime.DisplayName) : Task.CompletedTask;

    /// <summary>Opens a terminal whose PATH (and, for PHP, ini folders) use <paramref name="runtime"/>; nothing global changes.</summary>
    public void OpenRuntimeTerminal(InstalledRuntime runtime, string? workingDirectory = null)
    {
        var folder = workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { Shell.OpenPowerShell(RuntimeTerminal.Script(runtime, folder), RuntimeTerminal.WindowTitle(runtime), Settings.PreferredTerminal); }
        catch (InvalidOperationException e) { Notify(e.Message, isError: true); }
    }

    /// <summary>Removes the package from the user's Scoop (<see cref="RemovalFor(ScoopPackage)"/>); the caller has confirmed.</summary>
    public Task RemoveScoopPackageAsync(ScoopPackage package) =>
        RemovalFor(package) is { } removal ? RemoveAsync(removal, package.DisplayName) : Task.CompletedTask;

    private async Task RemoveAsync(BinaryRemoval removal, string label)
    {
        if (InstancesUsing(removal) is { Count: > 0 } users)
        {
            Notify($"仍有實例使用 {label}（{string.Join("、", users.Select(u => u.Name))}），請先刪除這些實例。", isError: true);
            return;
        }
        switch (removal.Kind)
        {
            case BinaryRemovalKind.ForgetFolder:
                SaveSettings(Settings with { CustomBinaryDirectories = Settings.CustomBinaryDirectories.Where(d => !string.Equals(d, removal.Directory, StringComparison.OrdinalIgnoreCase)).ToList() });
                await RescanBinariesAsync();
                break;
            case BinaryRemovalKind.DeleteFolder:
                try { await Task.Run(() => Directory.Delete(removal.Directory, recursive: true)); Notify($"已刪除 {label}。"); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify($"無法完整刪除 {label}：{e.Message}", isError: true); }
                await RescanBinariesAsync();
                break;
            case BinaryRemovalKind.ScoopUninstall:
                var root = removal.ScoopRoot!;
                var package = removal.Package!;
                await StartScoopJob(new ScoopJob(package, "移除"),
                    [(ScoopCli.UninstallPackage(root, package, ScoopCli.PowerShellPath()), () => !Directory.Exists(removal.Directory))],
                    $"已從 Scoop 移除 {package}。");
                break;
        }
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
            var userRoot = ScoopInstallRoot;
            var (roots, found, runtimes, installedPkgs, unfinishedPkgs, removablePkgs, vcMissing) = await Task.Run(async () =>
            {
                var allRoots = BinaryScanner.DefaultScoopRoots();
                var scanRoots = settings.AutoScanScoop ? allRoots : [];
                var binaries = await Scanner.ScanAsync(scanRoots, settings.CustomBinaryDirectories).ConfigureAwait(false);
                var runtimes = Scanner.ScanRuntimes(scanRoots, settings.CustomBinaryDirectories);
                var pkgs = new HashSet<string>(
                    ScoopCatalog.All.Where(p => allRoots.Any(r => ScoopCli.IsInstalled(r, p))).Select(p => p.Name),
                    StringComparer.OrdinalIgnoreCase);
                // Only the user's own Scoop: KuraTako can't uninstall from the global one, which needs administrator rights.
                var unfinished = new HashSet<string>(
                    ScoopCatalog.All.Where(p => !pkgs.Contains(p.Name) && ScoopCli.IsUnfinished(userRoot, p.Name)).Select(p => p.Name),
                    StringComparer.OrdinalIgnoreCase);
                var removable = new HashSet<string>(
                    ScoopCatalog.All.Where(p => unfinished.Contains(p.Name) || ScoopCli.IsInstalled(userRoot, p.Name)).Select(p => p.Name),
                    StringComparer.OrdinalIgnoreCase);
                var vcMissing = !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vcruntime140.dll"));
                return (scanRoots, binaries, runtimes, pkgs, unfinished, removable, vcMissing);
            });
            ScoopRoots = roots;
            _installedScoopPackages = installedPkgs;
            _unfinishedScoopPackages = unfinishedPkgs;
            _removableScoopPackages = removablePkgs;
            IsVcRuntimeMissing = vcMissing;
            Binaries.ReplaceAll(found);
            Runtimes.ReplaceAll(runtimes);
            OnPropertyChanged(nameof(ScoopRoots));
        }
        finally { IsScanning = false; HasScannedBinaries = true; }
    }

    /// <summary>Adds a folder holding database servers, PHP or Node.js; returns what was found in it.</summary>
    public async Task<IReadOnlyList<string>> AddCustomDirectoryAsync(string directory)
    {
        var (binaries, runtimes) = await Task.Run(async () => (await Scanner.DetectAsync(directory), BinaryScanner.DetectRuntimes(directory)));
        List<string> found = [.. binaries.Select(b => $"{b.Engine.DisplayName()} {b.Version}"), .. runtimes.Select(r => r.DisplayName)];
        if (found.Count == 0) return found;
        var root = binaries.Count > 0 ? binaries[0].RootDirectory : runtimes[0].RootDirectory;
        if (!Settings.CustomBinaryDirectories.Contains(root, StringComparer.OrdinalIgnoreCase))
            SaveSettings(Settings with { CustomBinaryDirectories = [.. Settings.CustomBinaryDirectories, root] });
        await RescanBinariesAsync();
        return found;
    }

    public Task InstallScoopAsync()
    {
        var root = ScoopInstallRoot;
        return StartScoopJob(new ScoopJob("Scoop", "安裝"), [(ScoopCli.InstallScoop(root, ScoopCli.PowerShellPath()), () => ScoopCli.IsInstalled(root))],
            "現在可以在版本中心一鍵安裝各個資料庫版本。");
    }

    public Task InstallScoopPackageAsync(ScoopPackage package)
    {
        var root = ScoopInstallRoot;
        var ps = ScoopCli.PowerShellPath();
        List<(CommandSpec, Func<bool>)> steps = [];
        if (!IsScoopInstalled) steps.Add((ScoopCli.InstallScoop(root, ps), () => ScoopCli.IsInstalled(root)));
        steps.Add((ScoopCli.InstallPackage(root, package, ps), () => ScoopCli.IsInstalled(root, package)));
        return StartScoopJob(new ScoopJob(package.DisplayName, "安裝"), steps,
            package.Name == "mongosh" ? "MongoDB 實例的「開啟 CLI」現在可以使用了。"
            : package.Runtime is not null ? $"已加入 {package.Product.DisplayName} 的版本清單，可以用這個版本開啟終端機了。"
            : $"已加入 {package.Product.DisplayName} 的版本清單，可以建立實例了。");
    }

    public Task CancelScoopJobAsync() { ScoopJob?.Cancel(); return _scoopTask; }

    private Task StartScoopJob(ScoopJob job, IReadOnlyList<(CommandSpec Command, Func<bool> Done)> steps, string succeeded)
    {
        if (IsScoopBusy) { Notify("另一項 Scoop 作業正在進行，請等它完成後再試。", isError: true); return _scoopTask; }
        ScoopJob = job;
        OnPropertyChanged(nameof(IsScoopBusy));
        if (!Settings.AutoScanScoop) SaveSettings(Settings with { AutoScanScoop = true });
        return _scoopTask = RunScoopJobAsync(job, steps, succeeded);
    }

    private async Task RunScoopJobAsync(ScoopJob job, IReadOnlyList<(CommandSpec Command, Func<bool> Done)> steps, string succeeded)
    {
        try
        {
            foreach (var (cmd, done) in steps)
            {
                for (var retries = 0; ; retries++)
                {
                    var res = await Task.Run(() => ProcessRunner.RunAsync(cmd, ScoopCli.Timeout, job.CancellationToken, line => OnUi(() => job.Append(line))));
                    if (res.TimedOut) { job.Finish(ScoopJobState.Failed, $"{job.Verb}逾時（超過 {ScoopCli.Timeout.TotalMinutes:0} 分鐘），請檢查網路後再試一次。"); return; }
                    if (res.Succeeded && done()) break;
                    // A shim failure right after extracting: the antivirus is usually still scanning the new files.
                    if (ScoopCli.RetryDelay(res.Output, retries) is not { } delay) { job.Finish(ScoopJobState.Failed, ScoopCli.DescribeFailure(res.Output)); return; }
                    job.Append($"{ScoopCli.StepPrefix}剛解壓縮的檔案暫時無法讀取，通常是防毒軟體還在掃描新檔案。{delay.TotalSeconds:0} 秒後自動重試（第 {retries + 1} 次，最多 {ScoopCli.ShimRetryDelays.Count} 次）…");
                    await Task.Delay(delay, job.CancellationToken);
                }
            }
            job.Finish(ScoopJobState.Succeeded, succeeded);
        }
        catch (OperationCanceledException) { job.Finish(ScoopJobState.Canceled, $"已取消{job.Verb}。下次{job.Verb}時，Scoop 會自動處理未完成的部分。"); }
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
        var memory = await Task.Run(() => { Processes.PollExits(); return running.Select(r => (r.Id, Bytes: WorkingSet(r.Pid))).ToList(); });
        foreach (var (id, bytes) in memory)
            if (Find(id) is { Status: InstanceStatus.Running } vm) { vm.MemoryBytes = bytes; vm.Tick(); }
    }

    private static long WorkingSet(int pid) { try { using var p = Process.GetProcessById(pid); return p.WorkingSet64; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return 0; } }
    private static DateTimeOffset? ProcessStartTime(int pid) { try { using var p = Process.GetProcessById(pid); return p.StartTime; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; } }
    private void OnUi(Action action) { if (_dispatcher.HasThreadAccess) action(); else _dispatcher.TryEnqueue(() => action()); }
}
