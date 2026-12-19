using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Runtimes;

/// <summary>
/// The user's persistent environment variables, and the machine's read-only. On Windows: <c>HKCU\Environment</c> and
/// <c>HKLM\…\Session Manager\Environment</c>, which every new terminal combines (machine PATH first).
/// </summary>
public interface IUserEnvironment
{
    /// <summary>A user variable as stored: <c>%VARIABLE%</c> references are left unexpanded. Null when not set.</summary>
    string? GetUser(string name);

    /// <summary>Sets a user variable, or deletes it when <paramref name="value"/> is null. A PATH that holds
    /// <c>%VARIABLE%</c> references must stay expandable.</summary>
    void SetUser(string name, string? value);

    /// <summary>A machine variable as stored, unexpanded. Only read: changing one needs administrator rights.</summary>
    string? GetMachine(string name);

    string Expand(string value);

    /// <summary>Tells running programs (Explorer, and so the terminals it starts) that the variables changed.</summary>
    void Broadcast();
}

/// <summary>Directory junctions: unlike symbolic links, creating one needs neither administrator rights nor developer mode.</summary>
public interface IJunctions
{
    void Create(string link, string target);

    /// <summary>The folder a junction points to; null when <paramref name="link"/> is not a junction.</summary>
    string? Target(string link);

    /// <summary>Removes the junction itself, never the folder it points to. Nothing happens when it is not there.</summary>
    void Delete(string link);
}

public enum PathScope { Machine, User }

/// <summary>A <c>php</c> or <c>node</c> command found in a folder on PATH.</summary>
/// <param name="Path">The file found: <c>node.exe</c>, a Scoop shim, a <c>.cmd</c>…</param>
/// <param name="Target">What actually runs when that is not the file itself: the program a Scoop shim starts, or the
/// one behind KuraTako's folder.</param>
public sealed record PathCommand(string Path, PathScope Scope, string? Target = null)
{
    public string Program => Target ?? Path;
    public string Directory => System.IO.Path.GetDirectoryName(Path) ?? Path;
}

/// <summary>Which PHP or Node.js new terminals use, and whether that is the default KuraTako manages.</summary>
public sealed record RuntimeDefaultStatus
{
    public required RuntimeType Runtime { get; init; }

    /// <summary>KuraTako's folder is on the user PATH: a default version is set.</summary>
    public bool IsManaged { get; init; }

    /// <summary>The folder KuraTako's junction points to.</summary>
    public string? Target { get; init; }

    /// <summary>A default is set, but its folder (or the program in it) is gone, e.g. removed outside KuraTako.</summary>
    public bool TargetMissing { get; init; }

    /// <summary>What a new terminal runs; null when it finds none.</summary>
    public PathCommand? Effective { get; init; }

    /// <summary>Commands found before KuraTako's folder: everything on the machine PATH comes first, and Scoop puts
    /// its own folders first on the user PATH when it installs or updates Node.js.</summary>
    public IReadOnlyList<PathCommand> Ahead { get; init; } = [];

    /// <summary>PHP: the user's PHP_INI_SCAN_DIR is no longer KuraTako's (Scoop sets its own when it installs PHP).</summary>
    public string? ChangedIniScanDirectory { get; init; }

    /// <summary>PHP: a PHPRC variable sends every PHP to the same php.ini.</summary>
    public string? Phprc { get; init; }

    public bool UsesDefault => IsManaged && !TargetMissing && Ahead.Count == 0;
    public IEnumerable<PathCommand> MachineAhead => Ahead.Where(a => a.Scope == PathScope.Machine);

    /// <summary>Something outside KuraTako changed what it set up on the user's side, which <see cref="RuntimeDefaults.Repair"/> puts back.</summary>
    public bool NeedsRepair => IsManaged && (Ahead.Any(a => a.Scope == PathScope.User) || ChangedIniScanDirectory is not null);
}

/// <summary>
/// The default PHP and Node.js versions, the ones new terminals use. KuraTako keeps a junction per runtime
/// (<c>runtimes\php\current</c>) first on the user PATH: switching version only re-points the junction, so it needs no
/// administrator rights, works for every source (Scoop, Laragon's folders, …) and reaches terminals already open.
/// Which version is the default is read back from PATH and the junction, never stored elsewhere.
/// </summary>
public sealed class RuntimeDefaults(StoragePaths paths, IUserEnvironment environment, IJunctions junctions)
{
    public const string PathVariable = "Path";
    public const string IniScanVariable = "PHP_INI_SCAN_DIR";
    public const string PhprcVariable = "PHPRC";
    private static readonly string[] DefaultExtensions = [".COM", ".EXE", ".BAT", ".CMD"];

    public string LinkDirectory(RuntimeType runtime) => paths.RuntimeLink(runtime);

    /// <summary>
    /// The folders put on PATH. Node.js also needs <c>bin</c>: Scoop's packages keep the commands of npm's global
    /// packages there (other builds keep them next to node.exe).
    /// </summary>
    public IReadOnlyList<string> PathEntries(RuntimeType runtime)
    {
        var link = LinkDirectory(runtime);
        return runtime == RuntimeType.Node ? [link, Path.Combine(link, "bin")] : [link];
    }

    /// <summary>
    /// PHP reads php.ini next to php.exe, plus every .ini in these folders. Scoop's packages keep theirs in <c>cli</c>;
    /// other builds have no such folder, which PHP skips silently. Always set, so switching never touches it.
    /// </summary>
    public string IniScanDirectory
    {
        get
        {
            var cli = Path.Combine(LinkDirectory(RuntimeType.Php), "cli");
            return $"{cli};{Path.Combine(cli, "conf.d")}";
        }
    }

    /// <summary>
    /// The folder the junction points to for <paramref name="runtime"/>. For a Scoop package that is its <c>current</c>
    /// link rather than the version folder, so a <c>scoop update</c> keeps the default working.
    /// </summary>
    public static string LinkTarget(InstalledRuntime runtime)
    {
        if (runtime is { Source: BinarySource.Scoop, PackageName: { } package } &&
            Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(runtime.RootDirectory)) is { } app &&
            Path.GetFileName(app).Equals(package, StringComparison.OrdinalIgnoreCase))
            return Path.Combine(app, "current");
        return runtime.RootDirectory;
    }

    /// <summary>The version among <paramref name="runtimes"/> that runs <paramref name="program"/>, if any.</summary>
    public static InstalledRuntime? Find(IEnumerable<InstalledRuntime> runtimes, string? program) => program is null ? null :
        runtimes.FirstOrDefault(r => SameFile(r.ExecutablePath, program) || SameFile(Path.Combine(LinkTarget(r), r.Runtime.Metadata().Executable), program));

    /// <summary>Whether the default <paramref name="status"/> describes lives in <paramref name="directory"/>, which is about to be removed.</summary>
    public static bool IsWithin(RuntimeDefaultStatus? status, string directory) =>
        status is { IsManaged: true, Target: { } target } && IsSameOrInside(target, directory);

    public RuntimeDefaultStatus Status(RuntimeType runtime)
    {
        var link = LinkDirectory(runtime);
        var exe = runtime.Metadata().Executable;
        var userPath = environment.GetUser(PathVariable);
        var managed = SplitPath(userPath).Any(e => SameFolder(environment.Expand(e), link));
        var target = managed ? junctions.Target(link) : null;
        var commands = FindCommands(Path.GetFileNameWithoutExtension(exe), link, target);
        var ours = commands.FindIndex(c => SameFolder(c.Directory, link));

        string? changedIni = null, phprc = null;
        if (runtime == RuntimeType.Php)
        {
            if (managed && environment.GetUser(IniScanVariable) is var ini && !IsOurIniScanDirectory(ini)) changedIni = ini ?? string.Empty;
            phprc = environment.GetUser(PhprcVariable) ?? environment.GetMachine(PhprcVariable);
        }
        return new RuntimeDefaultStatus
        {
            Runtime = runtime, IsManaged = managed, Target = target,
            TargetMissing = managed && (target is null || !File.Exists(Path.Combine(target, exe))),
            Effective = commands.FirstOrDefault(),
            Ahead = managed && ours >= 0 ? commands.GetRange(0, ours) : [],
            ChangedIniScanDirectory = changedIni,
            Phprc = string.IsNullOrWhiteSpace(phprc) ? null : phprc,
        };
    }

    /// <summary>
    /// Makes <paramref name="runtime"/> the default: points the junction at it and, the first time, puts the junction
    /// first on the user PATH (for PHP also sets PHP_INI_SCAN_DIR).
    /// </summary>
    public void SetDefault(InstalledRuntime runtime)
    {
        var link = LinkDirectory(runtime.Runtime);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        junctions.Delete(link);
        junctions.Create(link, LinkTarget(runtime));
        Apply(runtime.Runtime);
    }

    /// <summary>
    /// When a default is set: puts KuraTako's folders back first on the user PATH and PHP_INI_SCAN_DIR back to
    /// <see cref="IniScanDirectory"/>, as Scoop changes both. Returns whether anything changed.
    /// </summary>
    public bool Repair(RuntimeType runtime) => Status(runtime).IsManaged && Apply(runtime);

    /// <summary>
    /// Stops managing the default: removes KuraTako's folders from the user PATH and the junction. PHP_INI_SCAN_DIR
    /// goes back to what Scoop sets for the PHP new terminals now find, if that is one of its packages.
    /// </summary>
    public void Clear(RuntimeType runtime)
    {
        var path = environment.GetUser(PathVariable);
        var without = WithoutEntries(path, PathEntries(runtime), environment.Expand);
        var changed = false;
        if (without != path) { environment.SetUser(PathVariable, without); changed = true; }
        if (runtime == RuntimeType.Php && IsOurIniScanDirectory(environment.GetUser(IniScanVariable)))
        {
            environment.SetUser(IniScanVariable, ScoopIniScanDirectory(Status(runtime).Effective));
            changed = true;
        }
        if (changed) environment.Broadcast();
        junctions.Delete(LinkDirectory(runtime));
    }

    /// <summary>
    /// The runtimes whose default junction points into <paramref name="directory"/>, about to be removed: set as the
    /// default, or left behind when something else took KuraTako's folder off PATH.
    /// </summary>
    public IReadOnlyList<RuntimeType> LinkedInto(string directory) =>
        Enum.GetValues<RuntimeType>().Where(r => junctions.Target(LinkDirectory(r)) is { } target && IsSameOrInside(target, directory)).ToList();

    /// <summary>
    /// After <paramref name="directory"/> is gone (Scoop removed): takes the user PATH entries inside it out, and
    /// PHP_INI_SCAN_DIR when it names only folders inside it. Scoop's own uninstaller leaves some of its PATH entries
    /// behind. Returns whether anything changed.
    /// </summary>
    public bool RemoveVariablesInside(string directory)
    {
        var changed = false;
        var path = environment.GetUser(PathVariable);
        var without = WithoutEntriesInside(path, directory, environment.Expand);
        if (without != path) { environment.SetUser(PathVariable, without); changed = true; }
        if (environment.GetUser(IniScanVariable) is { } ini && SplitPath(ini).ToList() is { Count: > 0 } parts &&
            parts.All(p => IsSameOrInside(environment.Expand(p).Trim().Trim('"'), directory)))
        {
            environment.SetUser(IniScanVariable, null);
            changed = true;
        }
        if (changed) environment.Broadcast();
        return changed;
    }

    /// <summary>PATH without the entries in <paramref name="directory"/> or below it; the rest kept as written. Null when nothing is left.</summary>
    public static string? WithoutEntriesInside(string? path, string directory, Func<string, string> expand)
    {
        bool Inside(string entry) => IsSameOrInside(expand(entry).Trim().Trim('"'), directory);
        if (string.IsNullOrWhiteSpace(path) || !SplitPath(path).Any(Inside)) return path;
        var rest = string.Join(';', SplitPath(path).Where(e => !Inside(e)));
        return rest.Length == 0 ? null : rest;
    }

    private bool Apply(RuntimeType runtime)
    {
        var changed = false;
        var path = environment.GetUser(PathVariable);
        var others = Enum.GetValues<RuntimeType>().Where(r => r != runtime).SelectMany(PathEntries).ToList();
        var updated = WithEntriesFirst(path, PathEntries(runtime), environment.Expand, others);
        if (updated != path) { environment.SetUser(PathVariable, updated); changed = true; }
        if (runtime == RuntimeType.Php && !IsOurIniScanDirectory(environment.GetUser(IniScanVariable)))
        {
            environment.SetUser(IniScanVariable, IniScanDirectory);
            changed = true;
        }
        if (changed) environment.Broadcast();
        return changed;
    }

    private bool IsOurIniScanDirectory(string? value) => string.Equals(value, IniScanDirectory, StringComparison.OrdinalIgnoreCase);

    /// <summary>Every <paramref name="name"/> command on the machine PATH then the user PATH, in the order a terminal tries them.</summary>
    private List<PathCommand> FindCommands(string name, string link, string? linkTarget)
    {
        var extensions = SplitPath(environment.GetMachine("PATHEXT")).Select(e => e.Trim()).Where(e => e.StartsWith('.')).ToArray();
        if (extensions.Length == 0) extensions = DefaultExtensions;
        List<PathCommand> found = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (scope, value) in (ReadOnlySpan<(PathScope, string?)>)[(PathScope.Machine, environment.GetMachine(PathVariable)), (PathScope.User, environment.GetUser(PathVariable))])
        {
            foreach (var entry in SplitPath(value))
            {
                var dir = environment.Expand(entry).Trim().Trim('"');
                if (!Path.IsPathFullyQualified(dir) || !seen.Add(Normalize(dir))) continue;
                if (extensions.Select(e => Path.Combine(dir, name + e.ToLowerInvariant())).FirstOrDefault(File.Exists) is not { } file) continue;
                var target = SameFolder(dir, link) && linkTarget is not null ? Path.Combine(linkTarget, Path.GetFileName(file)) : ScoopShimTarget(file);
                found.Add(new PathCommand(file, scope, target));
            }
        }
        return found;
    }

    /// <summary>The program a Scoop shim (<c>shims\php.exe</c> with <c>php.shim</c> beside it) starts.</summary>
    public static string? ScoopShimTarget(string file)
    {
        var shim = Path.ChangeExtension(file, ".shim");
        try
        {
            if (!File.Exists(shim)) return null;
            foreach (var line in File.ReadLines(shim))
            {
                var eq = line.IndexOf('=');
                if (eq > 0 && line[..eq].Trim().Equals("path", StringComparison.OrdinalIgnoreCase))
                    return line[(eq + 1)..].Trim().Trim('"') is { Length: > 0 } path && Path.IsPathFullyQualified(path) ? path : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>The PHP_INI_SCAN_DIR Scoop sets for the package behind a shim: its <c>cli</c> folders.</summary>
    private static string? ScoopIniScanDirectory(PathCommand? command)
    {
        if (command?.Target is not { } program || Path.GetDirectoryName(program) is not { } root) return null;
        var cli = Path.Combine(root, "cli");
        return Directory.Exists(cli) ? $"{cli};{Path.Combine(cli, "conf.d")}" : null;
    }

    /// <summary>
    /// PATH with <paramref name="entries"/> first; every other entry is kept as written. Entries of
    /// <paramref name="alsoFirst"/> (the other runtime's folders) may stay ahead of them, so the two defaults never
    /// keep pushing each other back. The very same value comes back when nothing has to move.
    /// </summary>
    public static string WithEntriesFirst(string? path, IReadOnlyList<string> entries, Func<string, string> expand, IReadOnlyList<string>? alsoFirst = null)
    {
        alsoFirst ??= [];
        var all = SplitPath(path).ToList();
        bool Ours(string e) => Matches(e, entries, expand);
        var lead = all.TakeWhile(e => Ours(e) || Matches(e, alsoFirst, expand)).ToList();
        var oursFirst = lead.Where(Ours).ToList();
        if (path is not null && oursFirst.Count == entries.Count && entries.All(o => oursFirst.Any(e => Matches(e, [o], expand))) &&
            !all.Skip(lead.Count).Any(Ours))
            return path;
        return string.Join(';', lead.Where(e => !Ours(e)).Concat(entries).Concat(all.Skip(lead.Count).Where(e => !Ours(e))));
    }

    /// <summary>PATH without <paramref name="entries"/>; every other entry is kept as written. Null when nothing is left.</summary>
    public static string? WithoutEntries(string? path, IReadOnlyList<string> entries, Func<string, string> expand)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        if (!SplitPath(path).Any(e => Matches(e, entries, expand))) return path;
        var rest = string.Join(';', SplitPath(path).Where(e => !Matches(e, entries, expand)));
        return rest.Length == 0 ? null : rest;
    }

    private static bool Matches(string entry, IReadOnlyList<string> folders, Func<string, string> expand)
    {
        var dir = expand(entry).Trim().Trim('"');
        return folders.Any(f => SameFolder(dir, f));
    }

    private static IEnumerable<string> SplitPath(string? value) =>
        (value ?? string.Empty).Split(';').Where(e => !string.IsNullOrWhiteSpace(e));

    private static string Normalize(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return path; }
    }

    private static bool SameFolder(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
    private static bool SameFile(string a, string b) => SameFolder(a, b);

    private static bool IsSameOrInside(string path, string directory)
    {
        var p = Normalize(path);
        var d = Normalize(directory);
        return p.Equals(d, StringComparison.OrdinalIgnoreCase) || p.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
