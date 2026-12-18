using KuraTako.App.ViewModels;
using KuraTako.Core.Storage;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace KuraTako.App;

public partial class App : Application
{
    /// <summary>
    /// Held while the app runs so the uninstaller can tell that KuraTako is open and ask the user to close it
    /// first (installer/KuraTako.iss checks this name; keep the two in step). Setup does not need it: it finds
    /// and closes the app through Restart Manager. Kept in a field so it lives until the process exits.
    /// </summary>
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
            var paths = (Current as App)?.State?.Paths
                ?? new StoragePaths(Environment.GetEnvironmentVariable(AppState.HomeVariable));
            Directory.CreateDirectory(paths.BaseDirectory);
            File.AppendAllText(paths.CrashLogFile, $"[{DateTimeOffset.Now:O}] {message}\r\n{exception}\r\n\r\n");
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
