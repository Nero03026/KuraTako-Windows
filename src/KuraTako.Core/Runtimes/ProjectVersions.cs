using System.Text.Json;
using KuraTako.Core.Models;

namespace KuraTako.Core.Runtimes;

/// <summary>The version a project asks for, and where.</summary>
/// <param name="File">The file that says so.</param>
/// <param name="Field">The field of a JSON file (<c>engines.node</c>); null for a version file such as <c>.nvmrc</c>.</param>
/// <param name="Text">The constraint as written.</param>
/// <param name="Range">Null when the text isn't understood (<c>lts/-1</c>, a branch name).</param>
public sealed record VersionRequest(RuntimeType Runtime, string File, string? Field, string Text, VersionRange? Range)
{
    /// <summary>Where it comes from, for people: <c>.nvmrc</c>, <c>composer.json 的 require.php</c>.</summary>
    public string Source => Field is null ? Path.GetFileName(File) : $"{Path.GetFileName(File)} 的 {Field}";
}

/// <summary>What a terminal opened in a project uses for one runtime.</summary>
/// <param name="Request">What the project asks for; null when it doesn't say.</param>
/// <param name="Chosen">The installed version that satisfies the request; null when none does, or nothing was asked.</param>
/// <param name="Default">The default version, which the terminal otherwise uses.</param>
public sealed record ProjectRuntime(RuntimeType Runtime, VersionRequest? Request, InstalledRuntime? Chosen, InstalledRuntime? Default)
{
    /// <summary>The project asks for a version that isn't installed, or in a way KuraTako doesn't understand.</summary>
    public bool Unmet => Request is not null && Chosen is null;

    /// <summary>One line for people: what the terminal uses, and why.</summary>
    public string Describe()
    {
        var name = Runtime.DisplayName();
        var fallback = Default is { } d ? $"使用預設的 {d.Version}" : "使用 PATH 中的版本（如果有）";
        if (Request is not { } request) return $"{name}：專案沒有指定版本，{fallback}";
        if (Chosen is { } chosen) return $"{chosen.DisplayName}（{request.Source}：{request.Text}）";
        return request.Range is null
            ? $"{name}：無法判斷 {request.Source} 的「{request.Text}」是哪個版本，{fallback}"
            : $"{name}：沒有安裝符合 {request.Source}「{request.Text}」的版本，{fallback}";
    }
}

/// <summary>
/// Picks the PHP and Node.js versions a project asks for, from the files version managers read. The folder and then
/// each folder above it is searched, and the first file that names a version wins:
/// Node.js reads <c>.nvmrc</c>, <c>.node-version</c> and <c>engines.node</c> in <c>package.json</c>;
/// PHP reads <c>.php-version</c> (Symfony CLI) and <c>require.php</c> in <c>composer.json</c>.
/// </summary>
public static class ProjectVersions
{
    /// <summary>LTS code names nvm accepts after <c>lts/</c>.</summary>
    private static readonly Dictionary<string, int> LtsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["argon"] = 4, ["boron"] = 6, ["carbon"] = 8, ["dubnium"] = 10, ["erbium"] = 12, ["fermium"] = 14,
        ["gallium"] = 16, ["hydrogen"] = 18, ["iron"] = 20, ["jod"] = 22, ["krypton"] = 24, ["lithium"] = 26,
    };

    private static readonly JsonDocumentOptions JsonOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static IReadOnlyList<ProjectRuntime> Plan(string folder, IReadOnlyCollection<InstalledRuntime> installed, Func<RuntimeType, InstalledRuntime?> defaults) =>
        Enum.GetValues<RuntimeType>().Select(runtime =>
        {
            var request = Find(runtime, folder);
            var preferred = defaults(runtime);
            return new ProjectRuntime(runtime, request, request is null ? null : Choose(request, installed, preferred), preferred);
        }).ToList();

    public static VersionRequest? Find(RuntimeType runtime, string folder)
    {
        for (var dir = new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            var found = runtime switch
            {
                RuntimeType.Node => VersionFile(runtime, dir, ".nvmrc", NodeVersion) ?? VersionFile(runtime, dir, ".node-version", NodeVersion)
                                    ?? JsonField(runtime, dir, "package.json", "engines", "node", VersionSyntax.Npm),
                RuntimeType.Php => VersionFile(runtime, dir, ".php-version", t => VersionRange.Parse(t, VersionSyntax.Npm))
                                   ?? JsonField(runtime, dir, "composer.json", "require", "php", VersionSyntax.Composer),
                _ => null,
            };
            if (found is not null) return found;
        }
        return null;
    }

    /// <summary>The default version when it satisfies the request, so a project doesn't switch for nothing; otherwise the newest that does.</summary>
    public static InstalledRuntime? Choose(VersionRequest request, IEnumerable<InstalledRuntime> installed, InstalledRuntime? preferred)
    {
        if (request.Range is not { } range) return null;
        var matching = installed.Where(r => r.Runtime == request.Runtime && range.Contains(r.SemanticVersion)).ToList();
        if (preferred is not null && matching.Contains(preferred)) return preferred;
        return matching.OrderByDescending(r => r.SemanticVersion).FirstOrDefault();
    }

    /// <summary>
    /// A version in nvm's terms: a version or part of one (<c>22</c>, <c>v22.11.0</c>), <c>lts/*</c>, <c>lts/iron</c>, or
    /// <c>node</c> for the newest.
    /// </summary>
    public static VersionRange? NodeVersion(string text)
    {
        var value = text.Trim();
        if (value.Equals("node", StringComparison.OrdinalIgnoreCase) || value.Equals("stable", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("latest", StringComparison.OrdinalIgnoreCase) || value.Equals("current", StringComparison.OrdinalIgnoreCase))
            return VersionRange.Any;
        if (value.StartsWith("lts/", StringComparison.OrdinalIgnoreCase))
        {
            var name = value[4..];
            if (name == "*") return VersionRange.LongTermSupport;
            return LtsNames.TryGetValue(name, out var major) ? VersionRange.Parse(major.ToString(System.Globalization.CultureInfo.InvariantCulture), VersionSyntax.Npm) : null;
        }
        // "system", "iojs", "lts/-1" and other aliases nvm resolves from what it has installed.
        return value.Length > 0 && (char.IsAsciiDigit(value[0]) || value[0] is 'v' or 'V' or '>' or '<' or '=' or '^' or '~')
            ? VersionRange.Parse(value, VersionSyntax.Npm)
            : null;
    }

    /// <summary>The first line that isn't empty or a comment (<c>#</c>, which nvm allows).</summary>
    private static VersionRequest? VersionFile(RuntimeType runtime, DirectoryInfo dir, string name, Func<string, VersionRange?> parse)
    {
        var path = Path.Combine(dir.FullName, name);
        string[] lines;
        try
        {
            if (!File.Exists(path)) return null;
            lines = File.ReadAllLines(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        foreach (var raw in lines)
        {
            var hash = raw.IndexOf('#');
            var line = (hash >= 0 ? raw[..hash] : raw).Trim().TrimStart('\uFEFF');
            if (line.Length > 0) return new VersionRequest(runtime, path, null, line, parse(line));
        }
        return null;
    }

    /// <summary>A string at <c>object.property</c> of a JSON file; a file that can't be parsed doesn't count.</summary>
    private static VersionRequest? JsonField(RuntimeType runtime, DirectoryInfo dir, string name, string parent, string property, VersionSyntax syntax)
    {
        var path = Path.Combine(dir.FullName, name);
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = File.OpenRead(path);
            using var json = JsonDocument.Parse(stream, JsonOptions);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty(parent, out var section) || section.ValueKind != JsonValueKind.Object ||
                !section.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String ||
                value.GetString()?.Trim() is not { Length: > 0 } text)
                return null;
            return new VersionRequest(runtime, path, $"{parent}.{property}", text, VersionRange.Parse(text, syntax));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
