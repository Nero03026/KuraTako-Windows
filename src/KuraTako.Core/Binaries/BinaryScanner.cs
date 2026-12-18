using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

/// <summary>
/// Finds database servers on this machine: managed downloads under <c>bin\&lt;engine&gt;\&lt;version&gt;</c>,
/// Scoop apps (<c>apps\&lt;app&gt;\current</c>) and folders the user added. Safe to call concurrently.
/// </summary>
public sealed partial class BinaryScanner(StoragePaths paths)
{
    private readonly ConcurrentDictionary<(string Path, DateTime Modified, long Size), string> _versionCache = new();

    /// <summary>
    /// Scoop roots to scan: <c>%SCOOP%</c> (default <c>%USERPROFILE%\scoop</c>) and the global
    /// <c>%SCOOP_GLOBAL%</c> (default <c>%ProgramData%\scoop</c>). Only existing directories are returned.
    /// </summary>
    public static IReadOnlyList<string> DefaultScoopRoots()
    {
        static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;
        var candidates = new[]
        {
            Env("SCOOP") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "scoop"),
            Env("SCOOP_GLOBAL") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop"),
        };
        return candidates.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<InstalledBinary>> ScanAsync(IReadOnlyList<string> scoopRoots, IReadOnlyList<string> customDirectories,
        CancellationToken cancellationToken = default)
    {
        var results = new List<InstalledBinary>();
        results.AddRange(ScanManaged());
        foreach (var root in scoopRoots) results.AddRange(ScanScoop(root));
        foreach (var dir in customDirectories)
            results.AddRange(await DetectAsync(dir, cancellationToken).ConfigureAwait(false));

        return results
            .DistinctBy(b => (b.Engine, b.ServerBinaryPath.ToUpperInvariant()))
            .OrderBy(b => b.Engine)
            .ThenByDescending(b => b.SemanticVersion)
            .ThenBy(b => b.Source)
            .ToList();
    }

    public IEnumerable<InstalledBinary> ScanManaged()
    {
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var engineDir = Path.Combine(paths.BinDirectory, engine.Metadata().Id);
            if (!Directory.Exists(engineDir)) continue;
            foreach (var versionDir in SafeEnumerateDirectories(engineDir))
            {
                if (Inspect(engine, versionDir, BinarySource.ManagedDownload, Path.GetFileName(versionDir)) is { } binary)
                    yield return binary;
            }
        }
    }

    /// <summary>
    /// Scoop apps under <paramref name="scoopRoot"/>. The <c>current</c> junction is resolved to the versioned
    /// directory and that path is what instances store: a later <c>scoop update</c> must not silently move an
    /// existing data directory to a new major version (PostgreSQL and MySQL data files are not compatible across them).
    /// </summary>
    public IEnumerable<InstalledBinary> ScanScoop(string scoopRoot)
    {
        var apps = Path.Combine(scoopRoot, "apps");
        if (!Directory.Exists(apps)) yield break;
        foreach (var appDir in SafeEnumerateDirectories(apps))
        {
            var appName = Path.GetFileName(appDir);
            if (DatabaseEngineTypeExtensions.MatchScoopApp(appName) is not { } engine) continue;
            var current = Path.Combine(appDir, "current");
            if (!Directory.Exists(current)) continue;
            var resolved = ResolveLink(current);
            var version = ReadScoopManifestVersion(resolved) ?? Path.GetFileName(resolved);
            if (Inspect(engine, resolved, BinarySource.Scoop, version) is { } binary)
                yield return binary with { PackageName = appName };
        }
    }

    /// <summary>
    /// Database servers in a folder the user picked: an extracted ZIP root, or its <c>bin</c> folder.
    /// MySQL and MariaDB both ship <c>mysqld.exe</c>, so ambiguous folders are told apart by <c>--version</c>.
    /// </summary>
    public async Task<List<InstalledBinary>> DetectAsync(string directory, CancellationToken cancellationToken = default)
    {
        var results = new List<InstalledBinary>();
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return results;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Path.GetFileName(root).Equals("bin", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(root) is { } parent)
            root = parent;

        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var meta = engine.Metadata();
            var server = FindExecutable(meta.ServerExecutables, root);
            if (server is null) continue;

            // Windows Redis ports don't exit after --version (tporadowski) or print nothing to a pipe (redis-cli),
            // so the Redis family is versioned from the PE version resource without running anything.
            var output = engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey
                ? null
                : await RunVersionAsync(server, cancellationToken).ConfigureAwait(false);
            if (engine is DatabaseEngineType.MySql or DatabaseEngineType.MariaDb)
            {
                // A usable --version banner decides; without one (timeout, unrunnable), MariaDB-only executable
                // names or the folder name do. MariaDB folders can also contain a mysqld.exe.
                var isMariaDb = output is not null && ExtractVersion(output) is not null
                    ? output.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
                    : FindExecutable([@"bin\mariadbd.exe", @"bin\mariadb.exe"], root) is not null ||
                      Path.GetFileName(root).Contains("mariadb", StringComparison.OrdinalIgnoreCase);
                if (isMariaDb != (engine == DatabaseEngineType.MariaDb)) continue;
            }
            if (engine == DatabaseEngineType.Redis && FindExecutable(DatabaseEngineType.Valkey.Metadata().ServerExecutables, root) is not null) continue;

            var version = (output is null ? null : ExtractVersion(output)) ?? ReadFileVersion(server) ?? FallbackVersion(root);
            results.Add(new InstalledBinary
            {
                Engine = engine,
                Version = version,
                Source = BinarySource.Custom,
                RootDirectory = root,
                ServerBinaryPath = server,
                ClientBinaryPath = FindExecutable(meta.ClientExecutables, root),
            });
        }
        return results;
    }

    private static InstalledBinary? Inspect(DatabaseEngineType engine, string root, BinarySource source, string version)
    {
        var meta = engine.Metadata();
        var server = FindExecutable(meta.ServerExecutables, root);
        if (server is null) return null;
        return new InstalledBinary
        {
            Engine = engine,
            Version = version,
            Source = source,
            RootDirectory = root,
            ServerBinaryPath = server,
            ClientBinaryPath = FindExecutable(meta.ClientExecutables, root),
        };
    }

    /// <summary>
    /// The version in a <c>--version</c> banner, skipping the executable path some servers print first
    /// (<c>C:\mysql-8.4.3-winx64\bin\mysqld.exe  Ver 8.4.3 for Win64</c>).
    /// </summary>
    public static string? ExtractVersion(string output)
    {
        var text = output;
        var firstLineEnd = text.IndexOfAny(['\r', '\n']);
        var firstLine = firstLineEnd < 0 ? text : text[..firstLineEnd];
        var exe = firstLine.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe >= 0) text = text[(exe + 4)..];
        var match = VersionPattern().Match(text);
        return match.Success ? match.Value : null;
    }

    public static string? ReadScoopManifestVersion(string appVersionDirectory)
    {
        var manifest = Path.Combine(appVersionDirectory, "manifest.json");
        try
        {
            if (!File.Exists(manifest)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(manifest));
            return doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private async Task<string?> RunVersionAsync(string executable, CancellationToken cancellationToken)
    {
        (string, DateTime, long)? key = null;
        try
        {
            var info = new FileInfo(executable);
            key = (info.FullName.ToUpperInvariant(), info.LastWriteTimeUtc, info.Length);
            if (_versionCache.TryGetValue(key.Value, out var cached)) return cached;
        }
        catch (IOException) { }

        try
        {
            var result = await ProcessRunner.RunAsync(new CommandSpec(executable, ["--version"]), TimeSpan.FromSeconds(8), cancellationToken).ConfigureAwait(false);
            if (result.TimedOut) return null;
            if (key is not null) _versionCache[key.Value] = result.Output;
            return result.Output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    /// <summary>The PE product version (<c>8.4.3.0</c> → <c>8.4.3</c>), or null if the executable has none.</summary>
    public static string? ReadFileVersion(string executable)
    {
        try
        {
            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(executable);
            var raw = info.ProductVersion ?? info.FileVersion;
            if (string.IsNullOrWhiteSpace(raw) || ExtractVersion(raw) is not { } version) return null;
            var parts = version.Split('.');
            return parts.Length == 4 && parts[3] == "0" ? string.Join('.', parts[..3]) : version;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A version from the folder name (<c>redis-x64-5.0.14.1</c> → <c>5.0.14.1</c>), else its first number.</summary>
    public static string FallbackVersion(string root)
    {
        var name = Path.GetFileName(root);
        if (ExtractVersion(name) is { } version) return version;
        var parts = SemanticVersion.ExtractNumericComponents(name);
        return parts.Count > 0 ? string.Join('.', parts.Take(3)) : "0.0.0";
    }

    public static string? FindExecutable(IEnumerable<string> relativePaths, string root) =>
        relativePaths.Select(rel => Path.Combine(root, rel)).FirstOrDefault(File.Exists);

    private static string ResolveLink(string path)
    {
        try
        {
            return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? path;
        }
        catch (IOException)
        {
            return path;
        }
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        try
        {
            return Directory.GetDirectories(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [GeneratedRegex(@"(?<![0-9.])\d+(?:\.\d+){1,3}(?![0-9])")]
    private static partial Regex VersionPattern();
}
