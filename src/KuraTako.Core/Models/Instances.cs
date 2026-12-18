using System.Text.Json.Serialization;

namespace KuraTako.Core.Models;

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

/// <summary>A server build found on this machine (Scoop, a managed download or a folder the user added).</summary>
public sealed record InstalledBinary
{
    public required DatabaseEngineType Engine { get; init; }
    public required string Version { get; init; }
    public required BinarySource Source { get; init; }
    public required string RootDirectory { get; init; }
    public required string ServerBinaryPath { get; init; }
    public string? ClientBinaryPath { get; init; }
    /// <summary>Scoop app name (e.g. <c>postgresql16</c>) when <see cref="Source"/> is Scoop.</summary>
    public string? PackageName { get; init; }

    public string Id => $"{Engine.Metadata().Id}|{Source}|{RootDirectory}";
    public SemanticVersion SemanticVersion => new(Version);
    public string DisplayLabel => $"{Engine.DisplayName()} {Version}（{Source.BadgeTitle()}）";
}

[JsonConverter(typeof(JsonStringEnumConverter<QuitBehavior>))]
public enum QuitBehavior
{
    [JsonStringEnumMemberName("stopAll")] StopAll,
    [JsonStringEnumMemberName("keepRunning")] KeepRunning,
}

/// <summary>Runtime-only state; never persisted.</summary>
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
    /// <summary>MongoDB: single-node replica set (rs0) for transaction support.</summary>
    public bool EnableReplicaSet { get; init; }
    /// <summary>Redis / Valkey: AOF persistence.</summary>
    public bool EnableAof { get; init; } = true;
    /// <summary>Memcached: memory limit in MB.</summary>
    public int MemoryLimitMb { get; init; } = 128;
    /// <summary>When true, KuraTako will not regenerate a config file the user has edited.</summary>
    public bool LockCustomConfig { get; init; }
}

/// <summary>Persisted as <c>instances/&lt;Id&gt;/meta.json</c>.</summary>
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

    [JsonIgnore] public string ShortId => Id.ToString("N")[..8];
    [JsonIgnore] public SemanticVersion SemanticVersion => new(Version);
}

/// <summary>Persisted as <c>settings.json</c> in the default data directory.</summary>
public sealed record AppSettings
{
    public string? CustomDataDirectory { get; init; }
    /// <summary>Must point at a Windows manifest (entries built for win-x64 / win-arm64).</summary>
    public string? ManifestUrl { get; init; }
    /// <summary>Executable used to open CLIs, e.g. "wt.exe" (Windows Terminal), "pwsh.exe", "cmd.exe".</summary>
    public string PreferredTerminal { get; init; } = "wt.exe";
    public string? PreferredDbClient { get; init; }
    public QuitBehavior QuitBehavior { get; init; } = QuitBehavior.StopAll;
    public bool AutoScanScoop { get; init; } = true;
    /// <summary>At launch, offer to install Scoop when it is missing (until the user says not to ask again).</summary>
    public bool PromptInstallScoop { get; init; } = true;
    /// <summary>Folders the user added in the version center (e.g. an extracted official ZIP).</summary>
    public IReadOnlyList<string> CustomBinaryDirectories { get; init; } = [];
}
