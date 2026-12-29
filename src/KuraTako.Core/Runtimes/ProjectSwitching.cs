using System.Text.Json;
using KuraTako.Core.Models;
using KuraTako.Core.Serialization;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Runtimes;

/// <summary>The PHP or Node.js version a project asks for. <see cref="Range"/> is null when the version file says something KuraTako cannot read.</summary>
/// <param name="PreferDefault">composer.json and package.json give a range the project works with, not a choice: the default version is kept when it fits.</param>
public sealed record RuntimeRequirement(string File, string Text, VersionRange? Range, bool PreferDefault);

public static class RuntimeProjects
{
    private static readonly Dictionary<string, int> LtsNames = new(StringComparer.OrdinalIgnoreCase)
        { ["argon"] = 4, ["boron"] = 6, ["carbon"] = 8, ["dubnium"] = 10, ["erbium"] = 12, ["fermium"] = 14, ["gallium"] = 16, ["hydrogen"] = 18, ["iron"] = 20, ["jod"] = 22, ["krypton"] = 24, ["lithium"] = 26 };

    /// <summary>Looks from <paramref name="directory"/> upwards; the nearest folder that asks for a version wins. Null: use the default version.</summary>
    public static RuntimeRequirement? Find(RuntimeType runtime, string directory)
    {
        var php = runtime == RuntimeType.Php;
        string[] versionFiles = php ? [".php-version"] : [".nvmrc", ".node-version"];
        var (manifest, section, syntax) = php ? ("composer.json", "require", VersionSyntax.Composer) : ("package.json", "engines", VersionSyntax.Npm);
        for (var dir = OutsideDependencies(runtime, Path.GetFullPath(directory)); dir is not null; dir = Path.GetDirectoryName(dir))
        {
            foreach (var name in versionFiles)
                if (ReadText(Path.Combine(dir, name)) is { } text && FirstLine(text) is { } wanted)
                    return wanted.ToLowerInvariant() is "system" or "default" ? null : new(Path.Combine(dir, name), wanted, ParseVersion(runtime, wanted), false);
            var file = Path.Combine(dir, manifest);
            // An unreadable range is ignored: npm treats the field as advisory, and Composer reports a broken composer.json itself.
            if (ReadText(file) is { } json && ManifestVersion(json, section, runtime.Metadata().Id) is { } text2 && VersionRange.Parse(text2, syntax) is { } range) return new(file, text2, range, true);
        }
        return null;
    }

    /// <summary>What a version file says. Unlike in composer.json, "8.2" there means any 8.2 release.</summary>
    public static VersionRange? ParseVersion(RuntimeType runtime, string text)
    {
        var t = text.Trim().ToLowerInvariant();
        if (t is "latest" or "*") return VersionRange.Any;
        if (runtime == RuntimeType.Node)
        {
            if (t is "node" or "stable" or "current") return VersionRange.Any;
            if (t is "lts" or "lts/*") return VersionRange.LongTermSupport;
            if (t.StartsWith("lts/", StringComparison.Ordinal)) return LtsNames.TryGetValue(t[4..], out var major) ? VersionRange.Parse(major.ToString(), VersionSyntax.Npm) : null;
        }
        var prefix = runtime.Metadata().Id + "-";
        return VersionRange.Parse(t.StartsWith(prefix, StringComparison.Ordinal) ? t[prefix.Length..] : t, VersionSyntax.Npm);
    }

    // Scripts of a dependency run inside its folder: what matters is the project, not what the dependency asks for.
    // "vendor" is also an ordinary folder name, so it only counts next to a composer.json.
    private static string? OutsideDependencies(RuntimeType runtime, string dir)
    {
        string? result = dir;
        for (string? d = dir; d is not null; d = Path.GetDirectoryName(d))
        {
            var parent = Path.GetDirectoryName(d); if (parent is null) break;
            var name = Path.GetFileName(d);
            if (runtime == RuntimeType.Php ? name.Equals("vendor", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(parent, "composer.json")) : name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)) result = parent;
        }
        return result;
    }

    private static string? FirstLine(string text) => text.Split('\n').Select(l => (l.IndexOf('#') is var c and >= 0 ? l[..c] : l).Trim()).FirstOrDefault(l => l.Length > 0);
    private static string? ReadText(string file) { try { return File.Exists(file) ? File.ReadAllText(file) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }

    private static string? ManifestVersion(string json, string section, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            return doc.RootElement is { ValueKind: JsonValueKind.Object } root && root.TryGetProperty(section, out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.String && n.GetString() is { } s && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { return null; } // the latter: half of a surrogate pair, as in "\ud800"
    }
}

/// <param name="Link">What the default version's junction points to when this version is the default (<see cref="RuntimeDefaults.LinkTarget"/>).</param>
public sealed record ShimVersion(string Version, string Root, string Link);
public sealed record ShimIndex(IReadOnlyList<ShimVersion> Versions);
public sealed record ShimLaunch(string Executable, string? Script, IReadOnlyList<string> PathEntries) { public PhpIniScan? IniScan { get; init; } }
/// <summary>The PHP_INI_SCAN_DIR of the chosen version, where Scoop's PHP and KuraTako keep the extensions they turn on.</summary>
/// <param name="Managed">The values KuraTako and Scoop set, for other versions. Anything else was set on purpose, as Composer does when it restarts PHP.</param>
public sealed record PhpIniScan(string? Directory, IReadOnlyList<string> Managed) { public string? Replace(string? current) => current is null || Managed.Contains(current, StringComparer.OrdinalIgnoreCase) ? Directory : current; }
public sealed class ShimException(string message) : Exception(message);

/// <summary>
/// The <c>runtimes\php\shims</c> and <c>runtimes\node\shims</c> folders: copies of KuraTako.RuntimeShim named after the commands, which run the version the
/// current project asks for. The App writes the list of installed versions next to it, so a shim never has to scan.
/// </summary>
public static class RuntimeShims
{
    public const string IndexFileName = "versions.json";
    private static string[] Commands(RuntimeType runtime) => runtime == RuntimeType.Php ? ["php"] : ["node", "npm", "npx"];

    public static void Install(StoragePaths paths, RuntimeType runtime, string shimExecutable)
    {
        var dir = paths.ShimDirectory(runtime); Directory.CreateDirectory(dir);
        foreach (var left in Directory.EnumerateFiles(dir, "*.old").Concat(Directory.EnumerateFiles(dir, "*.new"))) TryDelete(left);
        var content = File.ReadAllBytes(shimExecutable);
        foreach (var command in Commands(runtime))
        {
            var target = Path.Combine(dir, command + ".exe");
            if (!File.Exists(target) || new FileInfo(target).Length != content.Length || !File.ReadAllBytes(target).AsSpan().SequenceEqual(content)) Replace(target, content);
            // Tools that start "npm.cmd" by name must not skip the shim.
            if (command is "npm" or "npx") File.WriteAllText(Path.Combine(dir, command + ".cmd"), $"@\"%~dp0{command}.exe\" %*\r\n");
        }
        foreach (var old in Directory.EnumerateFiles(dir, "*.old")) TryDelete(old);
    }

    // Written in full before the working shim is touched: a broken node.exe here would break every node command.
    private static void Replace(string target, byte[] content)
    {
        var (fresh, old) = ($"{target}.{Guid.NewGuid():N}.new", $"{target}.{Guid.NewGuid():N}.old");
        try
        {
            File.WriteAllBytes(fresh, content);
            var replacing = File.Exists(target);
            if (replacing) File.Move(target, old); // a running program can be renamed but not overwritten
            try { File.Move(fresh, target); } catch when (replacing) { File.Move(old, target); throw; }
        }
        catch { TryDelete(fresh); throw; }
    }

    public static void WriteIndex(StoragePaths paths, RuntimeType runtime, IEnumerable<InstalledRuntime> runtimes)
    {
        var file = paths.ShimIndexFile(runtime);
        var json = KuraTakoJson.Serialize(new ShimIndex([.. runtimes.Where(r => r.Runtime == runtime).Select(r => new ShimVersion(r.Version, r.RootDirectory, RuntimeDefaults.LinkTarget(r)))]));
        if (!File.Exists(file) || File.ReadAllText(file) != json) AtomicFile.WriteAllText(file, json);
    }

    /// <summary>Without the index, shims that are still running or still on an open terminal's PATH just use the default version.</summary>
    public static void Remove(StoragePaths paths, RuntimeType runtime)
    {
        if (File.Exists(paths.ShimIndexFile(runtime))) File.Delete(paths.ShimIndexFile(runtime));
        if (!Directory.Exists(paths.ShimDirectory(runtime))) return;
        foreach (var f in Directory.EnumerateFiles(paths.ShimDirectory(runtime))) TryDelete(f);
        try { Directory.Delete(paths.ShimDirectory(runtime)); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="directory">The <c>runtimes\php</c> or <c>runtimes\node</c> folder.</param>
    /// <param name="linkTarget">Reads a junction; tests supply their own.</param>
    public static ShimLaunch Resolve(string directory, string command, string workingDirectory, Func<string, string?>? linkTarget = null)
    {
        linkTarget ??= LinkTarget;
        var runtime = command.Equals("php", StringComparison.OrdinalIgnoreCase) ? RuntimeType.Php : RuntimeType.Node; var (exe, name) = (runtime.Metadata().Executable, runtime.DisplayName());
        var link = Path.Combine(directory, "current");
        if (ReadIndex(Path.Combine(directory, IndexFileName)) is not { } versions || RuntimeProjects.Find(runtime, workingDirectory) is not { } wanted) return Default(runtime, link, command);
        if (wanted.Range is not { } range) throw new ShimException($"無法辨識 {wanted.File} 中的 {name} 版本「{wanted.Text}」。");

        var usable = versions.SelectMany(v => Usable(v, exe, linkTarget)).DistinctBy(v => PathSafety.NormalizeFull(v.Root)).Select(v => (Entry: v, Version: new SemanticVersion(v.Version))).ToList();
        if (wanted.PreferDefault && linkTarget(link) is { } target && usable.Any(v => SamePath(v.Entry.Link, target) && range.Contains(v.Version))) return Default(runtime, link, command);
        if (usable.Where(v => range.Contains(v.Version)).OrderByDescending(v => v.Version).Select(v => v.Entry).FirstOrDefault() is not { } best)
            throw new ShimException($"這個專案需要 {name} {wanted.Text}（{wanted.File}），但沒有安裝符合的版本。\n已安裝：{(usable.Count == 0 ? "無" : string.Join("、", usable.OrderByDescending(v => v.Version).Select(v => v.Entry.Version)))}\n請在 KuraTako 的版本中心安裝；如果已經安裝，請按「重新掃描」。");

        if (runtime == RuntimeType.Php)
            return new(Path.Combine(best.Root, exe), null, best.Root.Contains(';') ? [] : [best.Root]) { IniScan = new(RuntimeTerminal.PhpIniScanDirectory(best.Root), [.. versions.SelectMany(v => new[] { v.Root, v.Link }).Append(link).Select(RuntimeTerminal.CliScanDir)]) };
        List<string> path = [best.Root]; if (RuntimeTerminal.NpmGlobalPrefix(best.Root) is { } prefix && !SamePath(prefix, best.Root)) path.Add(prefix);
        // The bundled npm: a newer one installed with "npm install -g npm" is shared by versions it may not support.
        return new(Path.Combine(best.Root, exe), Script(best.Root, command, null), path.Where(p => !p.Contains(';')).ToList());
    }

    /// <summary>
    /// The PATH for what the program starts. The version takes the place of the shims, so folders put in front of them
    /// (node_modules\.bin) stay in front; it goes first when the shims are missing or another copy of the program precedes them.
    /// </summary>
    public static string PathWith(IReadOnlyList<string> entries, string? path, string shimDirectory, string executable)
    {
        if (string.IsNullOrEmpty(path)) return string.Join(';', entries);
        var parts = path.Split(';').ToList();
        var first = parts.FindIndex(p => p.Trim().Trim('"') is var dir && Path.IsPathFullyQualified(dir) && (SamePath(dir, shimDirectory) || Has(dir, executable)));
        parts.InsertRange(first >= 0 && SamePath(parts[first].Trim().Trim('"'), shimDirectory) ? first : 0, entries);
        return string.Join(';', parts);
    }

    // "scoop update" re-points the package's junction to a new version folder, and may delete the old one, without the list knowing.
    // Only the version the junction points to now keeps the Link, so only that one counts as the default.
    private static IEnumerable<ShimVersion> Usable(ShimVersion v, string exe, Func<string, string?> linkTarget)
    {
        var current = SamePath(v.Link, v.Root) ? null : linkTarget(v.Link);
        var moved = current is not null && !SamePath(current, v.Root);
        if (Has(v.Root, exe)) yield return moved ? v with { Link = v.Root } : v;
        if (moved && Has(current!, exe) && Path.GetFileName(Path.TrimEndingDirectorySeparator(current!)) is { Length: > 0 } name && char.IsAsciiDigit(name[0])) yield return new(name, current!, v.Link);
    }

    private static bool Has(string directory, string exe) => File.Exists(Path.Combine(directory, exe));

    /// <summary>Everything after the program name, which follows its own rule: up to the closing quote, or to the first blank.</summary>
    public static string ArgumentTail(string commandLine)
    {
        var quoted = false; var i = 0;
        for (; i < commandLine.Length; i++) { var c = commandLine[i]; if (c == '"') quoted = !quoted; else if (!quoted && c is ' ' or '\t') break; }
        return commandLine[i..];
    }

    private static ShimLaunch Default(RuntimeType runtime, string link, string command)
    {
        var exe = Path.Combine(link, runtime.Metadata().Executable);
        if (!File.Exists(exe)) throw new ShimException($"找不到預設的 {runtime.DisplayName()} 版本，請在 KuraTako 的版本中心把一個版本設為預設。");
        return new(exe, runtime == RuntimeType.Php ? null : Script(link, command, RuntimeTerminal.NpmGlobalPrefix(link)), []);
    }

    private static string? Script(string root, string command, string? globalPrefix)
    {
        if (command.Equals("node", StringComparison.OrdinalIgnoreCase)) return null;
        var relative = Path.Combine("node_modules", "npm", "bin", $"{command.ToLowerInvariant()}-cli.js");
        if (globalPrefix is not null && Path.Combine(globalPrefix, relative) is var updated && File.Exists(updated)) return updated; // as npm.cmd does
        return Path.Combine(root, relative) is var bundled && File.Exists(bundled) ? bundled : throw new ShimException($"{root} 中沒有 {command}。");
    }

    // Read by hand: the shim is compiled ahead of time, where reflection-based serialization is unavailable.
    private static List<ShimVersion>? ReadIndex(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            return doc.RootElement.GetProperty("versions").EnumerateArray().Select(v => new ShimVersion(v.GetProperty("version").GetString() ?? string.Empty, Folder(v, "root"), Folder(v, "link"))).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        { throw new ShimException($"無法讀取 {file}：{e.Message}\n請在 KuraTako 的版本中心按「重新掃描」。"); }
    }

    private static string Folder(JsonElement v, string name) => v.GetProperty(name).GetString() is { } p && Path.IsPathFullyQualified(p) && !p.Contains('\0') ? p : throw new InvalidOperationException($"「{name}」不是完整的路徑。");
    private static string? LinkTarget(string link) { try { return new DirectoryInfo(link).LinkTarget; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    private static bool SamePath(string a, string b) => string.Equals(PathSafety.NormalizeFull(a), PathSafety.NormalizeFull(b), PathSafety.PathComparison);
    private static void TryDelete(string file) { try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}
