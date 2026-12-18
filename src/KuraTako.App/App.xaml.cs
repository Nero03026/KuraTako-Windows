using KuraTako.App.ViewModels;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KuraTako.App;

public partial class App : Application
{
    public const string RunningMutexName = "KuraTako.Running";
    private static Mutex? s_runningMutex;
    private MainWindow? _window;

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
        State = new AppState(DispatcherQueue.GetForCurrentThread());
        _window = new MainWindow(State);
        _window.Activate();
        await State.InitializeAsync();
        if (State.Instances.FirstOrDefault() is { } first) _window.SelectInstance(first);
        await _window.OfferScoopSetupAsync();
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
