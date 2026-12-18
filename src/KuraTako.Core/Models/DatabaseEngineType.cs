using System.Text.Json.Serialization;

namespace KuraTako.Core.Models;

/// <summary>Serialized names match the macOS app and the shared manifest format.</summary>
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

/// <summary>
/// Static, data-driven facts about an engine. Executable candidates are paths relative to the
/// binary root, tried in order (Windows names, so always with <c>.exe</c>).
/// <see cref="ScoopApp"/> is the Scoop package base name; see <see cref="DatabaseEngineTypeExtensions.MatchScoopApp"/>.
/// </summary>
public sealed record EngineMetadata(
    string Id,
    string DisplayName,
    int DefaultPort,
    string? DefaultUsername,
    string Category,
    string ConfigFileName,
    string AccentColorHex,
    IReadOnlyList<string> ServerExecutables,
    IReadOnlyList<string> ClientExecutables,
    string ScoopApp);

public static class DatabaseEngineTypeExtensions
{
    private static readonly IReadOnlyDictionary<DatabaseEngineType, EngineMetadata> All =
        new Dictionary<DatabaseEngineType, EngineMetadata>
        {
            [DatabaseEngineType.MySql] = new("mysql", "MySQL", 3306, "root", "關聯式資料庫 (SQL)", "my.ini", "#0A84FF",
                [@"bin\mysqld.exe"], [@"bin\mysql.exe"], "mysql"),
            [DatabaseEngineType.MariaDb] = new("mariadb", "MariaDB", 3306, "root", "關聯式資料庫 (SQL)", "my.ini", "#30B0C7",
                [@"bin\mariadbd.exe", @"bin\mysqld.exe"], [@"bin\mariadb.exe", @"bin\mysql.exe"], "mariadb"),
            [DatabaseEngineType.PostgreSql] = new("postgresql", "PostgreSQL", 5432, "postgres", "關聯式資料庫 (SQL)", "postgresql.conf", "#5E5CE6",
                [@"bin\postgres.exe"], [@"bin\psql.exe"], "postgresql"),
            [DatabaseEngineType.Redis] = new("redis", "Redis", 6379, null, "記憶體快取 (Key-Value)", "redis.conf", "#FF3B30",
                ["redis-server.exe", @"bin\redis-server.exe"], ["redis-cli.exe", @"bin\redis-cli.exe"], "redis"),
            [DatabaseEngineType.Valkey] = new("valkey", "Valkey", 6379, null, "記憶體快取 (Key-Value)", "valkey.conf", "#FF9500",
                ["valkey-server.exe", @"bin\valkey-server.exe"], ["valkey-cli.exe", @"bin\valkey-cli.exe", "redis-cli.exe"], "valkey"),
            [DatabaseEngineType.MongoDb] = new("mongodb", "MongoDB", 27017, null, "文件型資料庫 (NoSQL)", "mongod.conf", "#34C759",
                [@"bin\mongod.exe"], [@"bin\mongosh.exe"], "mongodb"),
            [DatabaseEngineType.Memcached] = new("memcached", "Memcached", 11211, null, "記憶體快取 (Key-Value)", "memcached.args", "#AF52DE",
                ["memcached.exe", @"bin\memcached.exe"], [], "memcached"),
        };

    public static EngineMetadata Metadata(this DatabaseEngineType engine) =>
        All.TryGetValue(engine, out var meta) ? meta : throw new ArgumentOutOfRangeException(nameof(engine), engine, null);

    public static string DisplayName(this DatabaseEngineType engine) => engine.Metadata().DisplayName;

    /// <summary>
    /// The engine a Scoop app directory belongs to: the base name itself or a versioned variant from the
    /// Versions bucket (<c>mysql-lts</c>, <c>mysql57</c>, <c>postgresql16</c>, <c>mongodb-rc</c>), but not tools
    /// that share the prefix (<c>mysql-workbench</c>, <c>postgrest</c>, <c>mongodb-compass</c>, <c>redis-tui</c>).
    /// </summary>
    public static DatabaseEngineType? MatchScoopApp(string appName)
    {
        foreach (var (engine, meta) in All)
        {
            if (!appName.StartsWith(meta.ScoopApp, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = appName[meta.ScoopApp.Length..];
            if (suffix.Length == 0 || suffix.All(char.IsAsciiDigit) ||
                suffix.Equals("-lts", StringComparison.OrdinalIgnoreCase) || suffix.Equals("-rc", StringComparison.OrdinalIgnoreCase))
                return engine;
        }
        return null;
    }
    public static int DefaultPort(this DatabaseEngineType engine) => engine.Metadata().DefaultPort;
}
