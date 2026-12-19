using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

public sealed record ScoopPackage(Product Product, string Name, string Bucket, string Label, string Subtitle, bool Recommended = false)
{
    public DatabaseEngineType? Engine => Product.Engine;
    public RuntimeType? Runtime => Product.Runtime;
    public string DisplayName => Label == Name ? Name : $"{Product.DisplayName} {Label}";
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
        // PHP: every package of the versions bucket is thread safe, as is "php"; only the newest also comes as NTS.
        new(RuntimeType.Php, "php", "main", "最新版", "官方最新版本（Thread Safe）", Recommended: true),
        new(RuntimeType.Php, "php-nts", "main", "最新版（NTS）", "官方最新版本，非執行緒安全建置，只在命令列使用時略快"),
        new(RuntimeType.Php, "php85", "versions", "8.5", "PHP 8.5 系列"),
        new(RuntimeType.Php, "php84", "versions", "8.4", "PHP 8.4 系列"),
        new(RuntimeType.Php, "php83", "versions", "8.3", "PHP 8.3 系列"),
        new(RuntimeType.Php, "php82", "versions", "8.2", "PHP 8.2 系列"),
        new(RuntimeType.Php, "php81", "versions", "8.1", "相容舊專案的 8.1 系列（已停止維護）"),
        new(RuntimeType.Php, "php74", "versions", "7.4", "相容舊專案的 7.4 系列（已停止維護）"),
        new(RuntimeType.Node, "nodejs-lts", "main", "LTS", "官方長期支援版本", Recommended: true),
        new(RuntimeType.Node, "nodejs", "main", "最新版", "官方 Current 版本"),
        new(RuntimeType.Node, "nodejs24", "versions", "24", "Node.js 24 系列"),
        new(RuntimeType.Node, "nodejs22", "versions", "22", "Node.js 22 系列"),
        new(RuntimeType.Node, "nodejs20", "versions", "20", "相容舊專案的 20 系列（已停止維護）"),
    ];

    public static IEnumerable<ScoopPackage> For(DatabaseEngineType engine) => All.Where(p => p.Engine == engine);
    public static IEnumerable<ScoopPackage> For(RuntimeType runtime) => All.Where(p => p.Runtime == runtime);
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
        // A Scoop removed with its persisted data kept leaves only persist: nothing to scan.
        return new[] { ScoopCli.UserRoot(), global }.Where(r => Directory.Exists(Path.Combine(r, "apps"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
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

    public IEnumerable<InstalledBinary> ScanScoop(string scoopRoot) => ScanScoop(FinishedScoopApps<DatabaseEngineType>(scoopRoot, DatabaseEngineTypeExtensions.MatchScoopApp));

    private IEnumerable<InstalledBinary> ScanScoop(List<(string App, DatabaseEngineType Kind, string Directory)> apps)
    {
        foreach (var (app, engine, dir) in apps)
        {
            var version = ReadScoopManifestVersionCached(dir) ?? Path.GetFileName(dir);
            if (Inspect(engine, dir, BinarySource.Scoop, version) is { } b) yield return b with { PackageName = app };
        }
    }

    /// <summary>
    /// Apps of one kind (database engines or runtimes) Scoop finished installing, with the version folder their
    /// "current" link points to. An app whose install failed keeps its folder and link but has no manifest
    /// (<see cref="ScoopCli.ManifestPath"/>), so it is left out until Scoop installs it again.
    /// </summary>
    private static List<(string App, T Kind, string Directory)> FinishedScoopApps<T>(string scoopRoot, Func<string?, T?> match) where T : struct
    {
        List<(string, T, string)> found = [];
        foreach (var appDir in SafeDirs(Path.Combine(scoopRoot, "apps")))
        {
            var app = Path.GetFileName(appDir);
            if (match(app) is not { } kind) continue;
            var current = Path.Combine(appDir, "current");
            if (ScoopCli.ManifestPath(current) is not null) found.Add((app, kind, ResolveLink(current)));
        }
        return found;
    }

    private IReadOnlyList<InstalledBinary> ScanScoopCached(string scoopRoot)
    {
        var apps = Path.Combine(scoopRoot, "apps");
        if (!Directory.Exists(apps)) return [];
        // Keyed on which apps are installed and the versions they point to: an install, a repaired one or a
        // `scoop update` finishes inside apps\<app>, which leaves the time of the apps folder itself unchanged.
        var finished = FinishedScoopApps<DatabaseEngineType>(scoopRoot, DatabaseEngineTypeExtensions.MatchScoopApp);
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
        if (CustomRoot(directory) is not { } root) return results;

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

    /// <summary>PHP and Node.js: KuraTako's own downloads, then each Scoop root, then the custom folders.</summary>
    public List<InstalledRuntime> ScanRuntimes(IReadOnlyList<string> scoopRoots, IReadOnlyList<string> customDirectories)
    {
        List<InstalledRuntime> results = [.. ScanManagedRuntimes()];
        foreach (var root in scoopRoots) results.AddRange(ScanScoopRuntimes(root));
        foreach (var directory in customDirectories) results.AddRange(DetectRuntimes(directory));
        return results
            .DistinctBy(r => (r.Runtime, NormalizeKey(r.ExecutablePath)))
            .OrderBy(r => r.Runtime).ThenByDescending(r => r.SemanticVersion).ThenBy(r => r.Source).ToList();
    }

    public IEnumerable<InstalledRuntime> ScanManagedRuntimes()
    {
        if (!Directory.Exists(paths.BinDirectory)) yield break;
        foreach (var runtime in Enum.GetValues<RuntimeType>())
        {
            var dir = Path.Combine(paths.BinDirectory, runtime.Metadata().Id);
            if (!Directory.Exists(dir)) continue;
            // The folder is named after the version, with "-nts" for PHP's NTS build: the version comes from the executable.
            foreach (var v in SafeDirs(dir))
                if (InspectRuntime(runtime, v, BinarySource.ManagedDownload, null) is { } r) yield return r;
        }
    }

    public IEnumerable<InstalledRuntime> ScanScoopRuntimes(string scoopRoot)
    {
        foreach (var (app, runtime, dir) in FinishedScoopApps<RuntimeType>(scoopRoot, RuntimeTypeExtensions.MatchScoopApp))
            if (InspectRuntime(runtime, dir, BinarySource.Scoop, ReadScoopManifestVersionCached(dir)) is { } r) yield return r with { PackageName = app };
    }

    /// <summary>
    /// PHP and Node.js in a folder the user added. Nothing is run (a PHP missing its Visual C++ runtime would make
    /// Windows show an error dialog): the version comes from the executable's version resource, then the folder name.
    /// </summary>
    public static List<InstalledRuntime> DetectRuntimes(string directory) =>
        CustomRoot(directory) is { } root
            ? Enum.GetValues<RuntimeType>().Select(r => InspectRuntime(r, root, BinarySource.Custom, null)).OfType<InstalledRuntime>().ToList()
            : [];

    private static InstalledRuntime? InspectRuntime(RuntimeType runtime, string root, BinarySource source, string? version)
    {
        var exe = Path.Combine(root, runtime.Metadata().Executable);
        if (!File.Exists(exe)) return null;
        return new InstalledRuntime
        {
            Runtime = runtime, Version = version ?? ReadFileVersion(exe) ?? FallbackVersion(root), Source = source,
            RootDirectory = root, ExecutablePath = exe,
            Build = runtime == RuntimeType.Php ? PhpBuild(root) : null,
            Architecture = ReadPeArchitecture(exe),
        };
    }

    /// <summary>
    /// <c>TS</c> or <c>NTS</c>, from the core DLL a PHP build ships next to php.exe: <c>php8ts.dll</c> (<c>php7ts.dll</c>,
    /// ...) is thread safe, <c>php8.dll</c> is not. Null when neither is there.
    /// </summary>
    public static string? PhpBuild(string root)
    {
        string? build = null;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "php*.dll"))
            {
                var match = PhpCoreDllPattern().Match(Path.GetFileName(file));
                if (!match.Success) continue;
                if (match.Groups[1].Success) return "TS";
                build = "NTS";
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return build;
    }

    /// <summary>The machine type in an executable's PE header, without running it.</summary>
    public static System.Runtime.InteropServices.Architecture? ReadPeArchitecture(string executable)
    {
        try
        {
            using var file = File.OpenRead(executable);
            Span<byte> dos = stackalloc byte[64];
            if (file.ReadAtLeast(dos, dos.Length, throwOnEndOfStream: false) < dos.Length || dos[0] != 'M' || dos[1] != 'Z') return null;
            var offset = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
            if (offset < dos.Length || offset > file.Length - 6) return null;
            file.Position = offset;
            Span<byte> pe = stackalloc byte[6];
            if (file.ReadAtLeast(pe, pe.Length, throwOnEndOfStream: false) < pe.Length || !pe[..4].SequenceEqual("PE\0\0"u8)) return null;
            return System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) switch
            {
                0x8664 => System.Runtime.InteropServices.Architecture.X64,
                0x014C => System.Runtime.InteropServices.Architecture.X86,
                0xAA64 => System.Runtime.InteropServices.Architecture.Arm64,
                _ => null,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The root of a folder the user added: picking its <c>bin</c> subfolder means the folder above it.</summary>
    private static string? CustomRoot(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return Path.GetFileName(root).Equals("bin", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(root) is { } parent ? parent : root;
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

    [GeneratedRegex(@"^php\d+(ts)?\.dll$", RegexOptions.IgnoreCase)]
    private static partial Regex PhpCoreDllPattern();
}
