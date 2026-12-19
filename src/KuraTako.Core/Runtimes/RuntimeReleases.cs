using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using KuraTako.Core.Models;

namespace KuraTako.Core.Runtimes;

/// <summary>A PHP or Node.js build KuraTako can download from the official site.</summary>
/// <param name="Build">PHP: <c>TS</c> (thread safe) or <c>NTS</c>; null for Node.js.</param>
/// <param name="Urls">Where to download it, in order: PHP moves a release to <c>archives</c> once the next one is out.</param>
/// <param name="Sha256">The expected hash; null when it comes from <paramref name="ChecksumUrl"/> (Node.js).</param>
/// <param name="ChecksumUrl">Node.js: the version's <c>SHASUMS256.txt</c>.</param>
/// <param name="Lts">Node.js: the LTS code name of the line (<c>Jod</c>), or null.</param>
/// <param name="Size">As the index gives it, when it does (PHP: <c>33.9MB</c>).</param>
public sealed record RuntimeRelease(
    RuntimeType Runtime,
    string Version,
    string? Build,
    string FileName,
    IReadOnlyList<Uri> Urls,
    string? Sha256,
    Uri? ChecksumUrl,
    string? Lts = null,
    DateOnly? Date = null,
    string? Size = null)
{
    public SemanticVersion SemanticVersion => new(Version);

    /// <summary>The folder under <c>bin\php</c> or <c>bin\node</c>: the version, and <c>-nts</c> for PHP's NTS build.</summary>
    public string FolderName => Build == "NTS" ? $"{Version}-nts" : Version;

    public string DisplayName => Build is { } build ? $"{Runtime.DisplayName()} {Version}（{build}）" : $"{Runtime.DisplayName()} {Version}";
}

/// <summary>
/// The official, machine-readable lists of Windows builds:
/// PHP's <c>releases.json</c> has the newest release of each version line with its SHA-256;
/// Node.js's <c>index.json</c> has every release, whose hashes are in each version's <c>SHASUMS256.txt</c>.
/// </summary>
public static class RuntimeReleases
{
    public static readonly Uri PhpIndex = new("https://downloads.php.net/~windows/releases/releases.json");
    public static readonly Uri NodeIndex = new("https://nodejs.org/dist/index.json");
    private const string PhpDownloads = "https://downloads.php.net/~windows/releases/";
    private const string NodeDownloads = "https://nodejs.org/dist/";

    public static Uri Index(RuntimeType runtime) => runtime == RuntimeType.Php ? PhpIndex : NodeIndex;

    public static IReadOnlyList<RuntimeRelease> Parse(RuntimeType runtime, string json, Architecture os) =>
        runtime == RuntimeType.Php ? ParsePhp(json, os) : ParseNode(json, os);

    /// <summary>
    /// PHP for Windows: x64 builds, or x86 on 32-bit Windows (there are none for ARM64, where x64 runs emulated).
    /// Thread safe and NTS of every version line, newest first.
    /// </summary>
    public static IReadOnlyList<RuntimeRelease> ParsePhp(string json, Architecture os)
    {
        var arch = os == Architecture.X86 ? "x86" : "x64";
        List<RuntimeRelease> releases = [];
        using var doc = JsonDocument.Parse(json);
        foreach (var line in doc.RootElement.EnumerateObject())
        {
            if (line.Value.ValueKind != JsonValueKind.Object || String(line.Value, "version") is not { } version || !IsReleaseVersion(version))
                continue;
            foreach (var build in line.Value.EnumerateObject())
            {
                // "ts-vs17-x64", "nts-vc15-x86"
                var parts = build.Name.Split('-');
                if (parts.Length != 3 || parts[2] != arch || parts[0] is not ("ts" or "nts")) continue;
                if (build.Value.ValueKind != JsonValueKind.Object || !build.Value.TryGetProperty("zip", out var zip) || zip.ValueKind != JsonValueKind.Object ||
                    String(zip, "path") is not { } path || !IsPlainFileName(path) || String(zip, "sha256") is not { } sha || !IsSha256(sha))
                    continue;
                releases.Add(new RuntimeRelease(
                    RuntimeType.Php, version, parts[0] == "ts" ? "TS" : "NTS", path,
                    [new Uri(PhpDownloads + path), new Uri(PhpDownloads + "archives/" + path)],
                    sha.ToLowerInvariant(), null,
                    Date: String(build.Value, "mtime") is { } mtime && DateTimeOffset.TryParse(mtime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? DateOnly.FromDateTime(date.UtcDateTime) : null,
                    Size: String(zip, "size")));
            }
        }
        return releases.OrderByDescending(r => r.SemanticVersion).ThenBy(r => r.Build == "NTS").ToList();
    }

    /// <summary>
    /// Node.js: every release with a ZIP for this Windows (ARM64 falls back to x64, which it runs emulated), newest first.
    /// Pre-releases (<c>v27.0.0-alpha…</c>) are left out.
    /// </summary>
    public static IReadOnlyList<RuntimeRelease> ParseNode(string json, Architecture os)
    {
        string[] platforms = os switch
        {
            Architecture.Arm64 => ["win-arm64", "win-x64"],
            Architecture.X86 => ["win-x86"],
            _ => ["win-x64"],
        };
        List<RuntimeRelease> releases = [];
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return releases;
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || String(entry, "version") is not { } tag || tag.Length < 2 || tag[0] != 'v' ||
                !IsReleaseVersion(tag[1..]) || !entry.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
                continue;
            var available = files.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.String).Select(f => f.GetString()).ToHashSet(StringComparer.Ordinal);
            if (platforms.FirstOrDefault(p => available.Contains($"{p}-zip")) is not { } platform) continue;
            var file = $"node-{tag}-{platform}.zip";
            releases.Add(new RuntimeRelease(
                RuntimeType.Node, tag[1..], null, file, [new Uri($"{NodeDownloads}{tag}/{file}")], null, new Uri($"{NodeDownloads}{tag}/SHASUMS256.txt"),
                Lts: String(entry, "lts"),
                Date: String(entry, "date") is { } d && DateOnly.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null));
        }
        return releases.OrderByDescending(r => r.SemanticVersion).ToList();
    }

    /// <summary>The newest release of each major version (Node.js) or version line (PHP: 8.4, 8.3), and its build.</summary>
    public static IReadOnlyList<RuntimeRelease> NewestOfEachLine(IEnumerable<RuntimeRelease> releases) =>
        releases.GroupBy(r => (r.Runtime == RuntimeType.Php ? r.SemanticVersion.MajorMinor : r.SemanticVersion.Major.ToString(CultureInfo.InvariantCulture), r.Build))
            .Select(g => g.MaxBy(r => r.SemanticVersion)!)
            .OrderByDescending(r => r.SemanticVersion).ThenBy(r => r.Build == "NTS")
            .ToList();

    /// <summary>The hash of <paramref name="fileName"/> in a <c>SHASUMS256.txt</c> (<c>&lt;sha256&gt;  &lt;file&gt;</c> per line).</summary>
    public static string? FindChecksum(string shasums, string fileName)
    {
        foreach (var raw in shasums.Split('\n'))
        {
            var parts = raw.Trim().Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].TrimStart('*') == fileName && IsSha256(parts[0])) return parts[0].ToLowerInvariant();
        }
        return null;
    }

    public static bool IsSha256(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigit);

    /// <summary>Digits and dots only: a version KuraTako can use as a folder name and compare.</summary>
    private static bool IsReleaseVersion(string version) =>
        version.Length > 0 && char.IsAsciiDigit(version[0]) && version.All(c => char.IsAsciiDigit(c) || c == '.') && !version.EndsWith('.');

    private static bool IsPlainFileName(string name) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static string? String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
