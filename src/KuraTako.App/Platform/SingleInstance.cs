using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace KuraTako.App.Platform;

/// <summary>
/// One KuraTako per data folder. While it sits in the notification area, starting it again (Start menu, a pinned icon)
/// must bring that one back rather than start a second copy that would adopt and manage the same database processes.
/// Keyed on the data folder, so a development build run with KURATAKO_HOME can run next to the installed app.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private readonly RegisteredWaitHandle _wait;

    private SingleInstance(Mutex mutex, EventWaitHandle activate)
    {
        _mutex = mutex;
        _activate = activate;
        _wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    /// <summary>Another launch asked for the window. Raised on a thread-pool thread.</summary>
    public event Action? ActivationRequested;

    /// <summary>Returns the claim, or null after asking the KuraTako already running on this data folder to show itself.</summary>
    public static SingleInstance? TryClaim(string dataDirectory)
    {
        var key = Key(dataDirectory);
        // The event first: the first instance then always has it by the time a second one finds the mutex.
        var activate = new EventWaitHandle(false, EventResetMode.AutoReset, $"KuraTako.Activate.{key}");
        var mutex = new Mutex(initiallyOwned: false, $"KuraTako.Instance.{key}", out var createdNew);
        if (createdNew) return new SingleInstance(mutex, activate);

        // This process was just started by the user, so it may hand the foreground to the running one.
        AllowSetForegroundWindow(AsfwAny);
        activate.Set();
        activate.Dispose();
        mutex.Dispose();
        return null;
    }

    public void Dispose()
    {
        _wait.Unregister(null);
        _activate.Dispose();
        _mutex.Dispose();
    }

    private static string Key(string dataDirectory)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory)).ToUpperInvariant();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..16];
    }

    private const uint AsfwAny = unchecked((uint)-1);
    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(uint processId);
}
