using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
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

public enum NoticeKind { Success, Warning, Error }

public sealed class AppState : ObservableObject
{
    public const string HomeVariable = "KURATAKO_HOME";
    /// <summary>Development only: the HKCU key to keep user variables in instead of <c>Environment</c>, so trying the
    /// default PHP / Node.js versions leaves the real PATH alone.</summary>
    public const string EnvironmentKeyVariable = "KURATAKO_ENVIRONMENT_KEY";

    private readonly DispatcherQueue _dispatcher;
    private readonly string _settingsFile;
    private readonly DispatcherQueueTimer _monitor;
    private HashSet<string> _installedScoopPackages = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _unfinishedScoopPackages = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _removableScoopPackages = new(StringComparer.OrdinalIgnoreCase);
    private Task _jobTask = Task.CompletedTask;
    private bool _rescanAgain;
    private bool _listingPrograms;
    private readonly Dictionary<RuntimeType, (DateTimeOffset At, IReadOnlyList<RuntimeRelease> Releases)> _releases = [];

    /// <summary>For the official PHP and Node.js sites; it identifies only the app and its version.</summary>
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly TimeSpan ReleasesLifetime = TimeSpan.FromMinutes(15);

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
        var environmentKey = Environment.GetEnvironmentVariable(EnvironmentKeyVariable);
        RuntimeDefaults = new RuntimeDefaults(Paths,
            new RegistryUserEnvironment(string.IsNullOrWhiteSpace(environmentKey) ? RegistryUserEnvironment.UserKey : environmentKey.Trim()),
            new WindowsJunctions());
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
    public RuntimeDefaults RuntimeDefaults { get; }
    public IRunningPrograms Programs { get; } = new WindowsRunningPrograms();
    /// <summary>The PHP and Node.js programs running (php.exe, node.exe, wherever they are), as <see cref="RefreshRuntimeProgramsAsync"/> last found them.</summary>
    public IReadOnlyList<RunningProgram> RuntimePrograms { get; private set => Set(ref field, value); } = [];
    public InstanceProcessManager Processes { get; }
    public BatchObservableCollection<InstanceViewModel> Instances { get; } = [];
    public BatchObservableCollection<InstalledBinary> Binaries { get; } = [];
    public BatchObservableCollection<InstalledRuntime> Runtimes { get; } = [];
    public IReadOnlyList<string> ScoopRoots { get; private set; } = [];

    public AppSettings Settings { get; private set => Set(ref field, value); } = null!;
    public bool IsScanning { get; private set => Set(ref field, value); }
    public bool HasScannedBinaries { get; private set => Set(ref field, value); }
    public InstallJob? Job { get; private set => Set(ref field, value); }
    /// <summary>The Version Center shows PHP and Node.js rather than the databases; kept while the app runs.</summary>
    public bool VersionCenterShowsRuntimes { get; set; }
    /// <summary>
    /// No vcruntime140.dll in the system folder: PHP for Windows needs the Visual C++ Redistributable, whose
    /// installer requires administrator rights, so KuraTako can only point to it.
    /// </summary>
    public bool IsVcRuntimeMissing { get; private set => Set(ref field, value); }
    /// <summary>Which PHP and Node.js new terminals use, read from PATH (<see cref="RefreshDefaultsAsync"/>).</summary>
    public IReadOnlyDictionary<RuntimeType, RuntimeDefaultStatus> DefaultStatuses { get; private set => Set(ref field, value); } =
        new Dictionary<RuntimeType, RuntimeDefaultStatus>();
    public bool IsChangingDefault { get; private set => Set(ref field, value); }

    public RuntimeDefaultStatus? DefaultStatus(RuntimeType runtime) => DefaultStatuses.GetValueOrDefault(runtime);

    /// <summary>The version KuraTako's default points to, when it is one of the versions found.</summary>
    public InstalledRuntime? DefaultRuntime(RuntimeType runtime) => DefaultStatus(runtime) is { IsManaged: true, TargetMissing: false, Target: { } target }
        ? RuntimeDefaults.Find(Runtimes.Where(r => r.Runtime == runtime), Path.Combine(target, runtime.Metadata().Executable))
        : null;

    public int RunningCount => Instances.Count(i => i.Status == InstanceStatus.Running);
    public bool AnyActive => Instances.Any(i => i.Status is not (InstanceStatus.Stopped or InstanceStatus.Error));
    public bool IsJobRunning => Job is { IsRunning: true };
    public string ScoopInstallRoot => ScoopCli.UserRoot();
    public bool IsScoopInstalled => ScoopCli.IsInstalled(ScoopInstallRoot);
    public bool IsScoopPackageInstalled(ScoopPackage package) => _installedScoopPackages.Contains(package.Name);
    /// <summary>A failed install of the package is left in the user's Scoop (<see cref="ScoopCli.IsUnfinished"/>).</summary>
    public bool IsScoopPackageUnfinished(ScoopPackage package) => _unfinishedScoopPackages.Contains(package.Name);

    public event Action<string, NoticeKind>? Notified;
    public event Action<InstallJob>? JobFinished;
    public void Notify(string message, bool isError = false) => Notified?.Invoke(message, isError ? NoticeKind.Error : NoticeKind.Success);
    /// <summary>Something worked, but not entirely as asked.</summary>
    public void Warn(string message) => Notified?.Invoke(message, NoticeKind.Warning);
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
        RemovalFor(binary) is { } removal ? RemoveAsync(removal, $"{binary.Engine.DisplayName()} {binary.Version}", null) : Task.CompletedTask;

    /// <summary>Removes a PHP or Node.js version as <see cref="RemovalFor(InstalledRuntime)"/> describes; the caller has confirmed.</summary>
    public Task RemoveRuntimeAsync(InstalledRuntime runtime) =>
        RemovalFor(runtime) is { } removal ? RemoveAsync(removal, runtime.DisplayName, runtime.Runtime) : Task.CompletedTask;

    /// <summary>Opens a terminal whose PATH (and, for PHP, ini folders) use <paramref name="runtime"/>; nothing global changes.</summary>
    public void OpenRuntimeTerminal(InstalledRuntime runtime, string? workingDirectory = null)
    {
        var folder = workingDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        try { Shell.OpenPowerShell(RuntimeTerminal.Script(runtime, folder), RuntimeTerminal.WindowTitle(runtime)); }
        catch (InvalidOperationException e) { Notify(e.Message, isError: true); }
    }

    /// <summary>
    /// Where a database client is: the path the user chose, the usual install folders (also Scoop's and Laragon's), then
    /// what Windows' uninstall entries say. Looked up each time, so one installed meanwhile is found.
    /// </summary>
    public string? FindDatabaseClient(DatabaseClient client)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] installRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Path.Combine(local, "Programs"), local,
            // Laragon bundles HeidiSQL in bin\heidisql.
            @"C:\laragon\bin",
        ];
        // The uninstall entries only when the usual folders don't have it: reading them all takes a moment.
        return DatabaseClients.Find(Settings.DatabaseClientPaths.GetValueOrDefault(client.Id),
                   DatabaseClients.Candidates(client, installRoots.Where(r => r.Length > 0), BinaryScanner.DefaultScoopRoots()))
               ?? DatabaseClients.Find(null, InstalledPrograms.Locations(client.Executable, client.Name));
    }

    /// <summary>Remembers where the user says a client is, for when KuraTako doesn't find it.</summary>
    public void SetDatabaseClientPath(DatabaseClient client, string path) =>
        SaveSettings(Settings with { DatabaseClientPaths = new Dictionary<string, string>(Settings.DatabaseClientPaths, StringComparer.OrdinalIgnoreCase) { [client.Id] = path } });

    /// <summary>Opens <paramref name="vm"/> in a database client, which becomes the one the button offers first.</summary>
    public void OpenInDatabaseClient(InstanceViewModel vm, DatabaseClient client, string executable)
    {
        var command = DatabaseClients.Command(client, executable, vm.Instance);
        try { Shell.StartDatabaseClient(command); }
        catch (System.ComponentModel.Win32Exception e)
        {
            Notify($"無法啟動 {client.Name}（{executable}）：{e.Message}", isError: true);
            return;
        }
        if (!string.Equals(Settings.PreferredDbClient, client.Id, StringComparison.OrdinalIgnoreCase)) SaveSettings(Settings with { PreferredDbClient = client.Id });
        if (command.PasswordLeftOut) Warn($"已以 {client.Name} 開啟「{vm.Name}」。密碼含有無法經由命令列傳遞的字元（例如空白或引號），請在 {client.Name} 中輸入。");
    }

    /// <summary>Which bundled extensions <paramref name="php"/> loads; null, after a notice, when that can't be read.</summary>
    public async Task<PhpExtensionSettings?> ReadPhpExtensionsAsync(InstalledRuntime php)
    {
        try { return await Task.Run(() => PhpExtensions.Read(php.RootDirectory)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Notify($"無法讀取 {php.DisplayName} 的設定：{e.Message}", isError: true);
            return null;
        }
    }

    public async Task SavePhpExtensionsAsync(InstalledRuntime php, PhpExtensionSettings settings, IReadOnlySet<string> chosen)
    {
        try
        {
            await Task.Run(() => PhpExtensions.Save(settings, chosen));
            Notify($"已更新 {php.DisplayName} 的擴充，之後執行的 php 指令就會套用。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Notify($"無法寫入 {settings.ConfigFile}：{e.Message}", isError: true);
        }
        await RecheckPhpExtensionsAsync();
    }

    /// <summary>Removes the package from the user's Scoop (<see cref="RemovalFor(ScoopPackage)"/>); the caller has confirmed.</summary>
    public Task RemoveScoopPackageAsync(ScoopPackage package) =>
        RemovalFor(package) is { } removal ? RemoveAsync(removal, package.DisplayName, package.Runtime) : Task.CompletedTask;

    /// <summary>
    /// Lists the running PHP and Node.js programs again (<see cref="RuntimePrograms"/>); the property changes only when
    /// the list does. Only those run from a version KuraTako lists, from Scoop (also a package half removed, which is no
    /// longer listed) or from KuraTako's folders: other software bundles node.exe too (Adobe Creative Cloud does),
    /// and ending its copy from here would be a mistake.
    /// </summary>
    public async Task RefreshRuntimeProgramsAsync()
    {
        if (_listingPrograms) return;
        _listingPrograms = true;
        try
        {
            List<string> folders = [.. Runtimes.Select(r => r.RootDirectory), .. ScoopRoots, ScoopInstallRoot, Paths.BaseDirectory];
            var programs = await Task.Run(() =>
            {
                var inside = RunningPrograms.Inside([.. folders, .. folders.Select(Programs.RealPath)]);
                return ListPrograms(path => RunningPrograms.RuntimeOf(path) is not null && inside(path));
            });
            if (!RunningPrograms.SameAs(programs, RuntimePrograms)) RuntimePrograms = programs;
        }
        finally { _listingPrograms = false; }
    }

    /// <summary>
    /// The programs running from <paramref name="directory"/> (its executable, or a DLL beside it, is held open), which
    /// stop it from being deleted. Matched by where the executables really are, so also those started through a link.
    /// </summary>
    public Task<IReadOnlyList<RunningProgram>> ProgramsUsingAsync(string directory) =>
        Task.Run(() => ListPrograms(RunningPrograms.Inside([directory, Programs.RealPath(directory)])));

    private IReadOnlyList<RunningProgram> ListPrograms(Func<string, bool> include)
    {
        try { return Programs.List(include); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return []; }
    }

    /// <summary>Ends <paramref name="programs"/> (the user chose to); true when all are gone. Those left are named in a notice.</summary>
    public async Task<bool> EndProgramsAsync(IReadOnlyList<RunningProgram> programs)
    {
        var left = await Task.Run(() => Programs.End(programs, TimeSpan.FromSeconds(10)));
        await RefreshRuntimeProgramsAsync();
        if (left.Count == 0) return true;
        Notify($"無法結束 {string.Join("、", left.Select(p => p.Describe()))}，可能是以系統管理員身分執行。請在工作管理員結束它們後再試一次。", isError: true);
        return false;
    }

    /// <summary>What removing the user's Scoop affects, for the confirmation (<see cref="PlanScoopRemovalAsync"/>).</summary>
    public sealed record ScoopRemovalPlan(string Root, IReadOnlyList<string> Apps, IReadOnlyList<InstanceViewModel> Instances,
        IReadOnlyList<RuntimeType> Defaults, IReadOnlyList<RunningProgram> Programs);

    public async Task<ScoopRemovalPlan> PlanScoopRemovalAsync()
    {
        var root = ScoopInstallRoot;
        var instances = Instances.Where(i => PathSafety.IsWithin(i.Instance.ServerBinaryPath, root) || PathSafety.IsWithin(i.Instance.BinaryRootPath, root)).ToList();
        var (apps, defaults) = await Task.Run(() => (ScoopCli.Apps(root), RuntimeDefaults.LinkedInto(root)));
        return new ScoopRemovalPlan(root, apps, instances, defaults, await ProgramsUsingAsync(root));
    }

    /// <summary>
    /// Removes the user's Scoop and everything it installed (<see cref="ScoopCli.UninstallScoop"/>); the caller has
    /// confirmed <paramref name="plan"/>. Ends the programs running from it first, and drops the defaults that point
    /// into it, which would otherwise leave new terminals with a PHP or Node.js that no longer exists.
    /// </summary>
    public async Task RemoveScoopAsync(ScoopRemovalPlan plan, bool purge)
    {
        if (IsJobRunning) { Notify("另一項安裝或移除作業正在進行，請等它完成後再試。", isError: true); return; }
        if (plan.Instances.Count > 0)
        {
            Notify($"仍有實例使用 Scoop 安裝的資料庫（{string.Join("、", plan.Instances.Select(i => i.Name))}），請先刪除這些實例。", isError: true);
            return;
        }
        if (plan.Programs.Count > 0 && !await EndProgramsAsync(plan.Programs)) return;
        if (await ProgramsUsingAsync(plan.Root) is { Count: > 0 } started)
        {
            Notify($"又有程式從 Scoop 執行：{string.Join("、", started.Select(p => p.Describe()))}。請再按一次「移除 Scoop」。", isError: true);
            return;
        }
        foreach (var runtime in plan.Defaults)
        {
            try { await Task.Run(() => RuntimeDefaults.Clear(runtime)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Notify($"無法取消預設的 {runtime.DisplayName()}：{e.Message}", isError: true);
                return;
            }
        }
        if (plan.Defaults.Count > 0) await RefreshDefaultsAsync();
        var root = plan.Root;
        await StartScoopJob(new InstallJob("Scoop", "移除"),
            [(ScoopCli.UninstallScoop(root, purge, ScoopCli.PowerShellPath()), () => !Directory.Exists(Path.Combine(root, "apps")))],
            "已移除 Scoop 與它安裝的套件。", afterSteps: job => AfterScoopRemoved(root, job));
    }

    /// <summary>
    /// Scoop's uninstaller leaves some of its PATH entries behind (it looks for them in the wrong place). And KuraTako
    /// stops offering to install Scoop at startup, as the user has just removed it. Runs on the thread pool.
    /// </summary>
    private string? AfterScoopRemoved(string root, InstallJob job)
    {
        try { RuntimeDefaults.RemoveVariablesInside(root); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            OnUi(() => job.Append($"{ScoopCli.StepPrefix}無法從 PATH 移除 Scoop 的資料夾：{e.Message}"));
        }
        OnUi(() =>
        {
            if (Settings.PromptInstallScoop) SaveSettings(Settings with { PromptInstallScoop = false });
            _ = RefreshDefaultsAsync();
        });
        return "已移除 Scoop 與它安裝的套件。之後啟動時不會再詢問是否安裝 Scoop；需要時可在版本中心重新安裝。";
    }

    /// <summary>The runtime whose default version lives in what <paramref name="removal"/> deletes: removing it would leave new terminals without one.</summary>
    public RuntimeType? DefaultUsing(BinaryRemoval removal) =>
        Enum.GetValues<RuntimeType>().Where(r => RuntimeDefaults.IsWithin(DefaultStatus(r), removal.Directory)).Select(r => (RuntimeType?)r).FirstOrDefault();

    /// <param name="runtime">The PHP or Node.js a Scoop package holds: Scoop changes the user's variables when it removes one.</param>
    private async Task RemoveAsync(BinaryRemoval removal, string label, RuntimeType? runtime)
    {
        if (InstancesUsing(removal) is { Count: > 0 } users)
        {
            Notify($"仍有實例使用 {label}（{string.Join("、", users.Select(u => u.Name))}），請先刪除這些實例。", isError: true);
            return;
        }
        if (DefaultUsing(removal) is { } inUse)
        {
            Notify($"{label} 是目前預設的 {inUse.DisplayName()} 版本，請先把其他版本設為預設，或取消預設。", isError: true);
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
                await StartScoopJob(new InstallJob(package, "移除"),
                    [(ScoopCli.UninstallPackage(root, package, ScoopCli.PowerShellPath()), () => !Directory.Exists(removal.Directory))],
                    $"已從 Scoop 移除 {package}。", runtime);
                break;
        }
    }

    public int ReferenceCount(InstalledBinary binary) => Instances.Count(i =>
        i.Engine == binary.Engine &&
        (string.Equals(i.Instance.ServerBinaryPath, binary.ServerBinaryPath, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(i.Instance.BinaryRootPath, binary.RootDirectory, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Lists the versions again. Asked while a scan runs, that scan goes once more when it ends, so a version a
    /// job has just installed is never missed.</summary>
    public async Task RescanBinariesAsync()
    {
        if (IsScanning) { _rescanAgain = true; return; }
        IsScanning = true;
        try
        {
            do { _rescanAgain = false; await ScanAsync(); } while (_rescanAgain);
        }
        finally { IsScanning = false; HasScannedBinaries = true; }
    }

    private async Task ScanAsync()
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
        PhpMissingExtensions = await Task.Run(() => CheckPhpExtensions(runtimes));
        OnPropertyChanged(nameof(ScoopRoots));
        await RefreshDefaultsAsync();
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
        return StartScoopJob(new InstallJob("Scoop", "安裝"), [(ScoopCli.InstallScoop(root, ScoopCli.PowerShellPath()), () => ScoopCli.IsInstalled(root))],
            "現在可以在版本中心一鍵安裝各個資料庫版本。");
    }

    public Task InstallScoopPackageAsync(ScoopPackage package)
    {
        var root = ScoopInstallRoot;
        var ps = ScoopCli.PowerShellPath();
        List<(CommandSpec, Func<bool>)> steps = [];
        if (!IsScoopInstalled) steps.Add((ScoopCli.InstallScoop(root, ps), () => ScoopCli.IsInstalled(root)));
        steps.Add((ScoopCli.InstallPackage(root, package, ps), () => ScoopCli.IsInstalled(root, package)));
        return StartScoopJob(new InstallJob(package.DisplayName, "安裝"), steps,
            package.Name == "mongosh" ? "MongoDB 實例的「開啟 CLI」現在可以使用了。"
            : package.Runtime is not null ? $"已加入 {package.Product.DisplayName} 的版本清單，可以用這個版本開啟終端機或設為預設了。"
            : $"已加入 {package.Product.DisplayName} 的版本清單，可以建立實例了。", package.Runtime,
            package.Runtime == RuntimeType.Php ? job => EnableExtensionsForScoopPhp(root, package.Name, job) : null,
            package.Engine is not null || package.Runtime is not null ? () => ListsScoopApp(root, package.Name) : null);
    }

    /// <summary>
    /// Scoop's PHP comes with php.ini-production as its php.ini, which enables no extension, so Composer and Laravel stop
    /// at once. A fresh install gets <see cref="PhpExtensions.Recommended"/>, as a download from the official site does.
    /// Runs on the thread pool.
    /// </summary>
    private string? EnableExtensionsForScoopPhp(string scoopRoot, string package, InstallJob job)
    {
        try
        {
            var enabled = PhpExtensions.EnableRecommendedForNewInstall(Path.Combine(scoopRoot, "apps", package, "current"));
            if (enabled.Count == 0) return null;
            OnUi(() => job.Append($"{ScoopCli.StepPrefix}啟用擴充：{string.Join("、", enabled)}"));
            return "已加入 PHP 的版本清單，並啟用了連線資料庫、Composer 與 Laravel 需要的擴充，可在「PHP 擴充」變更。";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            OnUi(() => job.Append($"{ScoopCli.StepPrefix}無法啟用擴充：{e.Message}"));
            return "已加入 PHP 的版本清單，但無法啟用擴充，請在「PHP 擴充」勾選。";
        }
    }

    /// <summary>PHP versions without what Composer and Laravel need (<see cref="PhpExtensions.MissingEssentials"/>), by folder.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> PhpMissingExtensions { get; private set => Set(ref field, value); } =
        new Dictionary<string, IReadOnlyList<string>>();

    private static Dictionary<string, IReadOnlyList<string>> CheckPhpExtensions(IEnumerable<InstalledRuntime> runtimes)
    {
        var missing = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var php in runtimes.Where(r => r.Runtime == RuntimeType.Php))
        {
            try { if (PhpExtensions.MissingEssentials(PhpExtensions.Read(php.RootDirectory)) is { Count: > 0 } names) missing[php.RootDirectory] = names; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return missing;
    }

    private async Task RecheckPhpExtensionsAsync()
    {
        var runtimes = Runtimes.ToList();
        PhpMissingExtensions = await Task.Run(() => CheckPhpExtensions(runtimes));
    }

    /// <summary>Adds <see cref="PhpExtensions.Recommended"/> to what <paramref name="php"/> loads, keeping what was chosen.</summary>
    public async Task EnableRecommendedPhpExtensionsAsync(InstalledRuntime php)
    {
        try
        {
            var enabled = await Task.Run(() => PhpExtensions.EnableRecommended(PhpExtensions.Read(php.RootDirectory)));
            Notify(enabled.Count == 0 ? $"{php.DisplayName} 已啟用建議的擴充。" : $"已為 {php.DisplayName} 啟用 {string.Join("、", enabled)}，之後執行的 php 指令就會套用。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Notify($"無法變更 {php.DisplayName} 的擴充：{e.Message}", isError: true);
        }
        await RecheckPhpExtensionsAsync();
    }

    public Task CancelJobAsync() { Job?.Cancel(); return _jobTask; }

    /// <param name="runtime">The PHP or Node.js the job installs or removes. Scoop then puts its own folders first on the
    /// user PATH (and, for PHP, its own PHP_INI_SCAN_DIR), so a default version KuraTako manages is put back afterwards.</param>
    /// <param name="afterSteps">Runs once every step succeeded; what it returns, when anything, replaces <paramref name="succeeded"/>.</param>
    private Task StartScoopJob(InstallJob job, IReadOnlyList<(CommandSpec Command, Func<bool> Done)> steps, string succeeded, RuntimeType? runtime = null,
        Func<InstallJob, string?>? afterSteps = null, Func<bool>? listed = null)
    {
        if (!TryStartJob(job)) return _jobTask;
        if (!Settings.AutoScanScoop) SaveSettings(Settings with { AutoScanScoop = true });
        return _jobTask = RunScoopJobAsync(job, steps, succeeded, runtime, afterSteps, listed);
    }

    private bool TryStartJob(InstallJob job)
    {
        if (IsJobRunning) { Notify("另一項安裝或移除作業正在進行，請等它完成後再試。", isError: true); return false; }
        Job = job;
        OnPropertyChanged(nameof(IsJobRunning));
        return true;
    }

    /// <summary>The versions on the official site (<see cref="RuntimeReleases"/>), read again after a while.</summary>
    /// <exception cref="HttpRequestException">The site could not be reached.</exception>
    /// <exception cref="TaskCanceledException">It took too long.</exception>
    /// <exception cref="System.Text.Json.JsonException">The list is not what KuraTako expects.</exception>
    public async Task<IReadOnlyList<RuntimeRelease>> LoadReleasesAsync(RuntimeType runtime)
    {
        if (_releases.TryGetValue(runtime, out var cached) && DateTimeOffset.UtcNow - cached.At < ReleasesLifetime) return cached.Releases;
        var releases = await Task.Run(async () =>
            RuntimeReleases.Parse(runtime, await Http.GetStringAsync(RuntimeReleases.Index(runtime)), RuntimeInformation.OSArchitecture));
        _releases[runtime] = (DateTimeOffset.UtcNow, releases);
        return releases;
    }

    /// <summary>Where downloaded versions go: <c>bin\php</c>, <c>bin\node</c>.</summary>
    public string DownloadFolder(RuntimeType runtime) => Path.Combine(Paths.BinDirectory, runtime.Metadata().Id);

    public bool IsDownloaded(RuntimeRelease release) => Directory.Exists(Paths.ManagedRuntimeDirectory(release.Runtime, release.FolderName));

    /// <summary>Downloads an official build into KuraTako's folders; a PHP gets <see cref="PhpExtensions.Recommended"/> turned on.</summary>
    public Task DownloadRuntimeAsync(RuntimeRelease release) =>
        TryStartJob(new InstallJob(release.DisplayName, "下載")) ? _jobTask = RunDownloadAsync(Job!, release) : _jobTask;

    private async Task RunDownloadAsync(InstallJob job, RuntimeRelease release)
    {
        var installer = new RuntimeInstaller(Paths, Http);
        // Reports on the UI thread: Progress posts to the context it was made on.
        var progress = new Progress<RuntimeDownloadProgress>(p => job.Report(DescribeProgress(p), Percent(p)));
        var extensions = release.Runtime == RuntimeType.Php ? PhpExtensions.Recommended : null;
        try
        {
            await Task.Run(() => installer.InstallAsync(release, progress, line => OnUi(() => job.Append(line)), extensions, job.CancellationToken));
            job.Finish(InstallJobState.Succeeded, release.Runtime == RuntimeType.Php
                ? "已加入 PHP 的版本清單，並啟用了連線資料庫與 Composer 需要的擴充，可在「PHP 擴充」變更。"
                : "已加入 Node.js 的版本清單，可以用這個版本開啟終端機或設為預設了。");
        }
        catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested)
        {
            job.Finish(InstallJobState.Canceled, "已取消下載，下載到一半的檔案已刪除。");
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            job.Finish(InstallJobState.Failed, e switch
            {
                HttpRequestException { StatusCode: { } code } => $"官方網站回應 {(int)code}（{code}），請稍後再試。",
                HttpRequestException => $"無法連線到官方網站：{e.Message}",
                // HttpClient's own timeout.
                OperationCanceledException => "連線逾時，請檢查網路後再試一次。",
                // InvalidDataException is an IOException: KuraTako's own message says what was wrong with the download.
                InvalidDataException or TimeoutException or InvalidOperationException => e.Message,
                _ => $"無法寫入檔案：{e.Message}",
            });
        }
        finally
        {
            OnPropertyChanged(nameof(IsJobRunning));
            var target = Paths.ManagedRuntimeDirectory(release.Runtime, release.FolderName);
            await RescanAfterJobAsync(job, () => Runtimes.Any(r => string.Equals(r.RootDirectory, target, StringComparison.OrdinalIgnoreCase)));
            JobFinished?.Invoke(job);
        }
    }

    private static string DescribeProgress(RuntimeDownloadProgress p) => p.Stage switch
    {
        RuntimeDownloadStage.Checksum => "讀取官方公布的 SHA-256…",
        RuntimeDownloadStage.Downloading when p.Total is { } total and > 0 => $"已下載 {Megabytes(p.Received)} / {Megabytes(total)}（{p.Received * 100 / total}%）",
        RuntimeDownloadStage.Downloading => $"已下載 {Megabytes(p.Received)}",
        RuntimeDownloadStage.Verifying => "確認 SHA-256…",
        RuntimeDownloadStage.Extracting when p.Total is { } total and > 0 => $"解壓縮 {Megabytes(p.Received)} / {Megabytes(total)}（{p.Received * 100 / total}%）",
        RuntimeDownloadStage.Extracting => "解壓縮…",
        _ => "設定並移到版本資料夾…防毒軟體掃描新檔案時會稍久",
    };

    private static double? Percent(RuntimeDownloadProgress p) =>
        p.Stage is RuntimeDownloadStage.Downloading or RuntimeDownloadStage.Extracting && p.Total is { } total and > 0 ? p.Received * 100.0 / total : null;

    private static string Megabytes(long bytes) => $"{bytes / 1024.0 / 1024.0:0.0} MB";

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var version = typeof(AppState).Assembly.GetName().Version ?? new Version(0, 0, 0);
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KuraTako", version.ToString(3)));
        return http;
    }

    private async Task RunScoopJobAsync(InstallJob job, IReadOnlyList<(CommandSpec Command, Func<bool> Done)> steps, string succeeded, RuntimeType? runtime,
        Func<InstallJob, string?>? afterSteps, Func<bool>? listed)
    {
        try
        {
            foreach (var (cmd, done) in steps)
            {
                for (var retries = 0; ; retries++)
                {
                    var res = await Task.Run(() => ProcessRunner.RunAsync(cmd, ScoopCli.Timeout, job.CancellationToken, line => OnUi(() => job.Append(line))));
                    if (res.TimedOut) { job.Finish(InstallJobState.Failed, $"{job.Verb}逾時（超過 {ScoopCli.Timeout.TotalMinutes:0} 分鐘），請檢查網路後再試一次。"); return; }
                    if (res.Succeeded && done()) break;
                    // A shim failure right after extracting: the antivirus is usually still scanning the new files.
                    if (ScoopCli.RetryDelay(res.Output, retries) is not { } delay) { job.Finish(InstallJobState.Failed, ScoopCli.DescribeFailure(res.Output)); return; }
                    job.Append($"{ScoopCli.StepPrefix}剛解壓縮的檔案暫時無法讀取，通常是防毒軟體還在掃描新檔案。{delay.TotalSeconds:0} 秒後自動重試（第 {retries + 1} 次，最多 {ScoopCli.ShimRetryDelays.Count} 次）…");
                    await Task.Delay(delay, job.CancellationToken);
                }
            }
            if (afterSteps is not null && await Task.Run(() => afterSteps(job)) is { } message) succeeded = message;
            job.Finish(InstallJobState.Succeeded, succeeded);
        }
        catch (OperationCanceledException) { job.Finish(InstallJobState.Canceled, $"已取消{job.Verb}。下次{job.Verb}時，Scoop 會自動處理未完成的部分。"); }
        catch (System.ComponentModel.Win32Exception e) { job.Finish(InstallJobState.Failed, $"無法啟動 Windows PowerShell：{e.Message}"); }
        finally
        {
            OnPropertyChanged(nameof(IsJobRunning));
            OnPropertyChanged(nameof(IsScoopInstalled));
            // Even after a failure or a cancel: Scoop may have changed the variables before it stopped.
            if (runtime is { } changed) await RepairDefaultAfterScoopAsync(changed);
            await RescanAfterJobAsync(job, listed);
            foreach (var vm in Instances) vm.RefreshCli();
            JobFinished?.Invoke(job);
        }
    }

    private static readonly TimeSpan[] RescanDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    /// <summary>
    /// Lists the versions again once a job ends. Right after an install the new version can still be missing, while
    /// antivirus software scans the new files and holds them; so after a success that <paramref name="listed"/> doesn't
    /// see yet, it scans again a few times rather than leave the user to restart KuraTako.
    /// </summary>
    private async Task RescanAfterJobAsync(InstallJob job, Func<bool>? listed)
    {
        await RescanBinariesAsync();
        if (job.State != InstallJobState.Succeeded || listed is null) return;
        foreach (var delay in RescanDelays)
        {
            if (listed()) return;
            job.Append($"{ScoopCli.StepPrefix}版本清單中還沒有 {job.Subject}，通常是防毒軟體還在掃描新檔案。{delay.TotalSeconds:0} 秒後重新掃描…");
            await Task.Delay(delay);
            await RescanBinariesAsync();
        }
        if (!listed()) Warn($"已{job.Verb} {job.Subject}，但版本清單中還沒有它。防毒軟體掃描完新檔案後，請按「重新掃描」。");
    }

    /// <summary>Whether the versions listed include one from <paramref name="app"/> in the Scoop at <paramref name="scoopRoot"/>.</summary>
    private bool ListsScoopApp(string scoopRoot, string app)
    {
        var folder = Path.Combine(scoopRoot, "apps", app) + Path.DirectorySeparatorChar;
        return Binaries.Any(b => b.RootDirectory.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) ||
               Runtimes.Any(r => r.RootDirectory.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Rereads which PHP and Node.js new terminals use: other programs (Scoop, installers) change PATH too.</summary>
    public async Task RefreshDefaultsAsync()
    {
        try { DefaultStatuses = await Task.Run(() => Enum.GetValues<RuntimeType>().ToDictionary(r => r, RuntimeDefaults.Status)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            DefaultStatuses = new Dictionary<RuntimeType, RuntimeDefaultStatus>();
            Notify($"無法讀取環境變數：{e.Message}", isError: true);
        }
    }

    /// <summary>Makes <paramref name="runtime"/> the version new terminals use; the caller has confirmed the first time.</summary>
    public Task SetDefaultRuntimeAsync(InstalledRuntime runtime) =>
        ChangeDefaultAsync(() => RuntimeDefaults.SetDefault(runtime), $"預設的 {runtime.Runtime.DisplayName()} 已改為 {runtime.Version}。");

    /// <summary>Stops managing the default version: KuraTako's folder leaves the user PATH.</summary>
    public Task ClearDefaultRuntimeAsync(RuntimeType runtime) =>
        ChangeDefaultAsync(() => RuntimeDefaults.Clear(runtime), $"已取消預設的 {runtime.DisplayName()}，新開的終端機會使用 PATH 中的其他版本（如果有）。");

    /// <summary>Puts back what other programs changed (<see cref="RuntimeDefaultStatus.NeedsRepair"/>).</summary>
    public Task RepairDefaultRuntimeAsync(RuntimeType runtime) =>
        ChangeDefaultAsync(() => RuntimeDefaults.Repair(runtime), $"已恢復預設的 {runtime.DisplayName()} 版本。");

    private async Task ChangeDefaultAsync(Action change, string succeeded)
    {
        if (IsChangingDefault) return;
        IsChangingDefault = true;
        try
        {
            await Task.Run(change);
            Notify(succeeded);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
        {
            Notify($"無法變更預設版本：{e.Message}", isError: true);
        }
        finally
        {
            await RefreshDefaultsAsync();
            IsChangingDefault = false;
        }
    }

    private async Task RepairDefaultAfterScoopAsync(RuntimeType runtime)
    {
        try
        {
            if (await Task.Run(() => RuntimeDefaults.Repair(runtime)))
                Notify($"Scoop 變更了環境變數，已恢復預設的 {runtime.DisplayName()} 版本。");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Notify($"無法恢復預設的 {runtime.DisplayName()} 版本：{e.Message}", isError: true);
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
