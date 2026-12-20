using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KuraTako.App;

public partial class App : Application
{
    public const string RunningMutexName = "KuraTako.Running";
    private static Mutex? s_runningMutex;
    private MainWindow? _window; private SingleInstance? _singleInstance; private TrayIcon? _tray;

    public App()
    {
        s_runningMutex = new(false, RunningMutexName);
        InitializeComponent();
        UnhandledException += (_, e) => WriteCrashLog(e.Exception, e.Message);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception, "AppDomain");
        TaskScheduler.UnobservedTaskException += (_, e) => WriteCrashLog(e.Exception, "UnobservedTask");
    }

    public AppState? State { get; private set; }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstance = SingleInstance.TryClaim(new StoragePaths(Environment.GetEnvironmentVariable(AppState.HomeVariable)).BaseDirectory);
        if (_singleInstance is null) { Exit(); return; }
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        State = new(dispatcher);
        var window = _window = new MainWindow(State);
        window.Exited += () => { _tray?.Dispose(); _tray = null; _singleInstance?.Dispose(); DispatcherQueue.GetForCurrentThread().TryEnqueue(Exit); };
        _singleInstance.ActivationRequested += () => dispatcher.TryEnqueue(window.ShowAndActivate);
        try
        {
            var tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), TrayTooltip(State), e => WriteCrashLog(e, "TrayIcon"));
            tray.Invoked += window.ShowAndActivate;
            tray.MenuRequested += () => BuildTrayMenu(State, window);
            tray.SessionEndQuery += () => State.AnyActive && State.Settings.QuitBehavior == QuitBehavior.StopAll ? "正在停止資料庫…" : null;
            tray.SessionEnding += closeApp => { var stop = State.Settings.QuitBehavior == QuitBehavior.StopAll; if (closeApp) _ = window.ExitAsync(stop); else if (stop) State.StopAllBlocking(TimeSpan.FromSeconds(20)); };
            State.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.RunningCount)) tray.SetTooltip(TrayTooltip(State)); };
            State.Instances.CollectionChanged += (_, _) => tray.SetTooltip(TrayTooltip(State));
            _tray = window.Tray = tray;
        }
        catch (System.ComponentModel.Win32Exception e) { WriteCrashLog(e, "TrayIcon"); }
        window.Activate();
        await State.InitializeAsync();
        if (State.Instances.FirstOrDefault() is { } first) _window.SelectInstance(first);
        await _window.OfferScoopSetupAsync();
    }

    private static string TrayTooltip(AppState s) => s.Instances.Count == 0 ? "KuraTako" : $"KuraTako\n{s.RunningCount} / {s.Instances.Count} 個實例運行中";

    private static IReadOnlyList<TrayMenuItem> BuildTrayMenu(AppState state, MainWindow window)
    {
        List<TrayMenuItem> items = [new(state.Instances.Count == 0 ? "尚未建立任何實例" : $"{state.RunningCount} / {state.Instances.Count} 個實例運行中", Enabled: false), TrayMenuItem.Separator];
        foreach (var vm in state.Instances)
            items.Add(new($"{vm.Name}  ·  :{vm.Instance.Port}\t{vm.StatusLabel}", Checked: vm.Status == InstanceStatus.Running, Children: [
                vm.CanStart ? new("啟動", () => _ = state.StartAsync(vm)) : new("停止", () => _ = state.StopAsync(vm), Enabled: vm.CanStop),
                new("重新啟動", () => _ = state.RestartAsync(vm), Enabled: vm.CanStop), TrayMenuItem.Separator,
                new("複製連線網址", () => Shell.CopyToClipboard(vm.ConnectionUrl)),
                new("在 KuraTako 中開啟", () => { window.ShowAndActivate(); window.SelectInstance(vm); }),
            ]));
        if (state.Instances.Count > 0) items.Add(TrayMenuItem.Separator);
        var runtimes = Enum.GetValues<RuntimeType>().Where(r => state.Runtimes.Any(x => x.Runtime == r)).ToList();
        foreach (var rt in runtimes)
        {
            var (managed, cur) = (state.DefaultStatus(rt) is { IsManaged: true }, state.DefaultRuntime(rt));
            void Open() { window.ShowAndActivate(); window.ShowRuntimeVersions(); }
            items.Add(new($"{rt.DisplayName()}：{(managed ? cur?.Version ?? "預設版本已不存在" : "未設定預設版本")}", Children: [
                .. state.Runtimes.Where(r => r.Runtime == rt).Select(r => new TrayMenuItem(r.PackageName is { } p ? $"{r.Version}\t{p}" : r.Version, managed ? () => _ = state.SetDefaultRuntimeAsync(r) : Open, !state.IsChangingDefault, r == cur)),
                TrayMenuItem.Separator, new(managed ? "在版本中心管理…" : "在版本中心設定預設版本…", Open)]));
        }
        if (runtimes.Count > 0) items.Add(TrayMenuItem.Separator);
        items.AddRange([
            new("全部啟動", () => _ = state.StartAllAsync(), Enabled: state.Instances.Any(i => i.CanStart)),
            new("全部停止", () => _ = state.StopAllAsync(), Enabled: state.AnyActive), TrayMenuItem.Separator,
            new("開啟 KuraTako", window.ShowAndActivate, IsDefault: true),
            new("版本中心", () => { window.ShowAndActivate(); window.ShowVersionCenter(); }),
            new("設定", () => { window.ShowAndActivate(); window.ShowSettings(); }), TrayMenuItem.Separator,
        ]);
        if (state.Settings.QuitBehavior == QuitBehavior.KeepRunning) items.Add(new("結束 KuraTako（資料庫繼續執行）", () => _ = window.ExitAsync(false)));
        items.Add(new("關店（停止所有資料庫並結束）", () => _ = window.ExitAsync(true)));
        return items;
    }

    private static void WriteCrashLog(Exception? ex, string msg)
    {
        try { var paths = (Current as App)?.State?.Paths ?? new StoragePaths(Environment.GetEnvironmentVariable(AppState.HomeVariable)); Directory.CreateDirectory(paths.BaseDirectory); File.AppendAllText(paths.CrashLogFile, $"[{DateTimeOffset.Now:O}] {msg}\r\n{ex}\r\n\r\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
