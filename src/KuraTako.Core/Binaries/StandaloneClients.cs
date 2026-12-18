using KuraTako.Core.Models;

namespace KuraTako.Core.Binaries;

/// <summary>
/// CLI clients that ship separately from their server. The MongoDB server ZIP has not contained a shell since 6.0:
/// mongosh comes from its own Scoop package (<c>extras/mongosh</c>), MSI (which adds itself to <c>PATH</c>) or ZIP.
/// Looked up on demand, so installing the client after creating an instance is enough.
/// </summary>
public static class StandaloneClients
{
    private static readonly Dictionary<DatabaseEngineType, (string ScoopApp, string Executable)> Clients = new()
    {
        [DatabaseEngineType.MongoDb] = ("mongosh", "mongosh.exe"),
    };

    /// <summary>
    /// The client from a Scoop app (<c>apps\&lt;app&gt;\current\bin</c>), else from <c>PATH</c>; null if the engine
    /// has no standalone client or it is not installed.
    /// </summary>
    public static string? Find(DatabaseEngineType engine, IEnumerable<string>? scoopRoots = null, string? pathVariable = null)
    {
        if (!Clients.TryGetValue(engine, out var client)) return null;
        var fromScoop = (scoopRoots ?? BinaryScanner.DefaultScoopRoots())
            .Select(root => Path.Combine(root, "apps", client.ScoopApp, "current", "bin", client.Executable));
        var fromPath = (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(dir => dir.Trim('"'))
            .Where(Path.IsPathFullyQualified)
            .Select(dir => Path.Combine(dir, client.Executable));
        return fromScoop.Concat(fromPath).FirstOrDefault(File.Exists);
    }
}
