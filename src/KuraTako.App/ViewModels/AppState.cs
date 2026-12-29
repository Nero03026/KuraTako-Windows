using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security;
using KuraTako.App.Platform;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Runtimes;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace KuraTako.App.ViewModels;

public enum NoticeKind { Success, Warning, Error }
public enum InstallJobState { Running, Succeeded, Failed, Canceled }

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected void NotifyMany(params ReadOnlySpan<string> names) { foreach (var n in names) OnPropertyChanged(n); }
    protected bool Set<T>(ref T slot, T value, [CallerMemberName] string? name = null) { if (EqualityComparer<T>.Default.Equals(slot, value)) return false; slot = value; OnPropertyChanged(name); return true; }
}

public sealed class BatchObservableCollection<T> : ObservableCollection<T>
{
    public void ReplaceAll(IEnumerable<T> items) { Items.Clear(); foreach (var item in items) Items.Add(item); OnPropertyChanged(new(nameof(Count))); OnPropertyChanged(new("Item[]")); OnCollectionChanged(new(NotifyCollectionChangedAction.Reset)); }
}

public sealed class LogLine(string text) { public string Text { get; } = text; public override string ToString() => Text; }

public static class AppBrushes
{
    private static readonly Dictionary<string, SolidColorBrush> Cache = [];
    public static SolidColorBrush FromHex(string hex) => Cache.TryGetValue(hex, out var b) ? b : Cache[hex] = uint.Parse(hex.TrimStart('#'), NumberStyles.HexNumber, CultureInfo.InvariantCulture) is var v ? new(Color.FromArgb(0xFF, (byte)(v >> 16), (byte)(v >> 8), (byte)v)) : null!;
    public static SolidColorBrush Accent(DatabaseEngineType e) => FromHex(e.Metadata().AccentColorHex);
    public static SolidColorBrush Accent(RuntimeType r) => FromHex(r.Metadata().AccentColorHex);
    public static SolidColorBrush Status(InstanceStatus s) => FromHex(s switch { InstanceStatus.Running => "#34C759", InstanceStatus.Starting or InstanceStatus.Stopping => "#FF9F0A", InstanceStatus.Error => "#FF3B30", _ => "#8E8E93" });
}

public sealed class InstallJob(string subject, string verb) : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();
    public string Subject { get; } = subject; public string Verb { get; } = verb;
    public ObservableCollection<LogLine> Output { get; } = [];
    public bool IsRunning => State == InstallJobState.Running;
    public bool IsDismissed { get; private set; }
    public CancellationToken CancellationToken => _cts.Token;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;
    public TimeSpan? Duration { get; private set; }
    public TimeSpan Elapsed => Duration ?? DateTimeOffset.Now - StartedAt;
    public string Status { get; private set => Set(ref field, value); } = "準備中…";
    public double? Percent { get; private set => Set(ref field, value); }
    public InstallJobState State { get; private set { if (Set(ref field, value)) NotifyMany(nameof(IsRunning), nameof(Title)); } } = InstallJobState.Running;
    public string Title => State switch { InstallJobState.Running => $"正在{Verb} {Subject}", InstallJobState.Succeeded => $"已{Verb} {Subject}", InstallJobState.Failed => $"無法{Verb} {Subject}", _ => $"已取消{Verb} {Subject}" };
    public void Dismiss() => IsDismissed = !IsRunning;
    public void Cancel() { if (IsRunning) _cts.Cancel(); }
    public void Report(string s, double? p) { if (!IsRunning) return; Status = s; Percent = p; }
    public void Finish(InstallJobState s, string msg) { Duration = DateTimeOffset.Now - StartedAt; Status = msg; State = s; }
    public void Append(string line) { if (Output.Count >= 2000) Output.RemoveAt(0); Output.Add(new(line)); if (IsRunning) Status = line.StartsWith(ScoopCli.StepPrefix, StringComparison.Ordinal) ? line[ScoopCli.StepPrefix.Length..] : line; }
}

public sealed class InstanceViewModel : ObservableObject
{
    public InstanceViewModel(DatabaseInstance inst, IEnumerable<string> initialLogs) { Instance = inst; foreach (var l in initialLogs) Logs.Add(new(l)); }
    public DatabaseInstance Instance { get; set { if (Set(ref field, value)) NotifyMany(nameof(Name), nameof(Subtitle), nameof(Details), nameof(ConnectionUrl), nameof(CliCommand), nameof(AutoStart), nameof(LockCustomConfig)); } } = null!;
    public Guid Id => Instance.Id; public DatabaseEngineType Engine => Instance.Engine; public string Name => Instance.Name; public string EngineName => Instance.Engine.DisplayName();
    public string Subtitle => $"{EngineName} {Instance.Version} · :{Instance.Port}";
    public string Details => $"{EngineName} {Instance.Version} · {Instance.BinarySource.BadgeTitle()} · Port {Instance.Port}";
    public SolidColorBrush AccentBrush => AppBrushes.Accent(Instance.Engine);
    public bool AutoStart => Instance.Options.AutoStart; public bool LockCustomConfig => Instance.Options.LockCustomConfig;
    public string ConnectionUrl => EngineDriver.For(Instance.Engine).ConnectionUrl(Instance);
    public string? CliCommand => EngineDriver.For(Instance.Engine).CliCommand(Instance);
    public bool HasCli => CliCommand is not null;
    public void RefreshCli() => NotifyMany(nameof(CliCommand), nameof(HasCli));
    public InstanceStatus Status { get; set { if (Set(ref field, value)) NotifyMany(nameof(StatusLabel), nameof(StatusBrush), nameof(IsActive), nameof(IsBusy), nameof(CanStart), nameof(CanStop), nameof(StartVisibility), nameof(StopVisibility), nameof(BusyVisibility)); } } = InstanceStatus.Stopped;
    public string StatusLabel => Status.Label(); public SolidColorBrush StatusBrush => AppBrushes.Status(Status);
    public bool IsActive => Status.IsActive(); public bool IsBusy => Status is InstanceStatus.Starting or InstanceStatus.Stopping;
    public bool CanStart => Status is InstanceStatus.Stopped or InstanceStatus.Error; public bool CanStop => Status == InstanceStatus.Running;
    public Visibility StartVisibility => CanStart ? Visibility.Visible : Visibility.Collapsed;
    public Visibility StopVisibility => CanStart ? Visibility.Collapsed : Visibility.Visible;
    public Visibility BusyVisibility => IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public int? Pid { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(PidText)); } }
    public string PidText => Pid?.ToString(CultureInfo.InvariantCulture) ?? "—";
    public long MemoryBytes { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(MemoryText)); } }
    public string MemoryText => MemoryBytes > 0 ? Format.Bytes(MemoryBytes) : "—";
    public DateTimeOffset? StartedAt { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(UptimeText)); } }
    public string UptimeText => StartedAt is { } t ? Format.Duration(DateTimeOffset.Now - t) : "—";
    public void Tick() => OnPropertyChanged(nameof(UptimeText));
    public string? LastError { get; set { if (Set(ref field, value)) NotifyMany(nameof(HasError), nameof(ErrorVisibility)); } }
    public bool HasError => !string.IsNullOrEmpty(LastError);
    public Visibility ErrorVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;
    public string? ConnectionTestText { get; set => Set(ref field, value); }
    public bool IsTestingConnection { get; set => Set(ref field, value); }
    public ObservableCollection<LogLine> Logs { get; } = [];
    public void AppendLogs(IEnumerable<string> lines) { foreach (var l in lines) Logs.Add(new(l)); while (Logs.Count > InstanceProcessManager.MaxBufferedLines) Logs.RemoveAt(0); }
    public void MarkStopped() { Status = InstanceStatus.Stopped; Pid = null; MemoryBytes = 0; StartedAt = null; ConnectionTestText = null; }
}

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];
    public static string Bytes(long b) { if (b <= 0) return "0 B"; double v = b; var u = 0; while (v >= 1024 && u < Units.Length - 1) { v /= 1024; u++; } return u == 0 ? $"{b} B" : $"{v:0.#} {Units[u]}"; }
    public static string Duration(TimeSpan s) => s <= TimeSpan.Zero ? "0 分 0 秒" : s.TotalDays >= 1 ? $"{(int)s.TotalDays} 天 {s.Hours} 小時" : s.TotalHours >= 1 ? $"{(int)s.TotalHours} 小時 {s.Minutes} 分" : $"{s.Minutes} 分 {s.Seconds} 秒";
}

public sealed class AppState : ObservableObject
{
    public const string HomeVariable = "KURATAKO_HOME", EnvironmentKeyVariable = "KURATAKO_ENVIRONMENT_KEY";
    private static readonly HttpClient Http = CreateHttpClient();
    private static readonly TimeSpan[] RescanDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)];

    private readonly DispatcherQueue _dispatcher; private readonly string _settingsFile; private readonly DispatcherQueueTimer _monitor;
    private readonly Dictionary<RuntimeType, (DateTimeOffset At, IReadOnlyList<RuntimeRelease> Releases)> _releases = [];
    private HashSet<string> _installedScoop = new(StringComparer.OrdinalIgnoreCase), _unfinishedScoop = new(StringComparer.OrdinalIgnoreCase), _removableScoop = new(StringComparer.OrdinalIgnoreCase);
    private Task _jobTask = Task.CompletedTask; private bool _rescanAgain, _listingPrograms;

    public AppState(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        var home = Environment.GetEnvironmentVariable(HomeVariable);
        _settingsFile = new StoragePaths(home).SettingsFile;
        Settings = InstanceRepository.LoadSettings(_settingsFile);
        Paths = new(string.IsNullOrWhiteSpace(home) ? Settings.CustomDataDirectory : home); Paths.EnsureBaseDirectoriesExist();
        Repository = new(Paths); Scanner = new(Paths);
        var envKey = Environment.GetEnvironmentVariable(EnvironmentKeyVariable);
        RuntimeDefaults = new(Paths, new RegistryUserEnvironment(string.IsNullOrWhiteSpace(envKey) ? RegistryUserEnvironment.UserKey : envKey.Trim()), new WindowsJunctions());
        Processes = new(new WindowsPortOwnerLookup());
        Processes.LogsAppended += (id, lines) => OnUi(() => Find(id)?.AppendLogs(lines));
        Processes.ProcessExitedUnexpectedly += (id, code) => OnUi(() => { if (Find(id) is not { } vm) return; vm.MarkStopped(); if (code != 0) { vm.Status = InstanceStatus.Error; vm.LastError = $"服務行程異常結束（exit code {code}），請查看日誌。"; Notify($"{vm.Name}：{vm.LastError}", true); } OnPropertyChanged(nameof(RunningCount)); });
        _monitor = dispatcher.CreateTimer(); _monitor.Interval = TimeSpan.FromSeconds(3); _monitor.Tick += async (_, _) => await RefreshResourcesAsync();
    }

    public StoragePaths Paths { get; } public InstanceRepository Repository { get; } public BinaryScanner Scanner { get; }
    public RuntimeDefaults RuntimeDefaults { get; } public IRunningPrograms Programs { get; } = new WindowsRunningPrograms(); public InstanceProcessManager Processes { get; }
    public BatchObservableCollection<InstanceViewModel> Instances { get; } = []; public BatchObservableCollection<InstalledBinary> Binaries { get; } = []; public BatchObservableCollection<InstalledRuntime> Runtimes { get; } = [];
    public IReadOnlyList<string> ScoopRoots { get; private set; } = [];
    public IReadOnlyList<RunningProgram> RuntimePrograms { get; private set => Set(ref field, value); } = [];
    public AppSettings Settings { get; private set => Set(ref field, value); } = null!;
    public bool IsScanning { get; private set => Set(ref field, value); } public bool HasScannedBinaries { get; private set => Set(ref field, value); }
    public InstallJob? Job { get; private set => Set(ref field, value); } public bool VersionCenterShowsRuntimes { get; set; }
    public bool IsVcRuntimeMissing { get; private set => Set(ref field, value); }
    public IReadOnlyDictionary<RuntimeType, RuntimeDefaultStatus> DefaultStatuses { get; private set => Set(ref field, value); } = new Dictionary<RuntimeType, RuntimeDefaultStatus>();
    public IReadOnlyDictionary<string, IReadOnlyList<string>> PhpMissingExtensions { get; private set => Set(ref field, value); } = new Dictionary<string, IReadOnlyList<string>>();
    public bool IsChangingDefault { get; private set => Set(ref field, value); }

    public RuntimeDefaultStatus? DefaultStatus(RuntimeType rt) => DefaultStatuses.GetValueOrDefault(rt);
    public InstalledRuntime? DefaultRuntime(RuntimeType rt) => DefaultStatus(rt) is { IsManaged: true, TargetMissing: false, Target: { } t } ? RuntimeDefaults.Find(Runtimes.Where(r => r.Runtime == rt), Path.Combine(t, rt.Metadata().Executable)) : null;
    public int RunningCount => Instances.Count(i => i.Status == InstanceStatus.Running);
    public bool AnyActive => Instances.Any(i => i.Status is not (InstanceStatus.Stopped or InstanceStatus.Error));
    public bool IsJobRunning => Job is { IsRunning: true };
    public string ScoopInstallRoot => ScoopCli.UserRoot();
    public bool IsScoopInstalled => ScoopCli.IsInstalled(ScoopInstallRoot);
    public bool IsScoopPackageInstalled(ScoopPackage p) => _installedScoop.Contains(p.Name);
    public bool IsScoopPackageUnfinished(ScoopPackage p) => _unfinishedScoop.Contains(p.Name);
    public InstanceViewModel? Find(Guid id) => Instances.FirstOrDefault(i => i.Id == id);
    public string DownloadFolder(RuntimeType rt) => Path.Combine(Paths.BinDirectory, rt.Metadata().Id);
    public bool IsDownloaded(RuntimeRelease r) => Directory.Exists(Paths.ManagedRuntimeDirectory(r.Runtime, r.FolderName));
    public event Action<string, NoticeKind>? Notified; public event Action<InstallJob>? JobFinished;
    public void Notify(string msg, bool isError = false) => Notified?.Invoke(msg, isError ? NoticeKind.Error : NoticeKind.Success);
    public void Warn(string msg) => Notified?.Invoke(msg, NoticeKind.Warning);

    public async Task InitializeAsync()
    {
        var loaded = await Task.Run(() => Repository.LoadInstances().Select(i => (Inst: i, Logs: Processes.Logs(i.Id, Paths.InstanceLayout(i.Id)), Pid: Processes.Adopt(i, Paths.InstanceLayout(i.Id)))).ToList());
        Instances.ReplaceAll(loaded.Select(x => { var vm = new InstanceViewModel(x.Inst, x.Logs); if (x.Pid is { } pid) { vm.Status = InstanceStatus.Running; vm.Pid = pid; vm.StartedAt = ProcessStartTime(pid); } return vm; }));
        OnPropertyChanged(nameof(RunningCount)); await RescanBinariesAsync();
        await Task.WhenAll(Instances.Where(i => i.Instance.Options.AutoStart && i.CanStart).ToList().Select(StartAsync));
        _monitor.Start();
    }

    public async Task StartAsync(InstanceViewModel vm)
    {
        if (!vm.CanStart) return; vm.Status = InstanceStatus.Starting; vm.LastError = null; var inst = vm.Instance;
        try { vm.Pid = await Task.Run(() => Processes.StartAsync(inst, Paths.InstanceLayout(inst.Id))); vm.StartedAt = DateTimeOffset.Now; vm.Status = InstanceStatus.Running; await RefreshResourcesAsync(); }
        catch (Exception e) when (e is EngineException or IOException or UnauthorizedAccessException) { vm.MarkStopped(); vm.Status = InstanceStatus.Error; vm.LastError = e.Message; Notify($"{inst.Name}：{e.Message}", true); }
        OnPropertyChanged(nameof(RunningCount));
    }

    public async Task StopAsync(InstanceViewModel vm)
    {
        if (vm.Status is InstanceStatus.Stopped or InstanceStatus.Stopping) return; vm.Status = InstanceStatus.Stopping;
        await Task.Run(() => Processes.StopAsync(vm.Instance, Paths.InstanceLayout(vm.Id)));
        vm.MarkStopped(); vm.LastError = null; OnPropertyChanged(nameof(RunningCount));
    }

    public async Task RestartAsync(InstanceViewModel vm) { await StopAsync(vm); await StartAsync(vm); }
    public Task StartAllAsync() => Task.WhenAll(Instances.Where(i => i.CanStart).ToList().Select(StartAsync));
    public Task StopAllAsync() => Task.WhenAll(Instances.Where(i => i.IsActive).ToList().Select(StopAsync));
    public void StopAllBlocking(TimeSpan limit) { var a = Instances.Where(i => i.IsActive).Select(i => i.Instance).ToList(); if (a.Count > 0) try { Task.Run(() => Task.WhenAll(a.Select(i => Processes.StopAsync(i, Paths.InstanceLayout(i.Id))))).Wait(limit); } catch (AggregateException) { } }
    public async Task TestConnectionAsync(InstanceViewModel vm) { if (vm.IsTestingConnection) return; vm.IsTestingConnection = true; try { var r = await Task.Run(() => EngineDriver.For(vm.Instance.Engine).TestConnectionAsync(vm.Instance)); vm.ConnectionTestText = $"{(r.Succeeded ? "✓" : "✗")} {r.Detail}（{r.LatencyMs} ms，{r.CheckedAt:HH:mm:ss}）"; } finally { vm.IsTestingConnection = false; } }
    public void ClearLogs(InstanceViewModel vm) { Processes.ClearLogs(vm.Id, Paths.InstanceLayout(vm.Id)); vm.Logs.Clear(); }
    public int SuggestPort(DatabaseEngineType e) => Core.Networking.PortScanner.NextAvailablePort(e.DefaultPort(), Instances.Select(i => i.Instance.Port).ToHashSet());
    public void UpdateOptions(InstanceViewModel vm, Func<InstanceOptions, InstanceOptions> change) { var u = vm.Instance with { Options = change(vm.Instance.Options) }; Repository.SaveInstance(u); vm.Instance = u; }
    public async Task DeleteInstanceAsync(InstanceViewModel vm) { await StopAsync(vm); Processes.DropLogs(vm.Id); await RunIoAsync(() => Repository.DeleteInstance(vm.Id), $"無法完整刪除「{vm.Name}」的資料夾"); Instances.Remove(vm); OnPropertyChanged(nameof(RunningCount)); }

    public InstanceViewModel CreateInstance(InstalledBinary b, string name, int port, InstanceOptions options)
    {
        if (!Core.Networking.PortScanner.IsValidPort(port)) throw new ArgumentException(EngineException.InvalidPort(port).Message);
        if (Instances.FirstOrDefault(i => i.Instance.Port == port) is { } clash) throw new ArgumentException($"Port {port} 已由實例「{clash.Name}」使用，請改用其他 Port。");
        var inst = new DatabaseInstance { Id = Guid.NewGuid(), Name = name.Trim() is { Length: > 0 } t ? t : $"{b.Engine.DisplayName()} {b.Version}", Engine = b.Engine, Version = b.Version, BinarySource = b.Source, BinaryRootPath = b.RootDirectory, ServerBinaryPath = b.ServerBinaryPath, ClientBinaryPath = b.ClientBinaryPath, Port = port, Options = options };
        Repository.SaveInstance(inst); EngineDriver.For(inst.Engine).WriteConfig(inst, Paths.InstanceLayout(inst.Id));
        var vm = new InstanceViewModel(inst, []); Instances.Add(vm); return vm;
    }

    public BinaryRemoval? RemovalFor(InstalledBinary b) => BinaryRemoval.For(b, ScoopInstallRoot, Paths);
    public BinaryRemoval? RemovalFor(InstalledRuntime r) => BinaryRemoval.For(r, ScoopInstallRoot, Paths);
    public BinaryRemoval? RemovalFor(ScoopPackage p) => _removableScoop.Contains(p.Name) ? BinaryRemoval.ForScoopPackage(p.Name, ScoopInstallRoot) : null;
    public List<InstanceViewModel> InstancesUsing(BinaryRemoval r) => Instances.Where(i => r.IsUsedBy(i.Instance)).ToList();
    public RuntimeType? DefaultUsing(BinaryRemoval r) => Enum.GetValues<RuntimeType>().Where(rt => RuntimeDefaults.IsWithin(DefaultStatus(rt), r.Directory)).Select(rt => (RuntimeType?)rt).FirstOrDefault();
    public Task RemoveBinaryAsync(InstalledBinary b) => RemovalFor(b) is { } r ? RemoveAsync(r, $"{b.Engine.DisplayName()} {b.Version}", null) : Task.CompletedTask;
    public Task RemoveRuntimeAsync(InstalledRuntime rt) => RemovalFor(rt) is { } r ? RemoveAsync(r, rt.DisplayName, rt.Runtime) : Task.CompletedTask;
    public Task RemoveScoopPackageAsync(ScoopPackage p) => RemovalFor(p) is { } r ? RemoveAsync(r, p.DisplayName, p.Runtime) : Task.CompletedTask;
    public void OpenRuntimeTerminal(InstalledRuntime rt, string? wd = null) { try { Shell.OpenPowerShell(RuntimeTerminal.Script(rt, wd ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), RuntimeTerminal.WindowTitle(rt)); } catch (InvalidOperationException e) { Notify(e.Message, true); } }
    public Task<string?> FindDatabaseClientAsync(DatabaseClient c) => Task.Run(() => FindDatabaseClient(c));
    public void SetDatabaseClientPath(DatabaseClient c, string path) => SaveSettings(Settings with { DatabaseClientPaths = new Dictionary<string, string>(Settings.DatabaseClientPaths, StringComparer.OrdinalIgnoreCase) { [c.Id] = path } });

    public string? FindDatabaseClient(DatabaseClient c)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Path.Combine(local, "Programs"), local, @"C:\laragon\bin"];
        return DatabaseClients.Find(Settings.DatabaseClientPaths.GetValueOrDefault(c.Id), DatabaseClients.Candidates(c, roots.Where(r => r.Length > 0), BinaryScanner.DefaultScoopRoots())) ?? DatabaseClients.Find(null, InstalledPrograms.Locations(c.Executable, c.Name));
    }

    public void OpenInDatabaseClient(InstanceViewModel vm, DatabaseClient client, string exe)
    {
        var cmd = DatabaseClients.Command(client, exe, vm.Instance);
        try { Shell.StartDatabaseClient(cmd); } catch (Win32Exception e) { Notify($"無法啟動 {client.Name}（{exe}）：{e.Message}", true); return; }
        if (!string.Equals(Settings.PreferredDbClient, client.Id, StringComparison.OrdinalIgnoreCase)) SaveSettings(Settings with { PreferredDbClient = client.Id });
        if (cmd.PasswordLeftOut) Warn($"已以 {client.Name} 開啟「{vm.Name}」。密碼含有無法經由命令列傳遞的字元（例如空白或引號），請在 {client.Name} 中輸入。");
    }

    public Task<PhpExtensionSettings?> ReadPhpExtensionsAsync(InstalledRuntime php) => RunIoAsync<PhpExtensionSettings?>(() => PhpExtensions.Read(php.RootDirectory), $"無法讀取 {php.DisplayName} 的設定", null);
    public async Task SavePhpExtensionsAsync(InstalledRuntime php, PhpExtensionSettings s, IReadOnlySet<string> chosen) { if (await RunIoAsync(() => PhpExtensions.Save(s, chosen), $"無法寫入 {s.ConfigFile}")) Notify($"已更新 {php.DisplayName} 的擴充，之後執行的 php 指令就會套用。"); await RecheckPhpExtensionsAsync(); }
    public async Task EnableRecommendedPhpExtensionsAsync(InstalledRuntime php) { if (await RunIoAsync(() => PhpExtensions.EnableRecommended(PhpExtensions.Read(php.RootDirectory)), $"無法變更 {php.DisplayName} 的擴充", (IReadOnlyList<string>?)null) is { } en) Notify(en.Count == 0 ? $"{php.DisplayName} 已啟用建議的擴充。" : $"已為 {php.DisplayName} 啟用 {string.Join("、", en)}，之後執行的 php 指令就會套用。"); await RecheckPhpExtensionsAsync(); }

    public async Task RefreshRuntimeProgramsAsync()
    {
        if (_listingPrograms) return; _listingPrograms = true;
        try { List<string> dirs = [.. Runtimes.Select(r => r.RootDirectory), .. ScoopRoots, ScoopInstallRoot, Paths.BaseDirectory]; var progs = await Task.Run(() => { var inside = RunningPrograms.Inside([.. dirs, .. dirs.Select(Programs.RealPath)]); var shims = RunningPrograms.Inside([Paths.NodeShimDirectory, Programs.RealPath(Paths.NodeShimDirectory)]); return ListPrograms(p => RunningPrograms.RuntimeOf(p) is not null && inside(p) && !shims(p)); }); if (!RunningPrograms.SameAs(progs, RuntimePrograms)) RuntimePrograms = progs; }
        finally { _listingPrograms = false; }
    }

    public Task<IReadOnlyList<RunningProgram>> ProgramsUsingAsync(string dir) => Task.Run(() => ListPrograms(RunningPrograms.Inside([dir, Programs.RealPath(dir)])));
    private IReadOnlyList<RunningProgram> ListPrograms(Func<string, bool> inc) { try { return Programs.List(inc); } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return []; } }
    public async Task<bool> EndProgramsAsync(IReadOnlyList<RunningProgram> progs) { var left = await Task.Run(() => Programs.End(progs, TimeSpan.FromSeconds(10))); await RefreshRuntimeProgramsAsync(); if (left.Count == 0) return true; Notify($"無法結束 {string.Join("、", left.Select(p => p.Describe()))}，可能是以系統管理員身分執行。請在工作管理員結束它們後再試一次。", true); return false; }

    public sealed record ScoopRemovalPlan(string Root, IReadOnlyList<string> Apps, IReadOnlyList<InstanceViewModel> Instances, IReadOnlyList<RuntimeType> Defaults, IReadOnlyList<RunningProgram> Programs);

    public async Task<ScoopRemovalPlan> PlanScoopRemovalAsync()
    {
        var root = ScoopInstallRoot;
        var insts = Instances.Where(i => PathSafety.IsWithin(i.Instance.ServerBinaryPath, root) || PathSafety.IsWithin(i.Instance.BinaryRootPath, root)).ToList();
        var (apps, defs) = await Task.Run(() => (ScoopCli.Apps(root), RuntimeDefaults.LinkedInto(root)));
        return new(root, apps, insts, defs, await ProgramsUsingAsync(root));
    }

    public async Task RemoveScoopAsync(ScoopRemovalPlan plan, bool purge)
    {
        if (IsJobRunning) { Notify("另一項安裝或移除作業正在進行，請等它完成後再試。", true); return; }
        if (plan.Instances.Count > 0) { Notify($"仍有實例使用 Scoop 安裝的資料庫（{string.Join("、", plan.Instances.Select(i => i.Name))}），請先刪除這些實例。", true); return; }
        if (plan.Programs.Count > 0 && !await EndProgramsAsync(plan.Programs)) return;
        if (await ProgramsUsingAsync(plan.Root) is { Count: > 0 } started) { Notify($"又有程式從 Scoop 執行：{string.Join("、", started.Select(p => p.Describe()))}。請再按一次「移除 Scoop」。", true); return; }
        foreach (var rt in plan.Defaults) if (!await RunIoAsync(() => RuntimeDefaults.Clear(rt), $"無法取消預設的 {rt.DisplayName()}")) return;
        if (plan.Defaults.Count > 0) await RefreshDefaultsAsync();
        var root = plan.Root;
        await StartScoopJob(new("Scoop", "移除"), [(ScoopCli.UninstallScoop(root, purge, ScoopCli.PowerShellPath()), () => !Directory.Exists(Path.Combine(root, "apps")))], "已移除 Scoop 與它安裝的套件。", afterSteps: job =>
        {
            try { RuntimeDefaults.RemoveVariablesInside(root); } catch (Exception e) when (IsIo(e)) { OnUi(() => job.Append($"{ScoopCli.StepPrefix}無法從 PATH 移除 Scoop 的資料夾：{e.Message}")); }
            OnUi(() => { if (Settings.PromptInstallScoop) SaveSettings(Settings with { PromptInstallScoop = false }); _ = RefreshDefaultsAsync(); });
            return "已移除 Scoop 與它安裝的套件。之後啟動時不會再詢問是否安裝 Scoop；需要時可在版本中心重新安裝。";
        });
    }

    private async Task RemoveAsync(BinaryRemoval rem, string label, RuntimeType? rt)
    {
        if (InstancesUsing(rem) is { Count: > 0 } users) { Notify($"仍有實例使用 {label}（{string.Join("、", users.Select(u => u.Name))}），請先刪除這些實例。", true); return; }
        if (DefaultUsing(rem) is { } inUse) { Notify($"{label} 是目前預設的 {inUse.DisplayName()} 版本，請先把其他版本設為預設，或取消預設。", true); return; }
        if (rem.Kind == BinaryRemovalKind.ForgetFolder) { SaveSettings(Settings with { CustomBinaryDirectories = Settings.CustomBinaryDirectories.Where(d => !string.Equals(d, rem.Directory, StringComparison.OrdinalIgnoreCase)).ToList() }); await RescanBinariesAsync(); }
        else if (rem.Kind == BinaryRemovalKind.DeleteFolder) { if (await RunIoAsync(() => Directory.Delete(rem.Directory, true), $"無法完整刪除 {label}")) Notify($"已刪除 {label}。"); await RescanBinariesAsync(); }
        else await StartScoopJob(new(rem.Package!, "移除"), [(ScoopCli.UninstallPackage(rem.ScoopRoot!, rem.Package!, ScoopCli.PowerShellPath()), () => !Directory.Exists(rem.Directory))], $"已從 Scoop 移除 {rem.Package}。", rt);
    }

    public int ReferenceCount(InstalledBinary b) => Instances.Count(i => i.Engine == b.Engine && (string.Equals(i.Instance.ServerBinaryPath, b.ServerBinaryPath, StringComparison.OrdinalIgnoreCase) || string.Equals(i.Instance.BinaryRootPath, b.RootDirectory, StringComparison.OrdinalIgnoreCase)));
    public async Task RescanBinariesAsync() { if (IsScanning) { _rescanAgain = true; return; } IsScanning = true; try { do { _rescanAgain = false; await ScanAsync(); } while (_rescanAgain); } finally { IsScanning = false; HasScannedBinaries = true; } }

    private async Task ScanAsync()
    {
        var (s, userRoot) = (Settings, ScoopInstallRoot);
        var res = await Task.Run(async () =>
        {
            var all = BinaryScanner.DefaultScoopRoots(); var scan = s.AutoScanScoop ? all : [];
            var bins = await Scanner.ScanAsync(scan, s.CustomBinaryDirectories).ConfigureAwait(false);
            var rts = Scanner.ScanRuntimes(scan, s.CustomBinaryDirectories);
            var pkgs = ScoopCatalog.All.Where(p => all.Any(r => ScoopCli.IsInstalled(r, p))).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unfin = ScoopCatalog.All.Where(p => !pkgs.Contains(p.Name) && ScoopCli.IsUnfinished(userRoot, p.Name)).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rem = ScoopCatalog.All.Where(p => unfin.Contains(p.Name) || ScoopCli.IsInstalled(userRoot, p.Name)).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (scan, bins, rts, pkgs, unfin, rem, !File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "vcruntime140.dll")), CheckPhpExtensions(rts), nodes: s.AutoScanScoop ? rts : Scanner.ScanRuntimes(all, s.CustomBinaryDirectories));
        });
        ScoopRoots = res.scan; (_installedScoop, _unfinishedScoop, _removableScoop) = (res.pkgs, res.unfin, res.rem);
        IsVcRuntimeMissing = res.Item7; Binaries.ReplaceAll(res.bins); Runtimes.ReplaceAll(res.rts); PhpMissingExtensions = res.Item8; _shimRuntimes = res.nodes;
        OnPropertyChanged(nameof(ScoopRoots)); await RefreshDefaultsAsync();
        // Keeps the list the shims choose from current, and the shims themselves after KuraTako is updated.
        if (SwitchesNodeByProject) { var rts = _shimRuntimes; await RunIoAsync(() => InstallNodeShims(rts), "無法更新 Node.js 的依專案切換"); }
    }

    public async Task<IReadOnlyList<string>> AddCustomDirectoryAsync(string dir)
    {
        var (bins, rts) = await Task.Run(async () => (await Scanner.DetectAsync(dir), BinaryScanner.DetectRuntimes(dir)));
        List<string> found = [.. bins.Select(b => $"{b.Engine.DisplayName()} {b.Version}"), .. rts.Select(r => r.DisplayName)];
        if (found.Count == 0) return found;
        var root = bins.Count > 0 ? bins[0].RootDirectory : rts[0].RootDirectory;
        if (!Settings.CustomBinaryDirectories.Contains(root, StringComparer.OrdinalIgnoreCase)) SaveSettings(Settings with { CustomBinaryDirectories = [.. Settings.CustomBinaryDirectories, root] });
        await RescanBinariesAsync(); return found;
    }

    public Task InstallScoopAsync() { var r = ScoopInstallRoot; return StartScoopJob(new("Scoop", "安裝"), [(ScoopCli.InstallScoop(r, ScoopCli.PowerShellPath()), () => ScoopCli.IsInstalled(r))], "現在可以在版本中心一鍵安裝各個資料庫版本。"); }

    public Task InstallScoopPackageAsync(ScoopPackage p)
    {
        var (root, ps) = (ScoopInstallRoot, ScoopCli.PowerShellPath());
        List<(CommandSpec, Func<bool>)> steps = IsScoopInstalled ? [] : [(ScoopCli.InstallScoop(root, ps), () => ScoopCli.IsInstalled(root))];
        steps.Add((ScoopCli.InstallPackage(root, p, ps), () => ScoopCli.IsInstalled(root, p)));
        var ok = p.Name == "mongosh" ? "MongoDB 實例的「開啟 CLI」現在可以使用了。" : p.Runtime is not null ? $"已加入 {p.Product.DisplayName} 的版本清單，可以用這個版本開啟終端機或設為預設了。" : $"已加入 {p.Product.DisplayName} 的版本清單，可以建立實例了。";
        return StartScoopJob(new(p.DisplayName, "安裝"), steps, ok, p.Runtime, p.Runtime == RuntimeType.Php ? j =>
        {
            try { var en = PhpExtensions.EnableRecommendedForNewInstall(Path.Combine(root, "apps", p.Name, "current")); if (en.Count == 0) return null; OnUi(() => j.Append($"{ScoopCli.StepPrefix}啟用擴充：{string.Join("、", en)}")); return "已加入 PHP 的版本清單，並啟用了連線資料庫、Composer 與 Laravel 需要的擴充，可在「PHP 擴充」變更。"; }
            catch (Exception e) when (IsIo(e)) { OnUi(() => j.Append($"{ScoopCli.StepPrefix}無法啟用擴充：{e.Message}")); return "已加入 PHP 的版本清單，但無法啟用擴充，請在「PHP 擴充」勾選。"; }
        } : null, p.Engine is not null || p.Runtime is not null ? () => ListsScoopApp(root, p.Name) : null);
    }

    private static Dictionary<string, IReadOnlyList<string>> CheckPhpExtensions(IEnumerable<InstalledRuntime> rts) { var m = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase); foreach (var php in rts.Where(r => r.Runtime == RuntimeType.Php)) try { if (PhpExtensions.MissingEssentials(PhpExtensions.Read(php.RootDirectory)) is { Count: > 0 } n) m[php.RootDirectory] = n; } catch (Exception e) when (IsIo(e)) { } return m; }
    private async Task RecheckPhpExtensionsAsync() { var rts = Runtimes.ToList(); PhpMissingExtensions = await Task.Run(() => CheckPhpExtensions(rts)); }
    public Task CancelJobAsync() { Job?.Cancel(); return _jobTask; }

    public async Task<IReadOnlyList<RuntimeRelease>> LoadReleasesAsync(RuntimeType rt)
    {
        if (_releases.TryGetValue(rt, out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromMinutes(15)) return c.Releases;
        var list = await Task.Run(async () => RuntimeReleases.Parse(rt, await Http.GetStringAsync(RuntimeReleases.Index(rt)), RuntimeInformation.OSArchitecture));
        _releases[rt] = (DateTimeOffset.UtcNow, list); return list;
    }

    private Task RunJobAsync(InstallJob job, Func<InstallJob, Task> body, Func<bool>? listed, Func<Task>? onFinally = null)
    {
        if (IsJobRunning) { Notify("另一項安裝或移除作業正在進行，請等它完成後再試。", true); return _jobTask; }
        Job = job; OnPropertyChanged(nameof(IsJobRunning));
        return _jobTask = Run();
        async Task Run() { try { await body(job); } finally { NotifyMany(nameof(IsJobRunning), nameof(IsScoopInstalled)); if (onFinally is not null) await onFinally(); await RescanAfterJobAsync(job, listed); JobFinished?.Invoke(job); } }
    }

    public Task DownloadRuntimeAsync(RuntimeRelease rel)
    {
        var target = Paths.ManagedRuntimeDirectory(rel.Runtime, rel.FolderName);
        return RunJobAsync(new(rel.DisplayName, "下載"), async job =>
        {
            var prog = new Progress<RuntimeDownloadProgress>(p => job.Report(DescribeProgress(p), p.Stage is RuntimeDownloadStage.Downloading or RuntimeDownloadStage.Extracting && p.Total is { } t and > 0 ? p.Received * 100.0 / t : null));
            try
            {
                await Task.Run(() => new RuntimeInstaller(Paths, Http).InstallAsync(rel, prog, l => OnUi(() => job.Append(l)), rel.Runtime == RuntimeType.Php ? PhpExtensions.Recommended : null, job.CancellationToken));
                job.Finish(InstallJobState.Succeeded, rel.Runtime == RuntimeType.Php ? "已加入 PHP 的版本清單，並啟用了連線資料庫與 Composer 需要的擴充，可在「PHP 擴充」變更。" : "已加入 Node.js 的版本清單，可以用這個版本開啟終端機或設為預設了。");
            }
            catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested) { job.Finish(InstallJobState.Canceled, "已取消下載，下載到一半的檔案已刪除。"); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or TimeoutException or IOException or UnauthorizedAccessException or InvalidOperationException)
            { job.Finish(InstallJobState.Failed, e switch { HttpRequestException { StatusCode: { } c } => $"官方網站回應 {(int)c}（{c}），請稍後再試。", HttpRequestException => $"無法連線到官方網站：{e.Message}", OperationCanceledException => "連線逾時，請檢查網路後再試一次。", InvalidDataException or TimeoutException or InvalidOperationException => e.Message, _ => $"無法寫入檔案：{e.Message}" }); }
        }, () => Runtimes.Any(r => string.Equals(r.RootDirectory, target, StringComparison.OrdinalIgnoreCase)));
    }

    private Task StartScoopJob(InstallJob job, IReadOnlyList<(CommandSpec Cmd, Func<bool> Done)> steps, string succeeded, RuntimeType? rt = null, Func<InstallJob, string?>? afterSteps = null, Func<bool>? listed = null)
    {
        if (!IsJobRunning && !Settings.AutoScanScoop) SaveSettings(Settings with { AutoScanScoop = true });
        return RunJobAsync(job, async j =>
        {
            try
            {
                foreach (var (cmd, done) in steps)
                    for (var retries = 0; ; retries++)
                    {
                        var res = await Task.Run(() => ProcessRunner.RunAsync(cmd, ScoopCli.Timeout, j.CancellationToken, l => OnUi(() => j.Append(l))));
                        if (res.TimedOut) { j.Finish(InstallJobState.Failed, $"{j.Verb}逾時（超過 {ScoopCli.Timeout.TotalMinutes:0} 分鐘），請檢查網路後再試一次。"); return; }
                        if (res.Succeeded && done()) break;
                        if (ScoopCli.RetryDelay(res.Output, retries) is not { } delay) { j.Finish(InstallJobState.Failed, ScoopCli.DescribeFailure(res.Output)); return; }
                        j.Append($"{ScoopCli.StepPrefix}剛解壓縮的檔案暫時無法讀取，通常是防毒軟體還在掃描新檔案。{delay.TotalSeconds:0} 秒後自動重試（第 {retries + 1} 次，最多 {ScoopCli.ShimRetryDelays.Count} 次）…");
                        await Task.Delay(delay, j.CancellationToken);
                    }
                if (afterSteps is not null && await Task.Run(() => afterSteps(j)) is { } msg) succeeded = msg;
                j.Finish(InstallJobState.Succeeded, succeeded);
            }
            catch (OperationCanceledException) { j.Finish(InstallJobState.Canceled, $"已取消{j.Verb}。下次{j.Verb}時，Scoop 會自動處理未完成的部分。"); }
            catch (Win32Exception e) { j.Finish(InstallJobState.Failed, $"無法啟動 Windows PowerShell：{e.Message}"); }
        }, listed, async () => { if (rt is { } c && await RunIoAsync(() => RuntimeDefaults.Repair(c), $"無法恢復預設的 {c.DisplayName()} 版本", false)) Notify($"Scoop 變更了環境變數，已恢復預設的 {c.DisplayName()} 版本。"); foreach (var vm in Instances) vm.RefreshCli(); });
    }

    private async Task RescanAfterJobAsync(InstallJob job, Func<bool>? listed)
    {
        await RescanBinariesAsync();
        if (job.State != InstallJobState.Succeeded || listed is null) return;
        foreach (var d in RescanDelays) { if (listed()) return; job.Append($"{ScoopCli.StepPrefix}版本清單中還沒有 {job.Subject}，通常是防毒軟體還在掃描新檔案。{d.TotalSeconds:0} 秒後重新掃描…"); await Task.Delay(d); await RescanBinariesAsync(); }
        if (!listed()) Warn($"已{job.Verb} {job.Subject}，但版本清單中還沒有它。防毒軟體掃描完新檔案後，請按「重新掃描」。");
    }

    private bool ListsScoopApp(string root, string app) { var dir = Path.Combine(root, "apps", app); return Binaries.Any(b => PathSafety.IsWithin(b.RootDirectory, dir)) || Runtimes.Any(r => PathSafety.IsWithin(r.RootDirectory, dir)); }
    private static string Mb(long b) => $"{b / 1024.0 / 1024.0:0.0} MB";
    private static string DescribeProgress(RuntimeDownloadProgress p) => p.Stage switch { RuntimeDownloadStage.Checksum => "讀取官方公布的 SHA-256…", RuntimeDownloadStage.Downloading when p.Total is { } t and > 0 => $"已下載 {Mb(p.Received)} / {Mb(t)}（{p.Received * 100 / t}%）", RuntimeDownloadStage.Downloading => $"已下載 {Mb(p.Received)}", RuntimeDownloadStage.Verifying => "確認 SHA-256…", RuntimeDownloadStage.Extracting when p.Total is { } t and > 0 => $"解壓縮 {Mb(p.Received)} / {Mb(t)}（{p.Received * 100 / t}%）", RuntimeDownloadStage.Extracting => "解壓縮…", _ => "設定並移到版本資料夾…防毒軟體掃描新檔案時會稍久" };

    public async Task RefreshDefaultsAsync() => DefaultStatuses = await RunIoAsync<IReadOnlyDictionary<RuntimeType, RuntimeDefaultStatus>>(() => Enum.GetValues<RuntimeType>().ToDictionary(r => r, RuntimeDefaults.Status), "無法讀取環境變數", new Dictionary<RuntimeType, RuntimeDefaultStatus>());
    public Task SetDefaultRuntimeAsync(InstalledRuntime r) => ChangeDefaultAsync(() => RuntimeDefaults.SetDefault(r), $"預設的 {r.Runtime.DisplayName()} 已改為 {r.Version}。");
    public Task ClearDefaultRuntimeAsync(RuntimeType r) => ChangeDefaultAsync(() => RuntimeDefaults.Clear(r), $"已取消預設的 {r.DisplayName()}，新開的終端機會使用 PATH 中的其他版本（如果有）。");
    public Task RepairDefaultRuntimeAsync(RuntimeType r) => ChangeDefaultAsync(() => RuntimeDefaults.Repair(r), $"已恢復預設的 {r.DisplayName()} 版本。");
    private async Task ChangeDefaultAsync(Action ch, string ok) { if (IsChangingDefault) return; IsChangingDefault = true; try { if (await RunIoAsync(ch, "無法變更預設版本")) Notify(ok); } catch (InvalidOperationException e) { Notify($"無法變更預設版本：{e.Message}", true); } finally { await RefreshDefaultsAsync(); IsChangingDefault = false; } }
    // Includes Scoop's versions even when its folders are not scanned: the default may be one of them, and it keeps working.
    private IReadOnlyList<InstalledRuntime> _shimRuntimes = [];
    public bool SwitchesNodeByProject => DefaultStatus(RuntimeType.Node) is { SwitchesByProject: true };
    public Task SetNodeProjectSwitchingAsync(bool on)
    {
        var rts = _shimRuntimes;
        return ChangeDefaultAsync(() => { if (on) InstallNodeShims(rts); RuntimeDefaults.SetProjectSwitching(on); }, on ? "已開啟依專案自動切換。已開啟的終端機與編輯器要重新開啟一次才會生效。" : "已關閉依專案自動切換，node 與 npm 一律使用預設版本。");
    }
    private void InstallNodeShims(IReadOnlyList<InstalledRuntime> rts) { NodeShims.Install(Paths, Path.Combine(AppContext.BaseDirectory, "KuraTako.NodeShim.exe")); NodeShims.WriteIndex(Paths, rts); }
    public void SaveSettings(AppSettings s) { Settings = s; try { InstanceRepository.SaveSettings(_settingsFile, s); } catch (Exception e) when (IsIo(e)) { Notify($"無法儲存設定：{e.Message}", true); } }

    private async Task RefreshResourcesAsync()
    {
        var running = Instances.Where(i => i.Status == InstanceStatus.Running && i.Pid is not null).Select(i => (i.Id, Pid: i.Pid!.Value)).ToList();
        if (running.Count == 0) return;
        foreach (var (id, bytes) in await Task.Run(() => { Processes.PollExits(); return running.Select(r => (r.Id, Bytes: WorkingSet(r.Pid))).ToList(); })) if (Find(id) is { Status: InstanceStatus.Running } vm) { vm.MemoryBytes = bytes; vm.Tick(); }
    }

    private async Task<bool> RunIoAsync(Action work, string err) { try { await Task.Run(work); return true; } catch (Exception e) when (IsIo(e)) { Notify($"{err}：{e.Message}", true); return false; } }
    private async Task<T> RunIoAsync<T>(Func<T> work, string err, T fallback) { try { return await Task.Run(work); } catch (Exception e) when (IsIo(e)) { Notify($"{err}：{e.Message}", true); return fallback; } }
    private static bool IsIo(Exception e) => e is IOException or UnauthorizedAccessException or SecurityException or Win32Exception;
    private static long WorkingSet(int pid) { try { using var p = Process.GetProcessById(pid); return p.WorkingSet64; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return 0; } }
    private static DateTimeOffset? ProcessStartTime(int pid) { try { using var p = Process.GetProcessById(pid); return p.StartTime; } catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return null; } }
    private void OnUi(Action a) { if (_dispatcher.HasThreadAccess) a(); else _dispatcher.TryEnqueue(() => a()); }
    private static HttpClient CreateHttpClient() { var h = new HttpClient { Timeout = TimeSpan.FromSeconds(60) }; h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("KuraTako", (typeof(AppState).Assembly.GetName().Version ?? new Version(0, 0, 0)).ToString(3))); return h; }
}
