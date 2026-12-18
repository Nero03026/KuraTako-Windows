using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

public sealed record ScoopPackage(DatabaseEngineType Engine, string Name, string Bucket, string Label, string Subtitle, bool Recommended = false)
{
    public string DisplayName => Label == Name ? Name : $"{Engine.DisplayName()} {Label}";
    public string InstallCommand => Bucket == "main" ? $"scoop install {Name}" : $"scoop bucket add {Bucket}; scoop install {Bucket}/{Name}";
}

public static class ScoopCatalog
{
    public const string InstallScoopCommand = "Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser; Invoke-RestMethod -Uri https://get.scoop.sh | Invoke-Expression";

    public static IReadOnlyList<ScoopPackage> All { get; } =
    [
        new(DatabaseEngineType.MySql, "mysql-lts", "main", "LTS", "官方長期支援版本", Recommended: true),
        new(DatabaseEngineType.MySql, "mysql", "main", "最新創新版", "官方 Innovation 主線版本"),
        new(DatabaseEngineType.MySql, "mysql57", "versions", "5.7", "相容舊專案的 5.7 系列（已停止維護）"),
        new(DatabaseEngineType.MariaDb, "mariadb", "main", "最新穩定版", "官方最新穩定版本", Recommended: true),
        new(DatabaseEngineType.PostgreSql, "postgresql", "main", "最新版", "官方最新主要版本", Recommended: true),
        new(DatabaseEngineType.PostgreSql, "postgresql17", "versions", "17", "PostgreSQL 17 系列"),
        new(DatabaseEngineType.PostgreSql, "postgresql16", "versions", "16", "PostgreSQL 16 系列"),
        new(DatabaseEngineType.PostgreSql, "postgresql15", "versions", "15", "PostgreSQL 15 系列"),
        new(DatabaseEngineType.MongoDb, "mongodb", "main", "最新穩定版", "官方 Community Server", Recommended: true),
        new(DatabaseEngineType.MongoDb, "mongosh", "extras", "mongosh", "MongoDB 命令列工具，供「開啟 CLI」使用"),
        new(DatabaseEngineType.Redis, "redis", "main", "最新版", "redis-windows 社群編譯的原生 Windows 版本", Recommended: true),
        new(DatabaseEngineType.Memcached, "memcached", "main", "1.6.x", "社群編譯的原生 Windows 版本", Recommended: true),
    ];

    public static IEnumerable<ScoopPackage> For(DatabaseEngineType engine) => All.Where(p => p.Engine == engine);
}

public static class StandaloneClients
{
    private static readonly Dictionary<DatabaseEngineType, (string ScoopApp, string Executable)> Clients = new()
    {
        [DatabaseEngineType.MongoDb] = ("mongosh", "mongosh.exe"),
    };

    public static string? Find(DatabaseEngineType engine, IEnumerable<string>? scoopRoots = null, string? pathVariable = null)
    {
        if (!Clients.TryGetValue(engine, out var c)) return null;
        var fromScoop = (scoopRoots ?? BinaryScanner.DefaultScoopRoots())
            .Select(r => Path.Combine(r, "apps", c.ScoopApp, "current"))
            .Where(current => ScoopCli.ManifestPath(current) is not null)
            .Select(current => Path.Combine(current, "bin", c.Executable));
        var fromPath = (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, c.Executable));
        return fromScoop.Concat(fromPath).FirstOrDefault(File.Exists);
    }
}

public sealed partial class BinaryScanner(StoragePaths paths)
{
    private readonly ConcurrentDictionary<(string Path, DateTime Modified, long Size), string> _versionCache = new();
    private readonly ConcurrentDictionary<(string Path, DateTime Modified, long Size), string?> _manifestCache = new();
    private readonly ConcurrentDictionary<string, (string Finished, List<InstalledBinary> Binaries)> _scoopCache = new(StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> DefaultScoopRoots()
    {
        var global = Environment.GetEnvironmentVariable("SCOOP_GLOBAL") is { Length: > 0 } g
            ? g : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop");
        return new[] { ScoopCli.UserRoot(), global }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<InstalledBinary>> ScanAsync(IReadOnlyList<string> scoopRoots, IReadOnlyList<string> customDirectories, CancellationToken ct = default)
    {
        List<InstalledBinary> results = [.. ScanManaged()];
        foreach (var root in scoopRoots) results.AddRange(ScanScoopCached(root));
        if (customDirectories.Count > 0)
            foreach (var batch in await Task.WhenAll(customDirectories.Select(d => DetectAsync(d, ct))).ConfigureAwait(false))
                results.AddRange(batch);

        return results
            .DistinctBy(b => (b.Engine, NormalizeKey(b.ServerBinaryPath)))
            .OrderBy(b => b.Engine).ThenByDescending(b => b.SemanticVersion).ThenBy(b => b.Source).ToList();
    }

    public IEnumerable<InstalledBinary> ScanManaged()
    {
        if (!Directory.Exists(paths.BinDirectory)) yield break;
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var dir = Path.Combine(paths.BinDirectory, engine.Metadata().Id);
            if (!Directory.Exists(dir)) continue;
            foreach (var v in SafeDirs(dir))
                if (Inspect(engine, v, BinarySource.ManagedDownload, Path.GetFileName(v)) is { } b) yield return b;
        }
    }

    public IEnumerable<InstalledBinary> ScanScoop(string scoopRoot) => ScanScoop(FinishedScoopApps(scoopRoot));

    private IEnumerable<InstalledBinary> ScanScoop(List<(string App, DatabaseEngineType Engine, string Directory)> apps)
    {
        foreach (var (app, engine, dir) in apps)
        {
            var version = ReadScoopManifestVersionCached(dir) ?? Path.GetFileName(dir);
            if (Inspect(engine, dir, BinarySource.Scoop, version) is { } b) yield return b with { PackageName = app };
        }
    }

    /// <summary>
    /// Database apps Scoop finished installing, with the version folder their "current" link points to. An app whose
    /// install failed keeps its folder and link but has no manifest (<see cref="ScoopCli.ManifestPath"/>), so it is left
    /// out until Scoop installs it again.
    /// </summary>
    private static List<(string App, DatabaseEngineType Engine, string Directory)> FinishedScoopApps(string scoopRoot)
    {
        List<(string, DatabaseEngineType, string)> found = [];
        foreach (var appDir in SafeDirs(Path.Combine(scoopRoot, "apps")))
        {
            var app = Path.GetFileName(appDir);
            if (DatabaseEngineTypeExtensions.MatchScoopApp(app) is not { } engine) continue;
            var current = Path.Combine(appDir, "current");
            if (ScoopCli.ManifestPath(current) is not null) found.Add((app, engine, ResolveLink(current)));
        }
        return found;
    }

    private IReadOnlyList<InstalledBinary> ScanScoopCached(string scoopRoot)
    {
        var apps = Path.Combine(scoopRoot, "apps");
        if (!Directory.Exists(apps)) return [];
        // Keyed on which apps are installed and the versions they point to: an install, a repaired one or a
        // `scoop update` finishes inside apps\<app>, which leaves the time of the apps folder itself unchanged.
        var finished = FinishedScoopApps(scoopRoot);
        var fingerprint = string.Join('|', finished.Select(a => $"{a.App}={a.Directory}"));
        var key = NormalizeKey(apps);
        if (_scoopCache.TryGetValue(key, out var cached) && cached.Finished == fingerprint && cached.Binaries.TrueForAll(b => File.Exists(b.ServerBinaryPath)))
            return cached.Binaries;
        var list = ScanScoop(finished).ToList();
        _scoopCache[key] = (fingerprint, list);
        return list;
    }

    public async Task<List<InstalledBinary>> DetectAsync(string directory, CancellationToken ct = default)
    {
        List<InstalledBinary> results = [];
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return results;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        if (Path.GetFileName(root).Equals("bin", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(root) is { } parent) root = parent;

        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var meta = engine.Metadata();
            if (FindExecutable(meta.ServerExecutables, root) is not { } server) continue;
            var output = engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey ? null : await RunVersionAsync(server, ct).ConfigureAwait(false);
            if (engine is DatabaseEngineType.MySql or DatabaseEngineType.MariaDb)
            {
                var isMaria = output is not null && ExtractVersion(output) is not null
                    ? output.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
                    : FindExecutable([@"bin\mariadbd.exe", @"bin\mariadb.exe"], root) is not null || Path.GetFileName(root).Contains("mariadb", StringComparison.OrdinalIgnoreCase);
                if (isMaria != (engine == DatabaseEngineType.MariaDb)) continue;
            }
            if (engine == DatabaseEngineType.Redis && FindExecutable(DatabaseEngineType.Valkey.Metadata().ServerExecutables, root) is not null) continue;

            var version = (output is null ? null : ExtractVersion(output)) ?? ReadFileVersion(server) ?? FallbackVersion(root);
            results.Add(new InstalledBinary { Engine = engine, Version = version, Source = BinarySource.Custom, RootDirectory = root, ServerBinaryPath = server, ClientBinaryPath = FindExecutable(meta.ClientExecutables, root) });
        }
        return results;
    }

    private static InstalledBinary? Inspect(DatabaseEngineType engine, string root, BinarySource source, string version)
    {
        var meta = engine.Metadata();
        return FindExecutable(meta.ServerExecutables, root) is { } server
            ? new InstalledBinary { Engine = engine, Version = version, Source = source, RootDirectory = root, ServerBinaryPath = server, ClientBinaryPath = FindExecutable(meta.ClientExecutables, root) }
            : null;
    }

    public static string? ExtractVersion(string output)
    {
        var span = output.AsSpan();
        var nl = span.IndexOfAny('\r', '\n');
        var exe = (nl < 0 ? span : span[..nl]).IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        var match = VersionPattern().Match(exe >= 0 ? output[(exe + 4)..] : output);
        return match.Success ? match.Value : null;
    }

    public static string? ReadScoopManifestVersion(string dir)
    {
        var path = ScoopCli.ManifestPath(dir);
        try { return path is not null ? ParseManifestVersion(File.ReadAllBytes(path)) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private string? ReadScoopManifestVersionCached(string dir)
    {
        if (ScoopCli.ManifestPath(dir) is not { } path) return null;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            var key = (info.FullName.ToUpperInvariant(), info.LastWriteTimeUtc, info.Length);
            return _manifestCache.TryGetValue(key, out var v) ? v : (_manifestCache[key] = ParseManifestVersion(File.ReadAllBytes(path)));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static string? ParseManifestVersion(byte[] utf8)
    {
        var span = utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? utf8.AsSpan(3) : utf8.AsSpan();
        var reader = new Utf8JsonReader(span);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) continue;
            var match = reader.ValueTextEquals("version"u8);
            if (!reader.Read()) return null;
            if (match) return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            reader.Skip();
        }
        return null;
    }

    private async Task<string?> RunVersionAsync(string exe, CancellationToken ct)
    {
        (string, DateTime, long)? key = null;
        try { var info = new FileInfo(exe); key = (info.FullName.ToUpperInvariant(), info.LastWriteTimeUtc, info.Length); if (_versionCache.TryGetValue(key.Value, out var c)) return c; } catch (IOException) { }
        try
        {
            var res = await ProcessRunner.RunAsync(new(exe, ["--version"]), TimeSpan.FromSeconds(8), ct).ConfigureAwait(false);
            if (res.TimedOut) return null;
            if (key is not null) _versionCache[key.Value] = res.Output;
            return res.Output;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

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
        try { var info = new DirectoryInfo(path); return info.Attributes.HasFlag(FileAttributes.ReparsePoint) ? info.ResolveLinkTarget(true)?.FullName ?? path : path; }
        catch (IOException) { return path; }
    }

    private static string NormalizeKey(string path) { try { return Path.GetFullPath(path).ToUpperInvariant(); } catch { return path.ToUpperInvariant(); } }
    private static IEnumerable<string> SafeDirs(string path) { try { return Directory.GetDirectories(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }

    [GeneratedRegex(@"(?<![0-9.])\d+(?:\.\d+){1,3}(?![0-9])")]
    private static partial Regex VersionPattern();
}
