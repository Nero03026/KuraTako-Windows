using System.Buffers;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Runtimes;

public interface IUserEnvironment { string? GetUser(string name); void SetUser(string name, string? value); string? GetMachine(string name); string Expand(string value); void Broadcast(); }
public interface IJunctions { void Create(string link, string target); string? Target(string link); void Delete(string link); }
public enum PathScope { Machine, User }
public sealed record PathCommand(string Path, PathScope Scope, string? Target = null) { public string Program => Target ?? Path; public string Directory => System.IO.Path.GetDirectoryName(Path) ?? Path; }

public sealed record RuntimeDefaultStatus
{
    public required RuntimeType Runtime { get; init; }
    public bool IsManaged { get; init; }
    public string? Target { get; init; }
    public bool TargetMissing { get; init; }
    /// <summary>Node.js only: the shims that pick the version each project asks for are on the PATH.</summary>
    public bool SwitchesByProject { get; init; }
    /// <summary>The default version comes before the shims on the PATH, so projects do not get theirs.</summary>
    public bool ShimsBehindDefault { get; init; }
    public PathCommand? Effective { get; init; }
    public IReadOnlyList<PathCommand> Ahead { get; init; } = [];
    public string? ChangedIniScanDirectory { get; init; }
    public string? Phprc { get; init; }
    public bool UsesDefault => IsManaged && !TargetMissing && Ahead.Count == 0;
    public IEnumerable<PathCommand> MachineAhead => Ahead.Where(a => a.Scope == PathScope.Machine);
    public bool NeedsRepair => IsManaged && (Ahead.Any(a => a.Scope == PathScope.User) || ChangedIniScanDirectory is not null || ShimsBehindDefault);
}

public sealed class RuntimeDefaults(StoragePaths paths, IUserEnvironment environment, IJunctions junctions)
{
    public const string PathVariable = "Path", IniScanVariable = "PHP_INI_SCAN_DIR", PhprcVariable = "PHPRC";
    private static readonly string[] DefaultExts = [".com", ".exe", ".bat", ".cmd"];

    public string LinkDirectory(RuntimeType r) => paths.RuntimeLink(r);
    public IReadOnlyList<string> PathEntries(RuntimeType r) => r == RuntimeType.Node && SwitchesByProject() ? [paths.NodeShimDirectory, .. BaseEntries(r)] : BaseEntries(r);
    private string[] BaseEntries(RuntimeType r) => LinkDirectory(r) is var l && r == RuntimeType.Node ? [l, Path.Combine(l, "bin")] : [l];
    private bool SwitchesByProject() => Normalize(paths.NodeShimDirectory) is var shims && SplitPath(environment.GetUser(PathVariable)).Any(e => string.Equals(NormalizeEntry(e, environment.Expand), shims, StringComparison.OrdinalIgnoreCase));
    private bool ShimsBehindDefault()
    {
        var entries = SplitPath(environment.GetUser(PathVariable)).Select(e => NormalizeEntry(e, environment.Expand)).ToList();
        int First(string dir) => entries.FindIndex(e => string.Equals(e, Normalize(dir), StringComparison.OrdinalIgnoreCase));
        return First(paths.NodeShimDirectory) is var shims and >= 0 && BaseEntries(RuntimeType.Node).Any(e => First(e) is var at and >= 0 && at < shims);
    }
    public string IniScanDirectory => RuntimeTerminal.CliScanDir(LinkDirectory(RuntimeType.Php));
    public static string LinkTarget(InstalledRuntime r) => r is { Source: BinarySource.Scoop, PackageName: { } pkg } && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(r.RootDirectory)) is { } app && Path.GetFileName(app).Equals(pkg, StringComparison.OrdinalIgnoreCase) ? Path.Combine(app, "current") : r.RootDirectory;
    public static InstalledRuntime? Find(IEnumerable<InstalledRuntime> rts, string? prog) => prog is null ? null : rts.FirstOrDefault(r => SamePath(r.ExecutablePath, prog) || SamePath(Path.Combine(LinkTarget(r), r.Runtime.Metadata().Executable), prog));
    public static bool IsWithin(RuntimeDefaultStatus? s, string dir) => s is { IsManaged: true, Target: { } t } && PathSafety.IsWithin(t, dir);
    public void SetDefault(InstalledRuntime r) { var link = LinkDirectory(r.Runtime); Directory.CreateDirectory(Path.GetDirectoryName(link)!); junctions.Delete(link); junctions.Create(link, LinkTarget(r)); Apply(r.Runtime); }
    /// <summary>Puts the shims ahead of the default Node.js version, or takes them away. <see cref="NodeShims.Install"/> comes first.</summary>
    public void SetProjectSwitching(bool enabled)
    {
        if (enabled && !Status(RuntimeType.Node).IsManaged) throw new InvalidOperationException("請先把一個 Node.js 版本設為預設。");
        var path = environment.GetUser(PathVariable);
        var updated = enabled ? WithEntriesFirst(path, [paths.NodeShimDirectory, .. BaseEntries(RuntimeType.Node)], environment.Expand, PathEntries(RuntimeType.Php)) : WithoutEntries(path, [paths.NodeShimDirectory], environment.Expand);
        if (updated != path) { environment.SetUser(PathVariable, updated); environment.Broadcast(); }
        if (!enabled) NodeShims.Remove(paths);
    }

    public bool Repair(RuntimeType r) => Status(r).IsManaged && Apply(r);
    public IReadOnlyList<RuntimeType> LinkedInto(string dir) => Enum.GetValues<RuntimeType>().Where(r => junctions.Target(LinkDirectory(r)) is { } t && PathSafety.IsWithin(t, dir)).ToList();
    public static string? WithoutEntriesInside(string? path, string dir, Func<string, string> expand) => FilterEntries(path, e => PathSafety.IsWithin(expand(e).Trim().Trim('"'), dir));
    public static string? WithoutEntries(string? path, IReadOnlyList<string> entries, Func<string, string> expand) { var norm = NormalizeSet(entries); return FilterEntries(path, e => norm.Contains(NormalizeEntry(e, expand))); }

    public RuntimeDefaultStatus Status(RuntimeType rt)
    {
        var (link, exe) = (LinkDirectory(rt), rt.Metadata().Executable); var normLink = Normalize(link);
        var managed = SplitPath(environment.GetUser(PathVariable)).Any(e => string.Equals(NormalizeEntry(e, environment.Expand), normLink, StringComparison.OrdinalIgnoreCase));
        var target = managed ? junctions.Target(link) : null;
        var cmds = FindCommands(Path.GetFileNameWithoutExtension(exe), normLink, target);
        var ours = cmds.FindIndex(c => string.Equals(Normalize(c.Directory), normLink, StringComparison.OrdinalIgnoreCase));
        string? changedIni = null, phprc = null;
        if (rt == RuntimeType.Php) { if (managed && environment.GetUser(IniScanVariable) is var ini && !IsOurIni(ini)) changedIni = ini ?? string.Empty; phprc = environment.GetUser(PhprcVariable) ?? environment.GetMachine(PhprcVariable); }
        return new() { Runtime = rt, IsManaged = managed, Target = target, SwitchesByProject = rt == RuntimeType.Node && managed && SwitchesByProject(), ShimsBehindDefault = rt == RuntimeType.Node && managed && ShimsBehindDefault(), TargetMissing = managed && (target is null || !File.Exists(Path.Combine(target, exe))), Effective = cmds.FirstOrDefault(), Ahead = managed && ours >= 0 ? cmds.GetRange(0, ours) : [], ChangedIniScanDirectory = changedIni, Phprc = string.IsNullOrWhiteSpace(phprc) ? null : phprc };
    }

    public void Clear(RuntimeType rt)
    {
        var (path, changed) = (environment.GetUser(PathVariable), false);
        var without = WithoutEntries(path, PathEntries(rt), environment.Expand);
        if (without != path) { environment.SetUser(PathVariable, without); changed = true; }
        if (rt == RuntimeType.Php && IsOurIni(environment.GetUser(IniScanVariable))) { environment.SetUser(IniScanVariable, ScoopIniScanDir(Status(rt).Effective)); changed = true; }
        if (changed) environment.Broadcast();
        junctions.Delete(LinkDirectory(rt));
        if (rt == RuntimeType.Node) NodeShims.Remove(paths);
    }

    public bool RemoveVariablesInside(string dir)
    {
        var (changed, path) = (false, environment.GetUser(PathVariable));
        var without = WithoutEntriesInside(path, dir, environment.Expand);
        if (without != path) { environment.SetUser(PathVariable, without); changed = true; }
        if (environment.GetUser(IniScanVariable) is { } ini && SplitPath(ini).ToList() is { Count: > 0 } parts && parts.All(p => PathSafety.IsWithin(environment.Expand(p).Trim().Trim('"'), dir))) { environment.SetUser(IniScanVariable, null); changed = true; }
        if (changed) environment.Broadcast();
        return changed;
    }

    public static string WithEntriesFirst(string? path, IReadOnlyList<string> entries, Func<string, string> expand, IReadOnlyList<string>? alsoFirst = null)
    {
        if (string.IsNullOrEmpty(path)) return string.Join(';', entries);
        var targetNorm = new string[entries.Count]; for (var i = 0; i < entries.Count; i++) targetNorm[i] = Normalize(entries[i]);
        var alsoNorm = alsoFirst is { Count: > 0 } ? NormalizeSet(alsoFirst) : null;
        var raw = path.Split(';'); var all = new List<(string Raw, int Idx, bool Also)>(raw.Length);
        foreach (var item in raw) { if (string.IsNullOrWhiteSpace(item)) continue; var n = NormalizeEntry(item, expand); var idx = IndexOf(targetNorm, n); all.Add((item, idx, idx < 0 && alsoNorm is not null && alsoNorm.Contains(n))); }
        int leadEnd = 0, nextExp = 0; var extra = false;
        while (leadEnd < all.Count && (all[leadEnd].Idx >= 0 || all[leadEnd].Also)) { var t = all[leadEnd++].Idx; if (t >= 0) { if (t == nextExp) nextExp++; else extra = true; } }
        if (!extra && nextExp == entries.Count) { var dup = false; for (var i = leadEnd; i < all.Count; i++) if (all[i].Idx >= 0) { dup = true; break; } if (!dup) return path; }
        var res = new List<string>(all.Count + entries.Count);
        for (var i = 0; i < leadEnd; i++) if (all[i].Idx < 0) res.Add(all[i].Raw);
        res.AddRange(entries);
        for (var i = leadEnd; i < all.Count; i++) if (all[i].Idx < 0) res.Add(all[i].Raw);
        return string.Join(';', res);
    }

    public static string? ScoopShimTarget(string file)
    {
        var shim = Path.ChangeExtension(file, ".shim");
        try { if (!File.Exists(shim)) return null; foreach (var l in File.ReadLines(shim)) if (l.IndexOf('=') is var eq and > 0 && l.AsSpan(0, eq).Trim().Equals("path", StringComparison.OrdinalIgnoreCase)) return l[(eq + 1)..].Trim().Trim('"') is { Length: > 0 } p && Path.IsPathFullyQualified(p) ? p : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    private bool Apply(RuntimeType rt)
    {
        var (changed, path) = (false, environment.GetUser(PathVariable));
        var updated = WithEntriesFirst(path, PathEntries(rt), environment.Expand, Enum.GetValues<RuntimeType>().Where(r => r != rt).SelectMany(PathEntries).ToList());
        if (updated != path) { environment.SetUser(PathVariable, updated); changed = true; }
        if (rt == RuntimeType.Php && !IsOurIni(environment.GetUser(IniScanVariable))) { environment.SetUser(IniScanVariable, IniScanDirectory); changed = true; }
        if (changed) environment.Broadcast();
        return changed;
    }

    private bool IsOurIni(string? v) => string.Equals(v, IniScanDirectory, StringComparison.OrdinalIgnoreCase);

    private List<PathCommand> FindCommands(string name, string normLink, string? linkTarget)
    {
        var exts = SplitPath(environment.GetMachine("PATHEXT")).Select(e => e.Trim().ToLowerInvariant()).Where(e => e.StartsWith('.')).ToArray();
        if (exts.Length == 0) exts = DefaultExts;
        List<PathCommand> found = []; HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { Normalize(paths.NodeShimDirectory) }; // the shims stand for the default version right behind them
        foreach (var (scope, val) in (ReadOnlySpan<(PathScope, string?)>)[(PathScope.Machine, environment.GetMachine(PathVariable)), (PathScope.User, environment.GetUser(PathVariable))])
            foreach (var entry in SplitPath(val))
            {
                var dir = environment.Expand(entry).Trim().Trim('"'); var normDir = Normalize(dir);
                if (!Path.IsPathFullyQualified(dir) || !seen.Add(normDir)) continue;
                if (exts.Select(ext => Path.Combine(dir, name + ext)).FirstOrDefault(File.Exists) is not { } file) continue;
                found.Add(new(file, scope, string.Equals(normDir, normLink, StringComparison.OrdinalIgnoreCase) && linkTarget is not null ? Path.Combine(linkTarget, Path.GetFileName(file)) : ScoopShimTarget(file)));
            }
        return found;
    }

    private static string? ScoopIniScanDir(PathCommand? c) => c?.Target is { } p && Path.GetDirectoryName(p) is { } r && Directory.Exists(Path.Combine(r, "cli")) ? RuntimeTerminal.CliScanDir(r) : null;
    private static string? FilterEntries(string? path, Func<string, bool> drop) { if (string.IsNullOrWhiteSpace(path)) return path; var kept = new List<string>(); var rem = false; foreach (var e in SplitPath(path)) { if (drop(e)) rem = true; else kept.Add(e); } return !rem ? path : kept.Count == 0 ? null : string.Join(';', kept); }
    private static HashSet<string> NormalizeSet(IReadOnlyList<string> f) { var s = new HashSet<string>(f.Count, StringComparer.OrdinalIgnoreCase); foreach (var x in f) s.Add(Normalize(x)); return s; }
    private static int IndexOf(string[] items, string v) { for (var i = 0; i < items.Length; i++) if (string.Equals(items[i], v, StringComparison.OrdinalIgnoreCase)) return i; return -1; }
    private static IEnumerable<string> SplitPath(string? v) => (v ?? string.Empty).Split(';').Where(e => !string.IsNullOrWhiteSpace(e));
    private static string NormalizeEntry(string e, Func<string, string> expand) => Normalize(expand(e).Trim().Trim('"'));
    private static string Normalize(string p) { try { return PathSafety.NormalizeFull(p); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return p; } }
    private static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);
}

public static class RuntimeTerminal
{
    internal static string CliScanDir(string phpRoot) { var cli = Path.Combine(phpRoot, "cli"); return $"{cli};{Path.Combine(cli, "conf.d")}"; }
    public static string? PhpIniScanDirectory(InstalledRuntime php) => Directory.Exists(Path.Combine(php.RootDirectory, "cli")) ? CliScanDir(php.RootDirectory) : null;
    public static string WindowTitle(InstalledRuntime r) => $"KuraTako · {r.DisplayName}";
    public static IReadOnlyList<string> PathEntries(InstalledRuntime r) => r.Runtime == RuntimeType.Node && NpmGlobalPrefix(r.RootDirectory) is { } p && !string.Equals(p, r.RootDirectory, StringComparison.OrdinalIgnoreCase) ? [r.RootDirectory, p] : [r.RootDirectory];

    public static string? NpmGlobalPrefix(string nodeRoot)
    {
        string[] lines; try { lines = File.ReadAllLines(Path.Combine(nodeRoot, "node_modules", "npm", "npmrc")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        string? result = null;
        foreach (var raw in lines)
        {
            var line = raw.AsSpan().Trim();
            if (line.IsEmpty || line[0] is ';' or '#' || !line.StartsWith("prefix", StringComparison.OrdinalIgnoreCase)) continue;
            var eq = line.IndexOf('='); if (eq < 0 || line[..eq].Trim().Length != 6) continue;
            var v = line[(eq + 1)..].Trim();
            if (!v.IsEmpty && v[0] is '"' or '\'') { var c = v[1..].IndexOf(v[0]); v = c >= 0 ? v.Slice(1, c) : v.Trim(v[0]); }
            else if (v.IndexOf(';') is var semi and >= 0) v = v[..semi].Trim();
            var value = ExpandNpmVariables(v.ToString());
            if (value.Length > 0 && Path.IsPathFullyQualified(value) && Directory.Exists(value)) result = value;
        }
        return result;
    }

    public static string Script(InstalledRuntime r, string workingDirectory)
    {
        var entries = PathEntries(r);
        if (entries.FirstOrDefault(e => e.Contains(';')) is { } bad) throw new InvalidOperationException($"「{bad}」的路徑含有分號（;），無法加入 PATH。請把這個版本移到名稱沒有分號的資料夾。");
        var sb = new StringBuilder($"$env:PATH = {SafeFormat.PowerShellQuote(string.Concat(entries.Select(e => e + ";")))} + $env:PATH; ");
        if (r.Runtime == RuntimeType.Php) sb.Append(PhpIniScanDirectory(r) is { } scan ? $"$env:PHP_INI_SCAN_DIR = {SafeFormat.PowerShellQuote(scan)}; " : "Remove-Item Env:PHP_INI_SCAN_DIR -ErrorAction Ignore; ").Append("Remove-Item Env:PHPRC -ErrorAction Ignore; ");
        return sb.Append($"Set-Location -LiteralPath {SafeFormat.PowerShellQuote(workingDirectory)}; Write-Host {SafeFormat.PowerShellQuote($"這個終端機使用 {r.DisplayName}：{r.ExecutablePath}")}").ToString();
    }

    private static string ExpandNpmVariables(string v)
    {
        if (!v.Contains("${", StringComparison.Ordinal)) return v;
        var res = new StringBuilder(v.Length);
        for (var i = 0; i < v.Length; i++) { var end = v[i] == '$' && i + 1 < v.Length && v[i + 1] == '{' ? v.IndexOf('}', i + 2) : -1; if (end < 0) res.Append(v[i]); else { res.Append(Environment.GetEnvironmentVariable(v[(i + 2)..end]) ?? string.Empty); i = end; } }
        return res.ToString();
    }
}

public enum PhpExtensionGroup { Database, Common }
public sealed record PhpExtension(string Name, string Purpose, PhpExtensionGroup Group, IReadOnlyList<string> Names) { public PhpExtension(string name, string purpose, PhpExtensionGroup group) : this(name, purpose, group, [name]) { } }
public sealed record PhpExtensionState(PhpExtension Extension, string? FileName, string? EnabledIn, bool Selected) { public bool Available => FileName is not null; public bool Enabled => EnabledIn is not null || Selected; }
public sealed record PhpExtensionSettings(string PhpDirectory, string ConfigFile, string ExtensionDirectory, bool SetsExtensionDirectory, IReadOnlyList<PhpExtensionState> Extensions, IReadOnlyList<string> OtherExtensions) { public bool ExtensionDirectoryExists => Directory.Exists(ExtensionDirectory); public IReadOnlyList<PhpExtensionState> Duplicates => Extensions.Where(s => s.Selected && s.EnabledIn is not null).ToList(); }
public sealed record PhpIniFacts(IReadOnlyList<string> Extensions, string? ExtensionDirectory);

public static class PhpExtensions
{
    public const string FileName = "kuratako.ini";
    public static IReadOnlyList<PhpExtension> Catalog { get; } =
    [
        new("pdo_mysql", "MySQL、MariaDB（PDO，框架常用）", PhpExtensionGroup.Database), new("mysqli", "MySQL、MariaDB（mysqli）", PhpExtensionGroup.Database),
        new("pdo_pgsql", "PostgreSQL（PDO）", PhpExtensionGroup.Database), new("pgsql", "PostgreSQL（pgsql）", PhpExtensionGroup.Database),
        new("pdo_sqlite", "SQLite（PDO）", PhpExtensionGroup.Database), new("sqlite3", "SQLite（sqlite3）", PhpExtensionGroup.Database),
        new("openssl", "HTTPS 與加密，Composer 需要", PhpExtensionGroup.Common), new("mbstring", "多位元組字串（中文等）", PhpExtensionGroup.Common),
        new("curl", "HTTP 連線", PhpExtensionGroup.Common), new("zip", "ZIP 壓縮檔，Composer 使用", PhpExtensionGroup.Common),
        new("fileinfo", "判斷檔案類型", PhpExtensionGroup.Common), new("intl", "國際化（日期、數字、排序）", PhpExtensionGroup.Common),
        new("gd", "圖片處理", PhpExtensionGroup.Common, ["gd", "gd2"]), new("sodium", "現代加密函式", PhpExtensionGroup.Common),
    ];
    public static IReadOnlySet<string> Recommended { get; } = new HashSet<string>(["pdo_mysql", "mysqli", "pdo_pgsql", "pdo_sqlite", "openssl", "mbstring", "curl", "zip", "fileinfo"], StringComparer.Ordinal);
    public static IReadOnlyList<string> Essential { get; } = ["openssl", "mbstring", "curl", "fileinfo"];
    private static readonly string[] PdoDrivers = ["pdo_mysql", "pdo_pgsql", "pdo_sqlite"];
    private static readonly HashSet<string> CatalogNames = Catalog.SelectMany(e => e.Names).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static string ConfigFile(string phpDir) => Path.Combine(phpDir, "cli", "conf.d", FileName);
    public static IReadOnlyList<string> EnableRecommendedForNewInstall(string phpDir) => File.Exists(ConfigFile(phpDir)) ? [] : EnableRecommended(Read(phpDir));
    public static IReadOnlyList<string> FilesToEnable(PhpExtensionSettings s, IReadOnlySet<string> chosen) => s.Extensions.Where(x => chosen.Contains(x.Extension.Name) && x.FileName is not null && x.EnabledIn is null).Select(x => x.FileName!).ToList();

    public static IReadOnlyList<string> MissingEssentials(PhpExtensionSettings s)
    {
        var missing = s.Extensions.Where(x => Essential.Contains(x.Extension.Name) && x.Available && !x.Enabled).Select(x => x.Extension.Name).ToList();
        var drivers = s.Extensions.Where(x => PdoDrivers.Contains(x.Extension.Name) && x.Available).ToList();
        if (drivers.Count > 0 && !drivers.Any(d => d.Enabled)) missing.Add(string.Join("／", drivers.Select(d => d.Extension.Name)));
        return missing;
    }

    public static IReadOnlyList<string> EnableRecommended(PhpExtensionSettings s)
    {
        Save(s, s.Extensions.Where(x => x.Selected).Select(x => x.Extension.Name).Concat(Recommended).ToHashSet(StringComparer.Ordinal));
        return s.Extensions.Where(x => Recommended.Contains(x.Extension.Name) && x.Available && !x.Enabled).Select(x => x.Extension.Name).ToList();
    }

    public static IReadOnlyList<string> IniFiles(string phpDir)
    {
        List<string> files = [];
        if (new[] { "php-cli.ini", "php.ini" }.Select(n => Path.Combine(phpDir, n)).FirstOrDefault(File.Exists) is { } main) files.Add(main);
        var (ours, cli) = (ConfigFile(phpDir), Path.Combine(phpDir, "cli"));
        foreach (var f in (ReadOnlySpan<string>)[cli, Path.Combine(cli, "conf.d")])
            if (Directory.Exists(f)) files.AddRange(Directory.EnumerateFiles(f).Where(p => Path.GetFileName(p).EndsWith(".ini", StringComparison.Ordinal) && !string.Equals(p, ours, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal));
        return files;
    }

    public static PhpExtensionSettings Read(string phpDir)
    {
        var enabledIn = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); string? extDir = null;
        foreach (var file in IniFiles(phpDir)) { if (ReadFacts(file) is not { } f) continue; var rel = Path.GetRelativePath(phpDir, file); foreach (var v in f.Extensions) enabledIn.TryAdd(NormalizeName(v), rel); if (f.ExtensionDirectory is { } dir) extDir = dir; }
        var extPath = extDir is null ? Path.Combine(phpDir, "ext") : Path.GetFullPath(Path.Combine(phpDir, extDir));
        var config = ConfigFile(phpDir); var ours = ReadFacts(config)?.Extensions ?? [];
        var selected = ours.Select(NormalizeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var states = Catalog.Select(e => new PhpExtensionState(e, e.Names.Select(n => $"php_{n}.dll").FirstOrDefault(f => File.Exists(Path.Combine(extPath, f))), e.Names.Select(n => enabledIn.GetValueOrDefault(n)).FirstOrDefault(f => f is not null), e.Names.Any(selected.Contains))).ToList();
        return new(phpDir, config, extPath, extDir is null, states, ours.Where(v => { var n = NormalizeName(v); return !enabledIn.ContainsKey(n) && !CatalogNames.Contains(n); }).ToList());
    }

    public static void Save(PhpExtensionSettings s, IReadOnlySet<string> chosen)
    {
        var files = FilesToEnable(s, chosen);
        if (files.Count == 0 && s.OtherExtensions.Count == 0) { if (File.Exists(s.ConfigFile)) File.Delete(s.ConfigFile); RemoveEmptyFolders(s.ConfigFile); return; }
        AtomicFile.WriteAllText(s.ConfigFile, Render(s.SetsExtensionDirectory, [.. files, .. s.OtherExtensions]));
    }

    public static string Render(bool setsExtDir, IEnumerable<string> extensions)
    {
        var text = new StringBuilder("; 由 KuraTako 產生：版本中心「PHP 擴充」勾選的擴充。\r\n; 請在 KuraTako 中變更，這裡的修改會在下次儲存時被覆寫。\r\n");
        if (setsExtDir) text.Append("extension_dir = \"ext\"\r\n");
        foreach (var raw in extensions) { var ext = SafeFormat.StripLineBreaks(raw).Replace("\"", string.Empty, StringComparison.Ordinal); if (ext.Length > 0) text.Append("extension=").Append(ext.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') ? ext : $"\"{ext}\"").Append("\r\n"); }
        return text.ToString();
    }

    public static PhpIniFacts Parse(string text)
    {
        List<string> extensions = []; string? extDir = null; var skipping = false; var span = text.AsSpan();
        for (var pos = 0; pos < span.Length;)
        {
            var c0 = span[pos];
            if (c0 is '\r' or '\n') { pos++; continue; }
            if (c0 > ' ' && c0 != '[' && (c0 | 0x20) != 'e' && c0 != '\uFEFF') { var skip = span[pos..].IndexOfAny('\r', '\n'); if (skip < 0) break; pos += skip + 1; if (pos < span.Length && span[pos - 1] == '\r' && span[pos] == '\n') pos++; continue; }
            var nl = span[pos..].IndexOfAny('\r', '\n'); var end = nl < 0 ? span.Length : pos + nl; var line = span[pos..end];
            pos = end + (end + 1 < span.Length && span[end] == '\r' && span[end + 1] == '\n' ? 2 : 1);
            var s = 0; while (s < line.Length && (char.IsWhiteSpace(line[s]) || line[s] == '\uFEFF')) s++;
            if (s >= line.Length) continue; line = line[s..].TrimEnd();
            if (line[0] is ';' or '#') continue;
            if (line[0] == '[') { var sec = line.TrimStart('[').TrimStart(); skipping = sec.StartsWith("PATH=", StringComparison.OrdinalIgnoreCase) || sec.StartsWith("HOST=", StringComparison.OrdinalIgnoreCase); continue; }
            if (skipping || (line[0] | 0x20) != 'e') continue;
            var eq = line.IndexOf('='); if (eq <= 0) continue;
            var key = line[..eq].Trim(); var isExt = key.Equals("extension", StringComparison.OrdinalIgnoreCase);
            if (!isExt && !key.Equals("extension_dir", StringComparison.OrdinalIgnoreCase)) continue;
            var val = ExtractValue(line[(eq + 1)..]);
            if (!val.IsEmpty) { if (isExt) extensions.Add(val.ToString()); else extDir = val.ToString(); }
        }
        return new(extensions, extDir);
    }

    public static string NormalizeName(string v) { var n = v[(v.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant(); if (n.EndsWith(".dll", StringComparison.Ordinal)) n = n[..^4]; return n.StartsWith("php_", StringComparison.Ordinal) ? n[4..] : n; }
    private static ReadOnlySpan<char> ExtractValue(ReadOnlySpan<char> raw) { var v = raw.Trim(); if (!v.IsEmpty && v[0] is '"' or '\'') { var end = v[1..].IndexOf(v[0]); return end > 0 ? v.Slice(1, end) : default; } var c = v.IndexOf(';'); return (c >= 0 ? v[..c] : v).Trim(); }
    private static PhpIniFacts? ReadFacts(string f) { try { return File.Exists(f) ? Parse(File.ReadAllText(f)) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    private static void RemoveEmptyFolders(string cfg) { var confD = new DirectoryInfo(Path.GetDirectoryName(cfg)!); var cli = confD.Parent!; if (!cli.Exists || cli.Attributes.HasFlag(FileAttributes.ReparsePoint)) return; foreach (var f in (ReadOnlySpan<DirectoryInfo>)[confD, cli]) { f.Refresh(); if (!f.Exists || f.Attributes.HasFlag(FileAttributes.ReparsePoint) || f.EnumerateFileSystemInfos().Any()) return; f.Delete(); } }
}

public enum VersionSyntax { Npm, Composer }

public sealed class VersionRange
{
    private enum Kind { AtLeast, Above, AtMost, Below, Exactly, Not, Outside, LongTermSupport, Never }
    private readonly record struct Ver(int Major, int Minor, int Patch)
    {
        public int CompareTo(SemanticVersion v) => Major != v.Major ? Major.CompareTo(v.Major) : Minor != v.Minor ? Minor.CompareTo(v.Minor) : Patch.CompareTo(v.Patch);
        public bool FitsPack => ((uint)Major | (uint)Minor | (uint)Patch) < PackLimit;
        public ulong Pack => ((ulong)(uint)Major << 42) | ((ulong)(uint)Minor << 21) | (uint)Patch;
    }
    private readonly record struct Condition(Kind Kind, Ver Version, bool HasUpper = false, Ver Upper = default)
    {
        public bool Matches(SemanticVersion v) => Kind switch { Kind.AtLeast => Version.CompareTo(v) <= 0, Kind.Above => Version.CompareTo(v) < 0, Kind.AtMost => Version.CompareTo(v) >= 0, Kind.Below => Version.CompareTo(v) > 0, Kind.Exactly => Version.CompareTo(v) == 0, Kind.Not => Version.CompareTo(v) != 0, Kind.Outside => Version.CompareTo(v) > 0 || (HasUpper && Upper.CompareTo(v) <= 0), Kind.LongTermSupport => v.Major >= 4 && v.Major % 2 == 0, _ => false };
    }
    private readonly record struct Interval(ulong Lo, ulong Hi);
    private readonly record struct Partial(int? Major, int? Minor, int? Patch, bool HasWildcard)
    {
        public int Count => Major is null ? 0 : Minor is null ? 1 : Patch is null ? 2 : 3;
        public Ver Lower => new(Major ?? 0, Minor ?? 0, Patch ?? 0);
        public Ver? Next => Count switch { 1 => NextMajor(Major!.Value), 2 => NextMinor(Major!.Value, Minor!.Value), _ => NextPatch(Major ?? 0, Minor ?? 0, Patch ?? 0) };
    }

    private const int PackLimit = 1 << 21;
    private const ulong MaxPacked = ((ulong)(PackLimit - 1) << 42) | ((ulong)(PackLimit - 1) << 21) | (PackLimit - 1);
    private static bool FitsPack(SemanticVersion v) => ((uint)v.Major | (uint)v.Minor | (uint)v.Patch) < PackLimit;
    private static ulong Pack(SemanticVersion v) => ((ulong)(uint)v.Major << 42) | ((ulong)(uint)v.Minor << 21) | (uint)v.Patch;
    private static Ver? NextMajor(int m) => m < int.MaxValue ? new(m + 1, 0, 0) : null;
    private static Ver? NextMinor(int m, int n) => n < int.MaxValue ? new(m, n + 1, 0) : NextMajor(m);
    private static Ver? NextPatch(int m, int n, int p) => p < int.MaxValue ? new(m, n, p + 1) : NextMinor(m, n);

    private readonly Condition[][] _alternatives;
    private readonly Interval[]? _fast;
    private VersionRange(Condition[][] alts, Interval[]? fast = null) { _alternatives = alts; _fast = fast ?? CompileFast(alts); }
    public static VersionRange Any { get; } = new([[]], [new(0, MaxPacked)]);
    public static VersionRange LongTermSupport { get; } = new([[new(Kind.LongTermSupport, default)]], null);

    public bool Contains(SemanticVersion version)
    {
        if (_fast is { } fast && FitsPack(version)) { var k = Pack(version); for (var i = 0; i < fast.Length; i++) if (k >= fast[i].Lo && k <= fast[i].Hi) return true; return false; }
        for (var i = 0; i < _alternatives.Length; i++) { var ok = true; foreach (var c in _alternatives[i]) if (!c.Matches(version)) { ok = false; break; } if (ok) return true; }
        return false;
    }

    private static Interval[]? CompileFast(Condition[][] alts)
    {
        var intervals = new Interval[alts.Length]; var count = 0;
        for (var i = 0; i < alts.Length; i++)
        {
            ulong lo = 0, hi = MaxPacked; var empty = false;
            foreach (var c in alts[i])
            {
                if (c.Kind is Kind.Not or Kind.Outside or Kind.LongTermSupport) return null;
                if (c.Kind == Kind.Never) { empty = true; break; }
                if (!c.Version.FitsPack) return null;
                var k = c.Version.Pack;
                switch (c.Kind) { case Kind.AtLeast: if (k > lo) lo = k; break; case Kind.Above: if (k == MaxPacked) empty = true; else if (k + 1 > lo) lo = k + 1; break; case Kind.AtMost: if (k < hi) hi = k; break; case Kind.Below: if (k == 0) empty = true; else if (k - 1 < hi) hi = k - 1; break; case Kind.Exactly: if (k > lo) lo = k; if (k < hi) hi = k; break; }
            }
            if (!empty && lo <= hi) intervals[count++] = new(lo, hi);
        }
        return count == intervals.Length ? intervals : intervals[..count];
    }

    public static VersionRange? Parse(string? text, VersionSyntax syntax)
    {
        if (text is null) return syntax == VersionSyntax.Npm ? Any : null;
        var span = text.AsSpan().Trim();
        if (span.IsEmpty) return syntax == VersionSyntax.Npm ? Any : null;
        var sep0 = syntax == VersionSyntax.Npm ? span.IndexOf("||", StringComparison.Ordinal) : span.IndexOf('|');
        if (sep0 < 0) return ParseAlternative(span, syntax, out var single) ? new([single]) : null;
        List<Condition[]> parsed = new(4);
        for (var pos = 0; ;)
        {
            var sepIdx = syntax == VersionSyntax.Npm ? span[pos..].IndexOf("||", StringComparison.Ordinal) : span[pos..].IndexOf('|');
            var sepLen = sepIdx < 0 ? 0 : syntax == VersionSyntax.Npm ? 2 : (pos + sepIdx + 1 < span.Length && span[pos + sepIdx + 1] == '|' ? 2 : 1);
            if (!ParseAlternative(sepIdx < 0 ? span[pos..] : span.Slice(pos, sepIdx), syntax, out var conds)) return null;
            parsed.Add(conds);
            if (sepIdx < 0) break;
            pos += sepIdx + sepLen;
        }
        return new([.. parsed]);
    }

    private static bool ParseAlternative(ReadOnlySpan<char> alt, VersionSyntax syntax, out Condition[] result)
    {
        result = [];
        Span<Range> ranges = stackalloc Range[16]; var n = 0;
        for (var i = 0; i < alt.Length;) { while (i < alt.Length && alt[i] is ' ' or '\t' or ',') i++; if (i >= alt.Length) break; var s = i; while (i < alt.Length && alt[i] is not (' ' or '\t' or ',')) i++; if (n >= ranges.Length) return false; ranges[n++] = s..i; }
        if (n == 0) return syntax == VersionSyntax.Npm;
        Span<Condition> buf = stackalloc Condition[32]; var cnt = 0;
        for (var i = 0; i < n; i++)
        {
            if (i + 2 < n && alt[ranges[i + 1]] is "-") { if (!AddHyphen(alt[ranges[i]], alt[ranges[i + 2]], buf, ref cnt)) return false; i += 2; continue; }
            var tok = alt[ranges[i]]; var opLen = MatchOpLen(tok);
            ReadOnlySpan<char> op = tok[..opLen], ver = opLen == tok.Length && opLen > 0 && i + 1 < n ? alt[ranges[++i]] : tok[opLen..];
            if (!AddCond(op, ver, syntax, buf, ref cnt)) return false;
        }
        result = cnt == 0 ? [] : buf[..cnt].ToArray(); return true;
    }

    private static int MatchOpLen(ReadOnlySpan<char> s) => s.IsEmpty ? 0 : s[0] switch { '>' => s.Length > 1 && s[1] == '=' ? 2 : 1, '<' => s.Length > 1 && s[1] is '=' or '>' ? 2 : 1, '=' => s.Length > 1 && s[1] == '=' ? 2 : 1, '!' => s.Length > 1 && s[1] == '=' ? 2 : 0, '~' => s.Length > 1 && s[1] == '>' ? 2 : 1, '^' => 1, _ => 0 };

    private static bool AddCond(ReadOnlySpan<char> op, ReadOnlySpan<char> ver, VersionSyntax syntax, Span<Condition> buf, ref int cnt)
    {
        if (!TryParsePartial(ver, out var p)) return false;
        var npm = syntax == VersionSyntax.Npm;
        if (p.Count == 0) return op is "" or "=" or "==" or ">=" or "<=" or "^" or "~" or "~>";
        switch (op)
        {
            case "" or "=" or "==": if (p.Count == 3 || (!npm && !p.HasWildcard)) buf[cnt++] = new(Kind.Exactly, p.Lower); else AddBetween(p.Lower, p.Next, buf, ref cnt); return true;
            case ">=": buf[cnt++] = new(Kind.AtLeast, p.Lower); return true;
            case "<": buf[cnt++] = new(Kind.Below, p.Lower); return true;
            case ">": buf[cnt++] = npm && p.Count < 3 ? (p.Next is { } gt ? new(Kind.AtLeast, gt) : new(Kind.Never, default)) : new(Kind.Above, p.Lower); return true;
            case "<=": if (npm && p.Count < 3) { if (p.Next is { } le) buf[cnt++] = new(Kind.Below, le); } else buf[cnt++] = new(Kind.AtMost, p.Lower); return true;
            case "!=" or "<>": buf[cnt++] = p.HasWildcard || (npm && p.Count < 3) ? (p.Next is { } up ? new(Kind.Outside, p.Lower, true, up) : new(Kind.Outside, p.Lower)) : new(Kind.Not, p.Lower); return true;
            case "~" or "~>": AddBetween(p.Lower, p.Count == 3 || (p.Count == 2 && npm) ? NextMinor(p.Major!.Value, p.Minor!.Value) : NextMajor(p.Major!.Value), buf, ref cnt); return true;
            case "^": AddBetween(p.Lower, p.Major > 0 ? NextMajor(p.Major.Value) : p.Count == 1 ? new(1, 0, 0) : p.Minor > 0 ? NextMinor(0, p.Minor.Value) : p.Count == 2 ? new(0, 1, 0) : NextPatch(0, 0, p.Patch!.Value), buf, ref cnt); return true;
            default: return false;
        }
    }

    private static bool AddHyphen(ReadOnlySpan<char> from, ReadOnlySpan<char> to, Span<Condition> buf, ref int cnt)
    {
        if (!TryParsePartial(from, out var lo) || !TryParsePartial(to, out var hi)) return false;
        if (lo.Count > 0) buf[cnt++] = new(Kind.AtLeast, lo.Lower);
        if (hi.Count == 3) buf[cnt++] = new(Kind.AtMost, hi.Lower); else if (hi.Count > 0 && hi.Next is { } n) buf[cnt++] = new(Kind.Below, n);
        return true;
    }

    private static void AddBetween(Ver lo, Ver? hi, Span<Condition> buf, ref int cnt) { buf[cnt++] = new(Kind.AtLeast, lo); if (hi is { } u) buf[cnt++] = new(Kind.Below, u); }

    private static bool TryParsePartial(ReadOnlySpan<char> text, out Partial partial)
    {
        partial = default; var t = text.Trim();
        if (t.IndexOf('@') is var at and >= 0) t = t[..at];
        if (t.IndexOf('+') is var plus and >= 0) t = t[..plus];
        if (t.Length > 0 && t[0] is 'v' or 'V') t = t[1..];
        if (t.IndexOf('-') is var dash and > 0) t = t[..dash];
        if (t.Length == 0) return false;
        Span<int?> parts = [null, null, null]; int count = 0; var wild = false;
        foreach (var r in t.Split('.'))
        {
            var part = t[r]; if (count == 4) return false;
            if (part is "x" or "X" or "*") wild = true;
            else
            {
                if (wild || part.Length == 0) return false;
                long acc = 0;
                for (var j = 0; j < part.Length; j++) { var d = (uint)(part[j] - '0'); if (d > 9) return false; acc = acc * 10 + d; if (acc > int.MaxValue) return false; }
                if (count < 3) parts[count] = (int)acc;
            }
            count++;
        }
        partial = new(parts[0], parts[0] is null ? null : parts[1], parts[1] is null ? null : parts[2], wild); return true;
    }
}

public sealed record RuntimeRelease(RuntimeType Runtime, string Version, string? Build, string FileName, IReadOnlyList<Uri> Urls, string? Sha256, Uri? ChecksumUrl, string? Lts = null, DateOnly? Date = null, string? Size = null)
{
    public string Version { get => field; init { field = value; SemanticVersion = new(value); } } = Version;
    public SemanticVersion SemanticVersion { get; private set; } = new(Version);
    public string FolderName => Build == "NTS" ? $"{Version}-nts" : Version;
    public string DisplayName => Build is { } b ? $"{Runtime.DisplayName()} {Version}（{b}）" : $"{Runtime.DisplayName()} {Version}";
}

public static class RuntimeReleases
{
    public static readonly Uri PhpIndex = new("https://downloads.php.net/~windows/releases/releases.json"), NodeIndex = new("https://nodejs.org/dist/index.json");
    private const string PhpDownloads = "https://downloads.php.net/~windows/releases/", NodeDownloads = "https://nodejs.org/dist/";
    public static Uri Index(RuntimeType r) => r == RuntimeType.Php ? PhpIndex : NodeIndex;
    public static IReadOnlyList<RuntimeRelease> Parse(RuntimeType r, string json, Architecture os) => r == RuntimeType.Php ? ParsePhp(json, os) : ParseNode(json, os);
    public static bool IsSha256(string value) => IsSha256Span(value);

    public static IReadOnlyList<RuntimeRelease> ParsePhp(string json, Architecture os)
    {
        var arch = os == Architecture.X86 ? "x86" : "x64"; List<RuntimeRelease> releases = [];
        using var doc = JsonDocument.Parse(json); if (doc.RootElement.ValueKind != JsonValueKind.Object) return releases;
        foreach (var line in doc.RootElement.EnumerateObject())
        {
            if (line.Value.ValueKind != JsonValueKind.Object || Str(line.Value, "version") is not { } ver || !IsReleaseVersion(ver)) continue;
            foreach (var b in line.Value.EnumerateObject())
            {
                var p = b.Name.Split('-');
                if (p.Length != 3 || p[2] != arch || p[0] is not ("ts" or "nts") || b.Value.ValueKind != JsonValueKind.Object || !b.Value.TryGetProperty("zip", out var zip) || zip.ValueKind != JsonValueKind.Object || Str(zip, "path") is not { } path || !IsPlainFileName(path) || Str(zip, "sha256") is not { } sha || !IsSha256(sha)) continue;
                releases.Add(new(RuntimeType.Php, ver, p[0] == "ts" ? "TS" : "NTS", path, [new(PhpDownloads + path), new(PhpDownloads + "archives/" + path)], sha.ToLowerInvariant(), null, Date: Str(b.Value, "mtime") is { } mt && DateTimeOffset.TryParse(mt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? DateOnly.FromDateTime(d.UtcDateTime) : null, Size: Str(zip, "size")));
            }
        }
        releases.Sort((a, b) => b.SemanticVersion.CompareTo(a.SemanticVersion) is var c && c != 0 ? c : (a.Build == "NTS").CompareTo(b.Build == "NTS"));
        return releases;
    }

    public static IReadOnlyList<RuntimeRelease> ParseNode(string json, Architecture os)
    {
        var rented = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(json.Length));
        try { return ParseNodeUtf8(rented.AsSpan(0, Encoding.UTF8.GetBytes(json, rented)), os); }
        finally { ArrayPool<byte>.Shared.Return(rented); }
    }

    private static List<RuntimeRelease> ParseNodeUtf8(ReadOnlySpan<byte> utf8, Architecture os)
    {
        List<RuntimeRelease> releases = []; var r = new Utf8JsonReader(utf8);
        if (!r.Read() || r.TokenType != JsonTokenType.StartArray) return releases;
        bool preferArm = os == Architecture.Arm64, wantX86 = os == Architecture.X86, sorted = true; SemanticVersion prev = default;
        while (r.Read() && r.TokenType != JsonTokenType.EndArray)
        {
            if (r.TokenType != JsonTokenType.StartObject) { r.Skip(); continue; }
            string? tag = null, lts = null; DateOnly? date = null; int found = 0;
            while (r.Read() && r.TokenType != JsonTokenType.EndObject)
            {
                if (r.TokenType != JsonTokenType.PropertyName) continue;
                if (r.ValueTextEquals("version"u8)) { r.Read(); if (r.TokenType == JsonTokenType.String) tag = r.GetString(); else r.Skip(); }
                else if (r.ValueTextEquals("lts"u8)) { r.Read(); if (r.TokenType == JsonTokenType.String) lts = r.GetString(); else r.Skip(); }
                else if (r.ValueTextEquals("date"u8)) { r.Read(); if (r.TokenType == JsonTokenType.String) date = TryParseIsoDate(r.ValueSpan); else r.Skip(); }
                else if (r.ValueTextEquals("files"u8)) { r.Read(); if (r.TokenType != JsonTokenType.StartArray) { r.Skip(); continue; } while (r.Read() && r.TokenType != JsonTokenType.EndArray) { if (r.TokenType != JsonTokenType.String) { r.Skip(); continue; } if (wantX86) { if (r.ValueTextEquals("win-x86-zip"u8)) found |= 1; } else if (preferArm) { if (r.ValueTextEquals("win-arm64-zip"u8)) found |= 1; else if (r.ValueTextEquals("win-x64-zip"u8)) found |= 2; } else if (r.ValueTextEquals("win-x64-zip"u8)) found |= 1; } }
                else { r.Read(); r.Skip(); }
            }
            if (found == 0 || tag is null || tag.Length < 2 || tag[0] != 'v' || !IsReleaseVersion(tag.AsSpan(1))) continue;
            var file = $"node-{tag}-{(wantX86 ? "win-x86" : preferArm && (found & 1) != 0 ? "win-arm64" : "win-x64")}.zip";
            var rel = new RuntimeRelease(RuntimeType.Node, tag[1..], null, file, [new($"{NodeDownloads}{tag}/{file}")], null, new($"{NodeDownloads}{tag}/SHASUMS256.txt"), lts, date);
            if (releases.Count > 0 && rel.SemanticVersion > prev) sorted = false;
            prev = rel.SemanticVersion; releases.Add(rel);
        }
        if (!sorted) releases.Sort((a, b) => b.SemanticVersion.CompareTo(a.SemanticVersion));
        return releases;
    }

    public static IReadOnlyList<RuntimeRelease> NewestOfEachLine(IEnumerable<RuntimeRelease> releases)
    {
        var best = new Dictionary<(int, int, string?), RuntimeRelease>();
        foreach (var r in releases) { var key = (r.SemanticVersion.Major, r.Runtime == RuntimeType.Php ? r.SemanticVersion.Minor : -1, r.Build); if (!best.TryGetValue(key, out var cur) || r.SemanticVersion > cur.SemanticVersion) best[key] = r; }
        var list = best.Values.ToList();
        list.Sort((a, b) => b.SemanticVersion.CompareTo(a.SemanticVersion) is var c && c != 0 ? c : (a.Build == "NTS").CompareTo(b.Build == "NTS"));
        return list;
    }

    public static string? FindChecksum(string shasums, string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || fileName.AsSpan().IndexOfAny('\r', '\n') >= 0) return null;
        var span = shasums.AsSpan(); var fn = fileName.AsSpan();
        var tailLen = Math.Min(fn.Length, 10); var leadLen = fn.Length - tailLen; var tail = fn[leadLen..];
        for (var pos = leadLen; pos < span.Length;)
        {
            var rel = span[pos..].IndexOf(tail, StringComparison.Ordinal); if (rel < 0) return null;
            var hit = pos + rel - leadLen;
            if (leadLen > 0 && !span.Slice(hit, leadLen).SequenceEqual(fn[..leadLen])) { pos += rel + 1; continue; }
            var nl = span[(hit + fn.Length)..].IndexOfAny('\r', '\n');
            var lineEnd = nl < 0 ? span.Length : hit + fn.Length + nl;
            if (!span[(hit + fn.Length)..lineEnd].IsWhiteSpace()) { pos += rel + 1; continue; }
            pos = lineEnd + 1 + leadLen;
            var before = span[(span[..hit].LastIndexOfAny('\r', '\n') + 1)..hit];
            while (!before.IsEmpty && before[^1] == '*') before = before[..^1];
            if (before.IsEmpty || !char.IsWhiteSpace(before[^1])) continue;
            var sha = before.Trim();
            if (IsSha256Span(sha)) return string.Create(64, sha, static (dst, src) => { for (var i = 0; i < 64; i++) dst[i] = (uint)(src[i] - 'A') <= 5 ? (char)(src[i] + 32) : src[i]; });
        }
        return null;
    }

    private static bool IsSha256Span(ReadOnlySpan<char> v) { if (v.Length != 64) return false; foreach (var c in v) if (!char.IsAsciiHexDigit(c)) return false; return true; }
    private static DateOnly? TryParseIsoDate(ReadOnlySpan<byte> b) { if (b.Length != 10 || b[4] != '-' || b[7] != '-') return null; static int D(ReadOnlySpan<byte> s) { var v = 0; foreach (var c in s) { if ((uint)(c - '0') > 9) return -1; v = v * 10 + (c - '0'); } return v; } var (y, m, d) = (D(b[..4]), D(b[5..7]), D(b[8..10])); return y >= 1 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m) ? new(y, m, d) : null; }
    private static bool IsReleaseVersion(ReadOnlySpan<char> v) { if (v.IsEmpty || v.Length > 96 || !char.IsAsciiDigit(v[0]) || v[^1] == '.') return false; var dot = false; foreach (var c in v) { if (c == '.') { if (dot) return false; dot = true; } else if (char.IsAsciiDigit(c)) dot = false; else return false; } return true; }
    private static bool IsPlainFileName(string n) => PathSafety.IsSafePathComponent(n) && n.Length > 4 && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && n.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
    private static string? Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public enum RuntimeDownloadStage { Checksum, Downloading, Verifying, Extracting, Finishing }
public readonly record struct RuntimeDownloadProgress(RuntimeDownloadStage Stage, long Received = 0, long? Total = null);

public sealed class RuntimeInstaller(StoragePaths paths, HttpClient http)
{
    public static IReadOnlyList<TimeSpan> MoveRetryDelays { get; } = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];
    public TimeSpan StallTimeout { get; init; } = TimeSpan.FromSeconds(60);
    private const int ReportEvery = 256 * 1024;
    public string TargetDirectory(RuntimeRelease r) => paths.ManagedRuntimeDirectory(r.Runtime, r.FolderName);
    public static bool CreatePhpIni(string phpDir) { var (ini, tpl) = (Path.Combine(phpDir, "php.ini"), Path.Combine(phpDir, "php.ini-development")); if (File.Exists(ini) || !File.Exists(tpl)) return false; File.Copy(tpl, ini); return true; }

    public async Task<string> InstallAsync(RuntimeRelease release, IProgress<RuntimeDownloadProgress>? progress = null, Action<string>? log = null, IReadOnlySet<string>? phpExtensions = null, CancellationToken cancellationToken = default)
    {
        var ct = cancellationToken; var target = TargetDirectory(release);
        if (Directory.Exists(target)) throw new InvalidOperationException($"{release.DisplayName} 已經下載過了（{target}）。");
        TryDelete(paths.DownloadsDirectory);
        var staging = Path.Combine(paths.DownloadsDirectory, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(staging);
        try
        {
            var expected = release.Sha256;
            if (expected is null) { progress?.Report(new(RuntimeDownloadStage.Checksum)); var url = release.ChecksumUrl ?? throw new InvalidDataException($"沒有 {release.DisplayName} 的 SHA-256。"); log?.Invoke($"讀取 {url}"); expected = RuntimeReleases.FindChecksum(await http.GetStringAsync(url, ct), release.FileName) ?? throw new InvalidDataException($"官方的 SHA256SUMS 中沒有 {release.FileName}，無法確認下載的檔案。"); }
            var zip = Path.Combine(staging, release.FileName);
            var actual = await DownloadAsync(release, zip, progress, log, ct);
            progress?.Report(new(RuntimeDownloadStage.Verifying));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"下載的檔案與官方公布的 SHA-256 不符，可能不完整或遭到竄改，已刪除。預期 {expected}，實際 {actual}。");
            log?.Invoke($"SHA-256 與官方公布的相符：{actual}");
            var extracted = Path.Combine(staging, "files"); log?.Invoke("解壓縮…");
            await ExtractAsync(zip, extracted, progress, ct);
            progress?.Report(new(RuntimeDownloadStage.Finishing));
            var root = new DirectoryInfo(extracted).GetFileSystemInfos() is [DirectoryInfo only] ? only.FullName : extracted;
            var exe = release.Runtime.Metadata().Executable;
            if (!File.Exists(Path.Combine(root, exe))) throw new InvalidDataException($"壓縮檔中沒有 {exe}，不是預期的 {release.DisplayName}。");
            if (release.Runtime == RuntimeType.Php) { if (CreatePhpIni(root)) log?.Invoke("以 php.ini-development 建立 php.ini（開發用的預設值）"); if (phpExtensions is { Count: > 0 }) { var s = PhpExtensions.Read(root); PhpExtensions.Save(s, phpExtensions); log?.Invoke($"啟用擴充：{string.Join("、", PhpExtensions.FilesToEnable(s, phpExtensions))}"); } }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            for (var i = 0; ; i++) try { Directory.Move(root, target); break; } catch (Exception e) when (e is IOException or UnauthorizedAccessException && i < MoveRetryDelays.Count && !Directory.Exists(target)) { log?.Invoke($"解壓縮的檔案暫時無法移動（{e.Message}），{MoveRetryDelays[i].TotalSeconds:0} 秒後重試…"); await Task.Delay(MoveRetryDelays[i], ct); }
            log?.Invoke($"已安裝到 {target}"); return target;
        }
        finally { TryDelete(staging); }
    }

    private async Task<string> DownloadAsync(RuntimeRelease release, string file, IProgress<RuntimeDownloadProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        HttpResponseMessage? response = null;
        for (var i = 0; i < release.Urls.Count; i++) { log?.Invoke($"下載 {release.Urls[i]}"); response = await http.GetAsync(release.Urls[i], HttpCompletionOption.ResponseHeadersRead, ct); if (response.StatusCode != HttpStatusCode.NotFound || i == release.Urls.Count - 1) break; response.Dispose(); }
        using (response)
        {
            response!.EnsureSuccessStatusCode(); var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(ct);
            await using var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buf = ArrayPool<byte>.Shared.Rent(81920);
            try
            {
                long rec = 0, rep = 0; using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
                progress?.Report(new(RuntimeDownloadStage.Downloading, 0, total));
                while (true)
                {
                    stall.CancelAfter(StallTimeout); int read;
                    try { read = await source.ReadAsync(buf.AsMemory(0, 81920), stall.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TimeoutException($"下載停止回應超過 {StallTimeout.TotalSeconds:0} 秒，請檢查網路後再試一次。"); }
                    if (read == 0) break;
                    sha.AppendData(buf, 0, read); await target.WriteAsync(buf.AsMemory(0, read), ct); rec += read;
                    if (rec - rep >= ReportEvery) { progress?.Report(new(RuntimeDownloadStage.Downloading, rec, total)); rep = rec; }
                }
                if (total is { } exp && rec != exp) throw new InvalidDataException($"下載的檔案不完整（{rec} / {exp} 位元組）。");
                progress?.Report(new(RuntimeDownloadStage.Downloading, rec, total));
                return Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }
    }

    private static async Task ExtractAsync(string zip, string destination, IProgress<RuntimeDownloadProgress>? progress, CancellationToken ct)
    {
        var destFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)); Directory.CreateDirectory(destFull);
        await using var archive = await ZipFile.OpenReadAsync(zip, ct);
        long total = 0, done = 0, rep = 0;
        foreach (var e in archive.Entries) total = total <= long.MaxValue - Math.Max(0, e.Length) ? total + Math.Max(0, e.Length) : long.MaxValue;
        progress?.Report(new(RuntimeDownloadStage.Extracting, 0, total));
        foreach (var entry in archive.Entries)
        {
            ct.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(Path.Combine(destFull, entry.FullName));
            if (!PathSafety.IsWithin(path, destFull)) throw new InvalidDataException($"壓縮檔中的「{entry.FullName}」會解壓縮到資料夾以外，已停止。");
            if (entry.Name.Length == 0 || PathSafety.IsWithin(destFull, path)) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await entry.ExtractToFileAsync(path, false, ct);
            done += entry.Length; if (done - rep >= ReportEvery) { progress?.Report(new(RuntimeDownloadStage.Extracting, done, total)); rep = done; }
        }
        progress?.Report(new(RuntimeDownloadStage.Extracting, done, total));
    }

    private static void TryDelete(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
}
