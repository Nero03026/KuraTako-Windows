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
