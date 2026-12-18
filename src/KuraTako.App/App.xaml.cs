using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.App.Views;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KuraTako.App;

public partial class App : Application
{
    public const string RunningMutexName = "KuraTako.Running";
    private static Mutex? s_runningMutex;
    private MainWindow? _window;
    private SingleInstance? _singleInstance;
    private TrayIcon? _tray;

    public App()
    {
        s_runningMutex = new Mutex(initiallyOwned: false, RunningMutexName);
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
        State = new AppState(dispatcher);
        var window = _window = new MainWindow(State);
        window.Exited += OnExited;
        _singleInstance.ActivationRequested += () => dispatcher.TryEnqueue(window.ShowAndActivate);
        CreateTray(State, window);
        window.Activate();
        await State.InitializeAsync();
        if (State.Instances.FirstOrDefault() is { } first) _window.SelectInstance(first);
        await _window.OfferScoopSetupAsync();
    }

    private void CreateTray(AppState state, MainWindow window)
    {
        try
        {
            var tray = new TrayIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"), TrayMenu.Tooltip(state), e => WriteCrashLog(e, "TrayIcon"));
            tray.Invoked += window.ShowAndActivate;
            tray.MenuRequested += () => TrayMenu.Build(state, window);
            tray.SessionEndQuery += () => state.AnyActive && state.Settings.QuitBehavior == QuitBehavior.StopAll ? "正在停止資料庫…" : null;
            tray.SessionEnding += closeApp =>
            {
                var stop = state.Settings.QuitBehavior == QuitBehavior.StopAll;
                // Restart Manager (installer, upgrade) waits for the process to end: exit as usual.
                if (closeApp) { _ = window.ExitAsync(stop); return; }
                // Logoff or shutdown may end the process once this returns, so stop the databases before returning.
                if (stop) state.StopAllBlocking(TimeSpan.FromSeconds(20));
            };
            state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.RunningCount)) tray.SetTooltip(TrayMenu.Tooltip(state)); };
            state.Instances.CollectionChanged += (_, _) => tray.SetTooltip(TrayMenu.Tooltip(state));
            _tray = window.Tray = tray;
        }
        catch (System.ComponentModel.Win32Exception e) { WriteCrashLog(e, "TrayIcon"); }
    }

    private void OnExited()
    {
        // Removed explicitly: an icon left behind stays in the notification area until the mouse passes over it.
        _tray?.Dispose();
        _tray = null;
        _singleInstance?.Dispose();
        DispatcherQueue.GetForCurrentThread().TryEnqueue(Exit);
    }

    private static void WriteCrashLog(Exception? exception, string message)
    {
        try
        {
            var paths = (Current as App)?.State?.Paths ?? new StoragePaths(Environment.GetEnvironmentVariable(AppState.HomeVariable));
            Directory.CreateDirectory(paths.BaseDirectory);
            File.AppendAllText(paths.CrashLogFile, $"[{DateTimeOffset.Now:O}] {message}\r\n{exception}\r\n\r\n");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
