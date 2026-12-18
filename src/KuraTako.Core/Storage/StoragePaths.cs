using KuraTako.Core.Models;

namespace KuraTako.Core.Storage;

/// <summary>
/// Root of everything KuraTako writes. Default: <c>%LOCALAPPDATA%\KuraTako\</c> (per-user, never needs admin).
/// <code>
/// bin\&lt;engine&gt;\&lt;version&gt;\   managed downloads, shared by instances of that version
/// cache\manifest.json
/// instances\&lt;Guid&gt;\           see <see cref="InstanceDirectoryLayout"/>
/// settings.json
/// </code>
/// Always build paths through this type or <see cref="InstanceDirectoryLayout"/>, never by hand.
/// </summary>
public sealed class StoragePaths
{
    public const string AppFolderName = "KuraTako";

    public string BaseDirectory { get; }

    public StoragePaths(string? customPath = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(customPath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppFolderName)
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(customPath));
    }

    public string BinDirectory => Path.Combine(BaseDirectory, "bin");
    public string CacheDirectory => Path.Combine(BaseDirectory, "cache");
    public string InstancesDirectory => Path.Combine(BaseDirectory, "instances");
    public string SettingsFile => Path.Combine(BaseDirectory, "settings.json");
    public string CachedManifestFile => Path.Combine(CacheDirectory, "manifest.json");
    /// <summary>Unhandled app exceptions, appended; for bug reports.</summary>
    public string CrashLogFile => Path.Combine(BaseDirectory, "crash.log");

    public InstanceDirectoryLayout InstanceLayout(Guid id) =>
        new(Path.Combine(InstancesDirectory, id.ToString("D")));

    /// <summary>
    /// Directory for a managed binary. <paramref name="version"/> usually comes from a remote manifest,
    /// so it is validated as a single safe path component and the result is checked to stay under <c>bin\&lt;engine&gt;</c>.
    /// </summary>
    /// <exception cref="ArgumentException">The version is not a safe directory name.</exception>
    public string ManagedBinaryDirectory(DatabaseEngineType engine, string version)
    {
        if (!PathSafety.IsSafePathComponent(version))
            throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));

        var root = Path.GetFullPath(Path.Combine(BinDirectory, engine.Metadata().Id));
        var target = Path.GetFullPath(Path.Combine(root, version));
        if (!target.StartsWith(root + Path.DirectorySeparatorChar, PathSafety.PathComparison))
            throw new ArgumentException($"無效或不安全的版本識別碼：{version}", nameof(version));
        return target;
    }

    public void EnsureBaseDirectoriesExist()
    {
        foreach (var dir in new[] { BaseDirectory, BinDirectory, CacheDirectory, InstancesDirectory })
            Directory.CreateDirectory(dir);
    }
}

public sealed record InstanceDirectoryLayout(string RootDirectory)
{
    public string DataDirectory => Path.Combine(RootDirectory, "data");
    public string ConfigDirectory => Path.Combine(RootDirectory, "config");
    public string LogsDirectory => Path.Combine(RootDirectory, "logs");
    public string PidFile => Path.Combine(RootDirectory, "run.pid");
    public string MetaFile => Path.Combine(RootDirectory, "meta.json");
    public string ServiceLogFile => Path.Combine(LogsDirectory, "service.log");

    public string ConfigFile(DatabaseEngineType engine) => Path.Combine(ConfigDirectory, engine.Metadata().ConfigFileName);

    public void EnsureDirectoriesExist()
    {
        foreach (var dir in new[] { RootDirectory, DataDirectory, ConfigDirectory, LogsDirectory })
            Directory.CreateDirectory(dir);
    }
}

public static class PathSafety
{
    /// <summary>Windows paths are case-insensitive; elsewhere (tests on macOS/Linux) they are not.</summary>
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly char[] ForbiddenChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// True if <paramref name="name"/> is usable as exactly one directory name on Windows, judged by
    /// Windows rules on every OS: no separators, drive or stream colons, wildcards, control characters,
    /// trailing dot or space (Windows silently strips them), "." / "..", or reserved device names like CON.
    /// </summary>
    public static bool IsSafePathComponent(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 100) return false;
        if (name is "." or "..") return false;
        if (name.IndexOfAny(ForbiddenChars) >= 0 || name.Any(char.IsControl)) return false;
        if (name.EndsWith('.') || name.EndsWith(' ')) return false;
        var stem = name.Split('.')[0].TrimEnd();
        return !ReservedDeviceNames.Contains(stem);
    }
}
