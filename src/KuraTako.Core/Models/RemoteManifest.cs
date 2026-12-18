namespace KuraTako.Core.Models;

/// <summary>
/// Same JSON schema as the macOS app's manifest, so one CI pipeline can publish both.
/// A Windows manifest lists Windows builds; <see cref="RemoteBinaryEntry.Arch"/> is "x64" or "arm64".
/// </summary>
public sealed record RemoteManifest
{
    public int SchemaVersion { get; init; }
    public string UpdatedAt { get; init; } = string.Empty;
    public Dictionary<string, List<RemoteBinaryEntry>> Engines { get; init; } = [];

    public IReadOnlyList<RemoteBinaryEntry> EntriesFor(DatabaseEngineType engine, string? arch = null)
    {
        if (!Engines.TryGetValue(engine.Metadata().Id, out var entries)) return [];
        return arch is null ? entries : entries.Where(e => string.Equals(e.Arch, arch, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

public sealed record RemoteBinaryEntry
{
    public required string Version { get; init; }
    public string Major { get; init; } = string.Empty;
    public bool Lts { get; init; }
    public required string Arch { get; init; }
    /// <summary>macOS-only field; ignored on Windows but accepted so a shared schema parses.</summary>
    public bool RequiresRosetta { get; init; }
    public required string Url { get; init; }
    public required string Sha256 { get; init; }
    public long SizeBytes { get; init; }
    /// <summary>Role ("server", "client", "admin", "dump") to path relative to the extracted root.</summary>
    public Dictionary<string, string> Binaries { get; init; } = [];

    public string Id => $"{Version}-{Arch}";
}
