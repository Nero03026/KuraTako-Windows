using System.Text.Json.Serialization;

namespace KuraTako.Core.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DatabaseEngineType>))]
public enum DatabaseEngineType
{
    [JsonStringEnumMemberName("mysql")] MySql,
    [JsonStringEnumMemberName("mariadb")] MariaDb,
    [JsonStringEnumMemberName("postgresql")] PostgreSql,
    [JsonStringEnumMemberName("redis")] Redis,
    [JsonStringEnumMemberName("valkey")] Valkey,
    [JsonStringEnumMemberName("mongodb")] MongoDb,
    [JsonStringEnumMemberName("memcached")] Memcached,
}

public sealed record EngineMetadata(
    string Id, string DisplayName, int DefaultPort, string? DefaultUsername, string Category,
    string ConfigFileName, string AccentColorHex, IReadOnlyList<string> ServerExecutables,
    IReadOnlyList<string> ClientExecutables, string ScoopApp);

public static class DatabaseEngineTypeExtensions
{
    private static readonly EngineMetadata[] All =
    [
        new("mysql", "MySQL", 3306, "root", "關聯式資料庫 (SQL)", "my.ini", "#0A84FF", [@"bin\mysqld.exe"], [@"bin\mysql.exe"], "mysql"),
        new("mariadb", "MariaDB", 3306, "root", "關聯式資料庫 (SQL)", "my.ini", "#30B0C7", [@"bin\mariadbd.exe", @"bin\mysqld.exe"], [@"bin\mariadb.exe", @"bin\mysql.exe"], "mariadb"),
        new("postgresql", "PostgreSQL", 5432, "postgres", "關聯式資料庫 (SQL)", "postgresql.conf", "#5E5CE6", [@"bin\postgres.exe"], [@"bin\psql.exe"], "postgresql"),
        new("redis", "Redis", 6379, null, "記憶體快取 (Key-Value)", "redis.conf", "#FF3B30", ["redis-server.exe", @"bin\redis-server.exe"], ["redis-cli.exe", @"bin\redis-cli.exe"], "redis"),
        new("valkey", "Valkey", 6379, null, "記憶體快取 (Key-Value)", "valkey.conf", "#FF9500", ["valkey-server.exe", @"bin\valkey-server.exe"], ["valkey-cli.exe", @"bin\valkey-cli.exe", "redis-cli.exe"], "valkey"),
        new("mongodb", "MongoDB", 27017, null, "文件型資料庫 (NoSQL)", "mongod.conf", "#34C759", [@"bin\mongod.exe"], [@"bin\mongosh.exe"], "mongodb"),
        new("memcached", "Memcached", 11211, null, "記憶體快取 (Key-Value)", "memcached.args", "#AF52DE", ["memcached.exe", @"bin\memcached.exe"], [], "memcached"),
    ];

    public static EngineMetadata Metadata(this DatabaseEngineType engine) =>
        (uint)engine < (uint)All.Length ? All[(int)engine] : throw new ArgumentOutOfRangeException(nameof(engine), engine, null);

    public static string DisplayName(this DatabaseEngineType engine) => engine.Metadata().DisplayName;
    public static int DefaultPort(this DatabaseEngineType engine) => engine.Metadata().DefaultPort;

    public static DatabaseEngineType? MatchScoopApp(string? appName)
    {
        if (string.IsNullOrEmpty(appName)) return null;
        var span = appName.AsSpan();
        for (var i = 0; i < All.Length; i++)
        {
            var prefix = All[i].ScoopApp;
            if (!span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = span[prefix.Length..];
            if (suffix.IsEmpty || suffix.Equals("-lts", StringComparison.OrdinalIgnoreCase) ||
                suffix.Equals("-rc", StringComparison.OrdinalIgnoreCase) || !suffix.ContainsAnyExceptInRange('0', '9'))
                return (DatabaseEngineType)i;
        }
        return null;
    }
}

/// <summary>
/// A language runtime KuraTako manages versions of. Unlike a <see cref="DatabaseEngineType"/> it has no instances:
/// no port, data directory or process to start and stop.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<RuntimeType>))]
public enum RuntimeType
{
    [JsonStringEnumMemberName("php")] Php,
    [JsonStringEnumMemberName("node")] Node,
}

/// <param name="Executable">Relative to the version's root folder, the same in Scoop, the official ZIP and Laragon.</param>
/// <param name="ScoopApp">Base name of the Scoop packages (<c>php84</c>, <c>nodejs-lts</c>).</param>
/// <param name="ScoopTag">Variant suffix the packages may carry after the version digits (<c>php86-nts</c>, <c>nodejs-lts</c>).</param>
public sealed record RuntimeMetadata(string Id, string DisplayName, string AccentColorHex, string Executable, string ScoopApp, string ScoopTag);

public static class RuntimeTypeExtensions
{
    private static readonly RuntimeMetadata[] All =
    [
        new("php", "PHP", "#777BB4", "php.exe", "php", "-nts"),
        new("node", "Node.js", "#5FA04E", "node.exe", "nodejs", "-lts"),
    ];

    public static RuntimeMetadata Metadata(this RuntimeType runtime) =>
        (uint)runtime < (uint)All.Length ? All[(int)runtime] : throw new ArgumentOutOfRangeException(nameof(runtime), runtime, null);

    public static string DisplayName(this RuntimeType runtime) => runtime.Metadata().DisplayName;

    /// <summary>
    /// The runtime a Scoop package installs: the base name, optionally followed by version digits and then the
    /// runtime's variant tag (<c>php</c>, <c>php84</c>, <c>php-nts</c>, <c>php86-nts</c>; <c>nodejs22</c>, <c>nodejs-lts</c>).
    /// Extensions and tools sharing the prefix (<c>php84-xdebug</c>, <c>phpstorm</c>, <c>nodejs-nightly</c>) are not runtimes.
    /// </summary>
    public static RuntimeType? MatchScoopApp(string? appName)
    {
        if (string.IsNullOrEmpty(appName)) return null;
        var span = appName.AsSpan();
        for (var i = 0; i < All.Length; i++)
        {
            var meta = All[i];
            if (!span.StartsWith(meta.ScoopApp, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = span[meta.ScoopApp.Length..];
            if (suffix.EndsWith(meta.ScoopTag, StringComparison.OrdinalIgnoreCase)) suffix = suffix[..^meta.ScoopTag.Length];
            if (!suffix.ContainsAnyExceptInRange('0', '9')) return (RuntimeType)i;
        }
        return null;
    }
}

/// <summary>What a Scoop package of the catalog installs: a database engine or a runtime.</summary>
public readonly record struct Product
{
    private Product(DatabaseEngineType? engine, RuntimeType? runtime) { Engine = engine; Runtime = runtime; }

    public DatabaseEngineType? Engine { get; }
    public RuntimeType? Runtime { get; }
    public string DisplayName => Runtime?.DisplayName() ?? Engine?.DisplayName() ?? string.Empty;

    public static implicit operator Product(DatabaseEngineType engine) => new(engine, null);
    public static implicit operator Product(RuntimeType runtime) => new(null, runtime);
    public override string ToString() => DisplayName;
}

[JsonConverter(typeof(JsonStringEnumConverter<BinarySource>))]
public enum BinarySource
{
    [JsonStringEnumMemberName("scoop")] Scoop,
    [JsonStringEnumMemberName("managedDownload")] ManagedDownload,
    [JsonStringEnumMemberName("custom")] Custom,
}

public static class BinarySourceExtensions
{
    public static string BadgeTitle(this BinarySource source) => source switch
    {
        BinarySource.Scoop => "Scoop",
        BinarySource.ManagedDownload => "KuraTako",
        BinarySource.Custom => "自訂路徑",
        _ => source.ToString(),
    };
}

public sealed record InstalledBinary
{
    public required DatabaseEngineType Engine { get; init; }
    public required string Version { get; init; }
    public required BinarySource Source { get; init; }
    public required string RootDirectory { get; init; }
    public required string ServerBinaryPath { get; init; }
    public string? ClientBinaryPath { get; init; }
    public string? PackageName { get; init; }
    public SemanticVersion SemanticVersion => new(Version);
}

/// <summary>A version of PHP or Node.js found on this computer.</summary>
public sealed record InstalledRuntime
{
    public required RuntimeType Runtime { get; init; }
    public required string Version { get; init; }
    public required BinarySource Source { get; init; }
    public required string RootDirectory { get; init; }
    public required string ExecutablePath { get; init; }
    public string? PackageName { get; init; }
    /// <summary>PHP only: <c>TS</c> (thread safe) or <c>NTS</c>, from the DLL the build ships (<c>php8ts.dll</c> or <c>php8.dll</c>).</summary>
    public string? Build { get; init; }
    /// <summary>From the executable's PE header; null when it can't be read.</summary>
    public System.Runtime.InteropServices.Architecture? Architecture { get; init; }
    public SemanticVersion SemanticVersion => new(Version);
    public string DisplayName => $"{Runtime.DisplayName()} {Version}";
}

[JsonConverter(typeof(JsonStringEnumConverter<QuitBehavior>))]
public enum QuitBehavior
{
    [JsonStringEnumMemberName("stopAll")] StopAll,
    [JsonStringEnumMemberName("keepRunning")] KeepRunning,
}

public enum InstanceStatus { Stopped, Starting, Running, Stopping, Error }

public static class InstanceStatusExtensions
{
    public static string Label(this InstanceStatus status) => status switch
    {
        InstanceStatus.Stopped => "已停止",
        InstanceStatus.Starting => "啟動中…",
        InstanceStatus.Running => "運行中",
        InstanceStatus.Stopping => "停止中…",
        InstanceStatus.Error => "錯誤",
        _ => status.ToString(),
    };

    public static bool IsActive(this InstanceStatus status) => status is InstanceStatus.Running or InstanceStatus.Starting;
}

public sealed record InstanceOptions
{
    public string? Username { get; init; }
    public string? Password { get; init; }
    public bool AutoStart { get; init; }
    public bool EnableReplicaSet { get; init; }
    public bool EnableAof { get; init; } = true;
    public int MemoryLimitMb { get; init; } = 128;
    public bool LockCustomConfig { get; init; }
}

public sealed record DatabaseInstance
{
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public required DatabaseEngineType Engine { get; init; }
    public required string Version { get; init; }
    public required BinarySource BinarySource { get; init; }
    public required string BinaryRootPath { get; init; }
    public required string ServerBinaryPath { get; init; }
    public string? ClientBinaryPath { get; init; }
    public required int Port { get; init; }
    public InstanceOptions Options { get; init; } = new();
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    [JsonIgnore] public SemanticVersion SemanticVersion => new(Version);
}

public sealed record AppSettings
{
    public string? CustomDataDirectory { get; init; }
    public string? ManifestUrl { get; init; }
    public string PreferredTerminal { get; init; } = "wt.exe";
    public string? PreferredDbClient { get; init; }
    public QuitBehavior QuitBehavior { get; init; } = QuitBehavior.StopAll;
    public bool AutoScanScoop { get; init; } = true;
    public bool PromptInstallScoop { get; init; } = true;
    /// <summary>Closing the main window hides it to the notification area; the databases and the app keep running.</summary>
    public bool CloseToTray { get; init; } = true;
    /// <summary>Whether the one-time notice that KuraTako is still running in the notification area was shown.</summary>
    public bool TrayHintShown { get; init; }
    public IReadOnlyList<string> CustomBinaryDirectories { get; init; } = [];
    /// <summary>Folders a project terminal was opened in, most recent first (<see cref="RecentProjects"/>).</summary>
    public IReadOnlyList<string> RecentProjectFolders { get; init; } = [];
}

public static class RecentProjects
{
    public const int Limit = 5;

    /// <summary>The list with <paramref name="folder"/> moved to the front, once, and the oldest beyond the limit dropped.</summary>
    public static IReadOnlyList<string> Add(IReadOnlyList<string> folders, string folder) =>
        [folder, .. folders.Where(f => !SameFolder(f, folder)).Take(Limit - 1)];

    public static IReadOnlyList<string> Remove(IReadOnlyList<string> folders, string folder) =>
        folders.Where(f => !SameFolder(f, folder)).ToList();

    /// <summary>The folder's own name, or the whole path for a drive's root.</summary>
    public static string Name(string folder) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : folder;

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

public sealed record RemoteManifest
{
    public int SchemaVersion { get; init; }
    public string UpdatedAt { get; init; } = string.Empty;
    public Dictionary<string, List<RemoteBinaryEntry>> Engines { get; init; } = [];

    public IReadOnlyList<RemoteBinaryEntry> EntriesFor(DatabaseEngineType engine, string? arch = null) =>
        !Engines.TryGetValue(engine.Metadata().Id, out var entries) ? [] :
        arch is null ? entries : entries.Where(e => string.Equals(e.Arch, arch, StringComparison.OrdinalIgnoreCase)).ToList();
}

public sealed record RemoteBinaryEntry
{
    public required string Version { get; init; }
    public string Major { get; init; } = string.Empty;
    public bool Lts { get; init; }
    public required string Arch { get; init; }
    public bool RequiresRosetta { get; init; }
    public required string Url { get; init; }
    public required string Sha256 { get; init; }
    public long SizeBytes { get; init; }
    public Dictionary<string, string> Binaries { get; init; } = [];
}

/// <summary>Lenient version parser with a strict total order on (Major, Minor, Patch); Raw never affects equality or ordering.</summary>
public readonly struct SemanticVersion : IEquatable<SemanticVersion>, IComparable<SemanticVersion>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }
    public string Raw { get; }

    public SemanticVersion(string? raw)
    {
        Raw = raw ?? string.Empty;
        Span<int> parts = stackalloc int[3];
        var count = ParseFirstRun(Raw, parts);
        Major = count > 0 ? parts[0] : 0;
        Minor = count > 1 ? parts[1] : 0;
        Patch = count > 2 ? parts[2] : 0;
    }

    public SemanticVersion(int major, int minor, int patch = 0, string? raw = null)
    {
        Major = Math.Max(0, major);
        Minor = Math.Max(0, minor);
        Patch = Math.Max(0, patch);
        Raw = raw ?? $"{Major}.{Minor}.{Patch}";
    }

    public string MajorMinor => $"{Major}.{Minor}";

    private static int ParseFirstRun(ReadOnlySpan<char> text, Span<int> dest)
    {
        var i = 0;
        while (i < text.Length)
        {
            if (!char.IsAsciiDigit(text[i])) { i++; continue; }
            var count = 0;
            while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] == '.'))
            {
                if (text[i] == '.') { i++; continue; }
                var start = i;
                while (i < text.Length && char.IsAsciiDigit(text[i])) i++;
                if (int.TryParse(text[start..i], out var n))
                {
                    if (count < dest.Length) dest[count] = n;
                    count++;
                }
            }
            if (count > 0) return count;
        }
        return 0;
    }

    public static IReadOnlyList<int> ExtractNumericComponents(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        Span<int> parts = stackalloc int[8];
        var count = Math.Min(ParseFirstRun(text, parts), parts.Length);
        return count == 0 ? [] : parts[..count].ToArray();
    }

    public int CompareTo(SemanticVersion other) =>
        Major != other.Major ? Major.CompareTo(other.Major) :
        Minor != other.Minor ? Minor.CompareTo(other.Minor) : Patch.CompareTo(other.Patch);

    public bool Equals(SemanticVersion other) => Major == other.Major && Minor == other.Minor && Patch == other.Patch;
    public override bool Equals(object? obj) => obj is SemanticVersion v && Equals(v);
    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch);
    public override string ToString() => string.IsNullOrEmpty(Raw) ? $"{Major}.{Minor}.{Patch}" : Raw;
    public static bool operator ==(SemanticVersion a, SemanticVersion b) => a.Equals(b);
    public static bool operator !=(SemanticVersion a, SemanticVersion b) => !a.Equals(b);
    public static bool operator <(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) < 0;
    public static bool operator >(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) > 0;
    public static bool operator <=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) <= 0;
    public static bool operator >=(SemanticVersion a, SemanticVersion b) => a.CompareTo(b) >= 0;
}
