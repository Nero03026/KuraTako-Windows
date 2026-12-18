using KuraTako.Core.Models;

namespace KuraTako.Core.Binaries;

/// <summary>A Scoop package that provides an engine (counterpart of the macOS HomebrewFormulaCatalog).</summary>
public sealed record ScoopPackage(DatabaseEngineType Engine, string Name, string Bucket, string Label, string Subtitle, bool Recommended = false)
{
    /// <summary>For titles and messages, e.g. 「MySQL LTS」; a tool named like its package (mongosh) is just its name.</summary>
    public string DisplayName => Label == Name ? Name : $"{Engine.DisplayName()} {Label}";

    /// <summary>PowerShell command that installs the package for the current user (Scoop never needs admin).</summary>
    public string InstallCommand => Bucket == "main"
        ? $"scoop install {Name}"
        : $"scoop bucket add {Bucket}; scoop install {Bucket}/{Name}";
}

/// <summary>
/// Package names as published in the official ScoopInstaller Main and Versions buckets (checked 2026-12-18).
/// Valkey has no Windows build in Scoop. Labels avoid exact version numbers, which change with every bucket update.
/// </summary>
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
