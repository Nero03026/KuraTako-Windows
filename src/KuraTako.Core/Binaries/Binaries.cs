using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

public sealed record ScoopPackage(Product Product, string Name, string Bucket, string Label, string Subtitle, bool Recommended = false)
{
    public DatabaseEngineType? Engine => Product.Engine;
    public RuntimeType? Runtime => Product.Runtime;
    public string DisplayName => Label == Name ? Name : $"{Product.DisplayName} {Label}";
    public string InstallCommand => Bucket == "main" ? $"scoop install {Name}" : $"scoop bucket add {Bucket}; scoop install {Bucket}/{Name}";
}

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
        new(RuntimeType.Php, "php", "main", "最新版", "官方最新版本（Thread Safe）", Recommended: true),
        new(RuntimeType.Php, "php-nts", "main", "最新版（NTS）", "官方最新版本，非執行緒安全建置，只在命令列使用時略快"),
        new(RuntimeType.Php, "php85", "versions", "8.5", "PHP 8.5 系列"), new(RuntimeType.Php, "php84", "versions", "8.4", "PHP 8.4 系列"),
        new(RuntimeType.Php, "php83", "versions", "8.3", "PHP 8.3 系列"), new(RuntimeType.Php, "php82", "versions", "8.2", "PHP 8.2 系列"),
        new(RuntimeType.Php, "php81", "versions", "8.1", "相容舊專案的 8.1 系列（已停止維護）"), new(RuntimeType.Php, "php74", "versions", "7.4", "相容舊專案的 7.4 系列（已停止維護）"),
        new(RuntimeType.Node, "nodejs-lts", "main", "LTS", "官方長期支援版本", Recommended: true), new(RuntimeType.Node, "nodejs", "main", "最新版", "官方 Current 版本"),
        new(RuntimeType.Node, "nodejs24", "versions", "24", "Node.js 24 系列"), new(RuntimeType.Node, "nodejs22", "versions", "22", "Node.js 22 系列"),
        new(RuntimeType.Node, "nodejs20", "versions", "20", "相容舊專案的 20 系列（已停止維護）"),
    ];
    public static IEnumerable<ScoopPackage> For(DatabaseEngineType e) => All.Where(p => p.Engine == e);
    public static IEnumerable<ScoopPackage> For(RuntimeType r) => All.Where(p => p.Runtime == r);
}

public static class ScoopCli
{
    public const string InstallerUrl = "https://get.scoop.sh", StepPrefix = "[KuraTako] ";
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);
    internal const string ShimFailureHint = "剛解壓縮的檔案暫時無法讀取，通常是防毒軟體還在掃描新檔案，自動重試後仍未成功。請稍後再按「重新安裝」：Scoop 會先清除這次未完成的安裝，再重新安裝。";
    public static IReadOnlyList<TimeSpan> ShimRetryDelays { get; } = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];
    private static readonly SearchValues<string> FailureSearch = SearchValues.Create(["error", "abort", "fail", "couldn't", "could not", "can't", "cannot", "denied", "無法", "失敗"], StringComparison.OrdinalIgnoreCase);
    private static readonly SearchValues<char> PackageNameChars = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-");
    private static readonly string[] ManifestNames = ["scoop-manifest.json", "manifest.json"];

    public static string UserRoot() => UserRoot(Environment.GetEnvironmentVariable("SCOOP"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public static string UserRoot(string? scoopVar, string profile) => string.IsNullOrWhiteSpace(scoopVar) ? Path.Combine(profile, "scoop") : scoopVar.Trim();
    public static string ScriptPath(string root) => Path.Combine(root, "apps", "scoop", "current", "bin", "scoop.ps1");
    public static bool IsInstalled(string root) => File.Exists(ScriptPath(root));
    public static bool IsInstalled(string root, ScoopPackage pkg) => IsInstalled(root, pkg.Name);
    public static bool IsInstalled(string root, string pkg) => ManifestPath(Path.Combine(root, "apps", pkg, "current")) is not null;
    public static bool IsUnfinished(string root, string pkg) => Directory.Exists(Path.Combine(root, "apps", pkg)) && !IsInstalled(root, pkg);
    public static string PowerShellPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
    public static string? ManifestPath(string dir) { foreach (var n in ManifestNames) { var p = Path.Combine(dir, n); if (File.Exists(p)) return p; } return null; }
    public static bool IsPackageName([NotNullWhen(true)] string? n) => n is { Length: > 0 } && PathSafety.IsSafePathComponent(n) && char.IsAsciiLetterOrDigit(n[0]) && n.AsSpan().IndexOfAnyExcept(PackageNameChars) < 0;
    public static string DecodeScript(CommandSpec cmd) => Encoding.Unicode.GetString(Convert.FromBase64String(cmd.Arguments[^1]));
    public static string DescribeFailure(string output) => SummarizeFailure(output) is var s && IsShim(s) ? $"{s} {ShimFailureHint}" : s;
    public static bool IsShimFailure(string output) => IsShim(SummarizeFailure(output));
    private static bool IsShim(string s) => s.StartsWith("Can't shim ", StringComparison.OrdinalIgnoreCase);
    public static TimeSpan? RetryDelay(string output, int retries) => retries >= 0 && retries < ShimRetryDelays.Count && IsShimFailure(output) ? ShimRetryDelays[retries] : null;

    public static IReadOnlyList<string> Apps(string root) { try { return Directory.EnumerateDirectories(Path.Combine(root, "apps")).Select(Path.GetFileName).OfType<string>().Where(n => !string.Equals(n, "scoop", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }

    public static CommandSpec InstallScoop(string root, string ps) => Script(root, ps, $$"""
        $ErrorActionPreference = 'Stop'; $u = Get-ExecutionPolicy -Scope CurrentUser
        if ($u -eq 'Restricted' -or ($u -eq 'Undefined' -and (Get-ExecutionPolicy -Scope LocalMachine) -notin 'RemoteSigned','Unrestricted','Bypass')) {
            try { Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser -Force -ErrorAction SilentlyContinue } catch {}
            Write-Output $(if ((Get-ExecutionPolicy -Scope CurrentUser) -eq 'RemoteSigned') { {{Step("已將目前使用者的 PowerShell 執行原則設為 RemoteSigned。")}} } else { {{Step("無法變更 PowerShell 執行原則；KuraTako 仍可使用 Scoop，但在終端機執行 scoop 可能被阻擋。")}} })
        }
        Write-Output {{Step("下載 Scoop 官方安裝程式（get.scoop.sh）…")}}
        $installer = Join-Path ([IO.Path]::GetTempPath()) ('kuratako-scoop-' + [guid]::NewGuid().ToString('N') + '.ps1')
        Invoke-WebRequest -UseBasicParsing -Uri {{Quote(InstallerUrl)}} -OutFile $installer
        $ErrorActionPreference = 'Continue'
        try { $global:LASTEXITCODE = 0; & $installer -ScoopDir {{Quote(root)}} *>&1 | Write-PlainLine; $code = $LASTEXITCODE } finally { Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue }
        if ($code) { exit $code }
        $scoop = {{Quote(ScriptPath(root))}}
        if (-not (Test-Path -LiteralPath $scoop)) { Write-Output {{Step("安裝程式已結束，但找不到 scoop.ps1。")}}; exit 1 }
        {{EnsureGit("Scoop 更新套件清單需要")}}; exit 0
        """);

    public static CommandSpec InstallPackage(string root, ScoopPackage pkg, string ps)
    {
        var b = pkg.Bucket == "main" ? string.Empty : $"if (-not (Test-Path -LiteralPath {Quote(Path.Combine(root, "buckets", pkg.Bucket))})) {{ {EnsureGit($"新增 {pkg.Bucket} bucket 需要")}; Write-Output {Step($"新增 Scoop 的 {pkg.Bucket} bucket…")}; & $scoop bucket add {Quote(pkg.Bucket)} *>&1 | Write-PlainLine; if ($LASTEXITCODE) {{ exit $LASTEXITCODE }} }}\n";
        var spec = pkg.Bucket == "main" ? pkg.Name : $"{pkg.Bucket}/{pkg.Name}";
        return Script(root, ps, $"$ErrorActionPreference = 'Continue'; $scoop = {Quote(ScriptPath(root))}\n{b}Write-Output {Step($"以 Scoop 安裝 {spec}…")}\n& $scoop install {Quote(spec)} *>&1 | Write-PlainLine; exit $LASTEXITCODE");
    }

    public static CommandSpec UninstallPackage(string root, string pkg, string ps) => !IsPackageName(pkg) ? throw new ArgumentException($"Not a Scoop package name: {pkg}", nameof(pkg))
        : Script(root, ps, $"$ErrorActionPreference = 'Continue'; $scoop = {Quote(ScriptPath(root))}; Write-Output {Step($"以 Scoop 移除 {pkg}…")}; & $scoop uninstall {Quote(pkg)} *>&1 | Write-PlainLine; exit $LASTEXITCODE");

    public static CommandSpec UninstallScoop(string root, bool purge, string ps) => Script(root, ps, $$"""
        $ErrorActionPreference = 'Continue'; $root = {{Quote(root)}}; $scoop = {{Quote(ScriptPath(root))}}; $attrib = Join-Path $env:SystemRoot 'System32\attrib.exe'
        Write-Output {{Step("解除 Scoop 設為唯讀的連結…")}}
        function Remove-ScoopLink($item) { if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { & $attrib -R /L $item.FullName | Out-Null; try { if ($item.PSIsContainer) { [IO.Directory]::Delete($item.FullName) } else { [IO.File]::Delete($item.FullName) } } catch { Write-Output ('WARN ' + $_.Exception.Message) } } elseif ($item.PSIsContainer) { foreach ($c in @(Get-ChildItem -LiteralPath $item.FullName -Force -ErrorAction SilentlyContinue)) { Remove-ScoopLink $c } } }
        foreach ($a in @(Get-ChildItem -LiteralPath (Join-Path $root 'apps') -Force -ErrorAction SilentlyContinue)) { if ($a.Name -ne 'scoop') { Remove-ScoopLink $a } }
        function global:Read-Host { 'y' }; Write-Output {{Step(purge ? "移除 Scoop、它安裝的所有套件與保存的資料…" : "移除 Scoop 與它安裝的所有套件…")}}
        & $scoop uninstall scoop{{(purge ? " -p" : string.Empty)}} *>&1 | Write-PlainLine
        if (Test-Path -LiteralPath (Join-Path $root 'apps')) { Write-Output {{Quote($"ERROR Scoop 沒有完全移除，通常是有檔案仍在使用中。請結束使用這些檔案的程式（或重新開機）後再移除一次；也可以直接刪除這個資料夾：{root}")}}; exit 1 }
        exit 0
        """);

    public static string SummarizeFailure(string output)
    {
        var span = output.AsSpan(); ReadOnlySpan<char> fb = default;
        for (var pos = span.Length; pos > 0;)
        {
            var nl = span[..pos].LastIndexOfAny('\r', '\n');
            var line = span[(nl + 1)..pos].Trim(); pos = nl;
            if (line.IsEmpty || line.Equals("Abort.", StringComparison.OrdinalIgnoreCase) || line.Equals("#< CLIXML", StringComparison.Ordinal) || (line.StartsWith("<Objs ", StringComparison.Ordinal) && line.EndsWith("</Objs>", StringComparison.Ordinal))) continue;
            if (fb.IsEmpty) fb = line;
            if (line.IndexOfAny(FailureSearch) >= 0) return StripTag(line);
        }
        return fb.IsEmpty ? "沒有任何輸出。" : StripTag(fb);
    }

    private static string StripTag(ReadOnlySpan<char> l) => l.Length > 6 && l.StartsWith("ERROR ", StringComparison.Ordinal) ? l[6..].TrimStart().ToString() : l.Length > 5 && l.StartsWith("WARN ", StringComparison.Ordinal) ? l[5..].TrimStart().ToString() : l.ToString();
    private const string Preamble = """
        [Console]::OutputEncoding = [Text.Encoding]::UTF8; $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        trap { Write-Output ('ERROR ' + $_.Exception.Message); exit 1 }
        function Write-PlainLine { begin { $p = '' } process { $i = $_; if ($i -is [Management.Automation.InformationRecord] -and $i.MessageData -is [Management.Automation.HostInformationMessage]) { if ($i.MessageData.NoNewLine) { $p += $i.MessageData.Message; return }; $t = $i.MessageData.Message } elseif ($i -is [Management.Automation.ErrorRecord]) { $t = $i.Exception.Message } else { $t = "$i" }; Write-Output ($p + $t); $p = '' } end { if ($p) { Write-Output $p } } }
        """;
    private static string EnsureGit(string reason) => $"if (-not (Get-Command git -CommandType Application -ErrorAction Ignore)) {{ Write-Output {Step($"安裝 Git（{reason}）…")}; & $scoop install git *>&1 | Write-PlainLine; if ($LASTEXITCODE) {{ exit $LASTEXITCODE }} }}";
    private static string Step(string m) => Quote(StepPrefix + m);
    private static string Quote(string v) => SafeFormat.PowerShellQuote(v);
    private static CommandSpec Script(string root, string ps, string body) => new(ps, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(Preamble + "\n" + body))])
    { Environment = new Dictionary<string, string> { ["PATH"] = Path.Combine(root, "shims") + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty) }, WorkingDirectory = Path.GetTempPath() };
}

public static class StandaloneClients
{
    public static string? Find(DatabaseEngineType e, IEnumerable<string>? scoopRoots = null, string? pathVar = null) =>
        e != DatabaseEngineType.MongoDb ? null :
        (scoopRoots ?? BinaryScanner.DefaultScoopRoots()).Select(r => Path.Combine(r, "apps", "mongosh", "current")).Where(c => ScoopCli.ManifestPath(c) is not null).Select(c => Path.Combine(c, "bin", "mongosh.exe"))
        .Concat((pathVar ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(d => d.Trim('"')).Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, "mongosh.exe"))).FirstOrDefault(File.Exists);
}

public enum BinaryRemovalKind { ScoopUninstall, DeleteFolder, ForgetFolder }

public sealed record BinaryRemoval(BinaryRemovalKind Kind, string Directory, string? ScoopRoot = null, string? Package = null)
{
    public static BinaryRemoval? For(InstalledBinary b, string scoopRoot, StoragePaths paths) => For(b.Source, b.PackageName, b.RootDirectory, b.Engine.Metadata().Id, scoopRoot, paths);
    public static BinaryRemoval? For(InstalledRuntime r, string scoopRoot, StoragePaths paths) => For(r.Source, r.PackageName, r.RootDirectory, r.Runtime.Metadata().Id, scoopRoot, paths);
    private static BinaryRemoval? For(BinarySource src, string? pkg, string rootDir, string kindId, string scoopRoot, StoragePaths paths) => src switch
    {
        BinarySource.Scoop when pkg is not null && ScoopCli.IsPackageName(pkg) && Path.Combine(scoopRoot, "apps", pkg) is var dir && IsStrictChild(rootDir, dir) => new(BinaryRemovalKind.ScoopUninstall, dir, scoopRoot, pkg),
        BinarySource.ManagedDownload when IsStrictChild(rootDir, Path.Combine(paths.BinDirectory, kindId)) => new(BinaryRemovalKind.DeleteFolder, rootDir),
        BinarySource.Custom => new(BinaryRemovalKind.ForgetFolder, rootDir), _ => null,
    };
    public static BinaryRemoval? ForScoopPackage(string pkg, string scoopRoot) => ScoopCli.IsPackageName(pkg) ? new(BinaryRemovalKind.ScoopUninstall, Path.Combine(scoopRoot, "apps", pkg), scoopRoot, pkg) : null;
    public bool IsUsedBy(DatabaseInstance i) => PathSafety.IsWithin(i.ServerBinaryPath, Directory) || PathSafety.IsWithin(i.BinaryRootPath, Directory);
    public IReadOnlyList<string> ScoopVersions() { if (Kind != BinaryRemovalKind.ScoopUninstall) return []; try { return System.IO.Directory.GetDirectories(Directory).Select(Path.GetFileName).OfType<string>().Where(n => !n.Equals("current", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }
    private static bool IsStrictChild(string child, string parent) => PathSafety.IsWithin(child, parent) && !PathSafety.IsWithin(parent, child);
}

public sealed partial class BinaryScanner(StoragePaths paths)
{
    private readonly ConcurrentDictionary<(string, DateTime, long), string> _versionCache = new();
    private readonly ConcurrentDictionary<(string, DateTime, long), string?> _manifestCache = new();
    private readonly ConcurrentDictionary<(string, DateTime, long), (bool HasVer, string? Ver, Architecture? Arch)> _exeCache = new();
    private readonly ConcurrentDictionary<string, (DateTime Mtime, List<InstalledRuntime> Items)> _dirRtCache = new(PathSafety.PathComparer);
    private readonly ConcurrentDictionary<string, (string Fp, List<InstalledBinary> Items)> _scoopBinCache = new(PathSafety.PathComparer);
    private readonly ConcurrentDictionary<string, (string Fp, List<InstalledRuntime> Items)> _scoopRtCache = new(PathSafety.PathComparer);

    public static IReadOnlyList<string> DefaultScoopRoots()
    {
        var global = Environment.GetEnvironmentVariable("SCOOP_GLOBAL") is { Length: > 0 } g ? g : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "scoop");
        return new[] { ScoopCli.UserRoot(), global }.Where(r => Directory.Exists(Path.Combine(r, "apps"))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<List<InstalledBinary>> ScanAsync(IReadOnlyList<string> scoopRoots, IReadOnlyList<string> customDirectories, CancellationToken cancellationToken = default)
    {
        List<InstalledBinary> results = [.. ScanManaged()];
        foreach (var r in scoopRoots) results.AddRange(ScanScoopCached(r, _scoopBinCache, DatabaseEngineTypeExtensions.MatchScoopApp, BuildScoopBinaries, b => b.ServerBinaryPath));
        if (customDirectories.Count > 0) foreach (var batch in await Task.WhenAll(customDirectories.Select(d => DetectAsync(d, cancellationToken))).ConfigureAwait(false)) results.AddRange(batch);
        return results.DistinctBy(b => (b.Engine, NormalizeKey(b.ServerBinaryPath))).OrderBy(b => b.Engine).ThenByDescending(b => b.SemanticVersion).ThenBy(b => b.Source).ToList();
    }

    public IEnumerable<InstalledBinary> ScanManaged() => !Directory.Exists(paths.BinDirectory) ? [] : Enum.GetValues<DatabaseEngineType>().SelectMany(e => SafeDirs(Path.Combine(paths.BinDirectory, e.Metadata().Id)).Select(v => Inspect(e, v, BinarySource.ManagedDownload, Path.GetFileName(v)))).OfType<InstalledBinary>();
    public IEnumerable<InstalledBinary> ScanScoop(string scoopRoot) => BuildScoopBinaries(FinishedScoopApps(scoopRoot, DatabaseEngineTypeExtensions.MatchScoopApp));
    private IEnumerable<InstalledBinary> BuildScoopBinaries(List<(string App, DatabaseEngineType Kind, string Dir)> apps) => apps.Select(a => Inspect(a.Kind, a.Dir, BinarySource.Scoop, ReadScoopManifestVersion(a.Dir, _manifestCache) ?? Path.GetFileName(a.Dir)) is { } b ? b with { PackageName = a.App } : null).OfType<InstalledBinary>();

    public List<InstalledRuntime> ScanRuntimes(IReadOnlyList<string> scoopRoots, IReadOnlyList<string> customDirectories)
    {
        List<InstalledRuntime> results = [.. ScanManagedRuntimes()];
        foreach (var r in scoopRoots) results.AddRange(ScanScoopCached(r, _scoopRtCache, RuntimeTypeExtensions.MatchScoopApp, BuildScoopRuntimes, rt => rt.ExecutablePath));
        foreach (var d in customDirectories) results.AddRange(DetectRuntimesCached(d));
        return results.DistinctBy(r => (r.Runtime, NormalizeKey(r.ExecutablePath))).OrderBy(r => r.Runtime).ThenByDescending(r => r.SemanticVersion).ThenBy(r => r.Source).ToList();
    }

    public IEnumerable<InstalledRuntime> ScanManagedRuntimes()
    {
        if (!Directory.Exists(paths.BinDirectory)) yield break;
        foreach (var rt in Enum.GetValues<RuntimeType>())
        {
            var parent = Path.Combine(paths.BinDirectory, rt.Metadata().Id);
            if (!Directory.Exists(parent)) continue;
            var (key, mtime) = ("M|" + NormalizeKey(parent), Directory.GetLastWriteTimeUtc(parent));
            if (!_dirRtCache.TryGetValue(key, out var c) || c.Mtime != mtime || !c.Items.TrueForAll(r => File.Exists(r.ExecutablePath)))
                _dirRtCache[key] = c = (mtime, SafeDirs(parent).Select(v => InspectRuntime(rt, v, BinarySource.ManagedDownload, null, _exeCache)).OfType<InstalledRuntime>().ToList());
            foreach (var item in c.Items) yield return item;
        }
    }

    public IEnumerable<InstalledRuntime> ScanScoopRuntimes(string scoopRoot) => BuildScoopRuntimes(FinishedScoopApps(scoopRoot, RuntimeTypeExtensions.MatchScoopApp));
    private IEnumerable<InstalledRuntime> BuildScoopRuntimes(List<(string App, RuntimeType Kind, string Dir)> apps) => apps.Select(a => InspectRuntime(a.Kind, a.Dir, BinarySource.Scoop, ReadScoopManifestVersion(a.Dir, _manifestCache), _exeCache) is { } r ? r with { PackageName = a.App } : null).OfType<InstalledRuntime>();
    public static List<InstalledRuntime> DetectRuntimes(string directory) => CustomRoot(directory) is { } root ? Enum.GetValues<RuntimeType>().Select(r => InspectRuntime(r, root, BinarySource.Custom, null, null)).OfType<InstalledRuntime>().ToList() : [];

    private IReadOnlyList<InstalledRuntime> DetectRuntimesCached(string directory)
    {
        if (CustomRoot(directory) is not { } root) return [];
        var (key, mtime) = ("C|" + NormalizeKey(root), Directory.GetLastWriteTimeUtc(root));
        if (_dirRtCache.TryGetValue(key, out var c) && c.Mtime == mtime) return c.Items;
        return (_dirRtCache[key] = (mtime, Enum.GetValues<RuntimeType>().Select(r => InspectRuntime(r, root, BinarySource.Custom, null, _exeCache)).OfType<InstalledRuntime>().ToList())).Items;
    }

    private IReadOnlyList<TItem> ScanScoopCached<TKind, TItem>(string scoopRoot, ConcurrentDictionary<string, (string Fp, List<TItem> Items)> cache, Func<string?, TKind?> match, Func<List<(string App, TKind Kind, string Dir)>, IEnumerable<TItem>> build, Func<TItem, string> exePath) where TKind : struct
    {
        var apps = Path.Combine(scoopRoot, "apps");
        if (!Directory.Exists(apps)) return [];
        var finished = FinishedScoopApps(scoopRoot, match);
        var (fp, key) = (string.Join('|', finished.Select(a => $"{a.App}={a.Dir}")), NormalizeKey(apps));
        if (cache.TryGetValue(key, out var cached) && cached.Fp == fp && cached.Items.TrueForAll(i => File.Exists(exePath(i)))) return cached.Items;
        return (cache[key] = (fp, build(finished).ToList())).Items;
    }

    private static List<(string App, T Kind, string Dir)> FinishedScoopApps<T>(string scoopRoot, Func<string?, T?> match) where T : struct
    {
        List<(string, T, string)> found = [];
        foreach (var appDir in SafeDirs(Path.Combine(scoopRoot, "apps")))
        {
            var app = Path.GetFileName(appDir);
            if (match(app) is not { } kind) continue;
            var cur = Path.Combine(appDir, "current");
            if (ScoopCli.ManifestPath(cur) is not null) found.Add((app, kind, ResolveLink(cur)));
        }
        return found;
    }

    public async Task<List<InstalledBinary>> DetectAsync(string directory, CancellationToken cancellationToken = default)
    {
        List<InstalledBinary> results = [];
        if (CustomRoot(directory) is not { } root) return results;
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            var meta = engine.Metadata();
            if (FindExecutable(meta.ServerExecutables, root) is not { } server) continue;
            var output = engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey ? null : await RunVersionAsync(server, cancellationToken).ConfigureAwait(false);
            if (engine is DatabaseEngineType.MySql or DatabaseEngineType.MariaDb)
            {
                var isMaria = output is not null && ExtractVersion(output) is not null ? output.Contains("MariaDB", StringComparison.OrdinalIgnoreCase)
                    : FindExecutable([@"bin\mariadbd.exe", @"bin\mariadb.exe"], root) is not null || Path.GetFileName(root).Contains("mariadb", StringComparison.OrdinalIgnoreCase);
                if (isMaria != (engine == DatabaseEngineType.MariaDb)) continue;
            }
            if (engine == DatabaseEngineType.Redis && FindExecutable(DatabaseEngineType.Valkey.Metadata().ServerExecutables, root) is not null) continue;
            results.Add(new() { Engine = engine, Version = (output is null ? null : ExtractVersion(output)) ?? ReadFileVersion(server) ?? FallbackVersion(root), Source = BinarySource.Custom, RootDirectory = root, ServerBinaryPath = server, ClientBinaryPath = FindExecutable(meta.ClientExecutables, root) });
        }
        return results;
    }

    private static InstalledRuntime? InspectRuntime(RuntimeType rt, string root, BinarySource src, string? version, ConcurrentDictionary<(string, DateTime, long), (bool HasVer, string? Ver, Architecture? Arch)>? cache)
    {
        var exe = Path.Combine(root, rt.Metadata().Executable);
        if (!File.Exists(exe)) return null;
        string? fileVer; Architecture? arch;
        if (cache is not null && TryFileKey(exe, out var key))
        {
            if (!cache.TryGetValue(key, out var c)) cache[key] = c = (version is null, version is null ? ReadFileVersion(exe) : null, ReadPeArchitecture(exe));
            else if (version is null && !c.HasVer) cache[key] = c = (true, ReadFileVersion(exe), c.Arch);
            (fileVer, arch) = (c.Ver, c.Arch);
        }
        else (fileVer, arch) = (version is null ? ReadFileVersion(exe) : null, ReadPeArchitecture(exe));
        return new() { Runtime = rt, Version = version ?? fileVer ?? FallbackVersion(root), Source = src, RootDirectory = root, ExecutablePath = exe, Build = rt == RuntimeType.Php ? PhpBuild(root) : null, Architecture = arch };
    }

    public static string? PhpBuild(string root)
    {
        if (File.Exists(Path.Combine(root, "php8ts.dll")) || File.Exists(Path.Combine(root, "php7ts.dll"))) return "TS";
        if (File.Exists(Path.Combine(root, "php8.dll")) || File.Exists(Path.Combine(root, "php7.dll"))) return "NTS";
        string? build = null;
        try { foreach (var file in Directory.EnumerateFiles(root, "php*.dll")) { var n = Path.GetFileName(file).AsSpan(); if (n.Length < 8 || !n.StartsWith("php", StringComparison.OrdinalIgnoreCase) || !n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue; var mid = n[3..^4]; var ts = mid.EndsWith("ts", StringComparison.OrdinalIgnoreCase); if (ts) mid = mid[..^2]; if (mid.IsEmpty || mid.ContainsAnyExceptInRange('0', '9')) continue; if (ts) return "TS"; build = "NTS"; } }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return build;
    }

    public static Architecture? ReadPeArchitecture(string executable)
    {
        try
        {
            using var file = File.OpenRead(executable); Span<byte> dos = stackalloc byte[64];
            if (file.ReadAtLeast(dos, 64, false) < 64 || dos[0] != 'M' || dos[1] != 'Z') return null;
            var offset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
            if (offset < 64 || offset > file.Length - 6) return null;
            file.Position = offset; Span<byte> pe = stackalloc byte[6];
            return file.ReadAtLeast(pe, 6, false) == 6 ? ParsePeMachine(pe) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static Architecture? ParsePeBytes(ReadOnlySpan<byte> d) => d.Length >= 64 && d[0] == 'M' && d[1] == 'Z' && BinaryPrimitives.ReadInt32LittleEndian(d[0x3C..]) is var off && off >= 64 && (long)off + 6 <= d.Length ? ParsePeMachine(d.Slice(off, 6)) : null;
    private static Architecture? ParsePeMachine(ReadOnlySpan<byte> pe) => !pe[..4].SequenceEqual("PE\0\0"u8) ? null : BinaryPrimitives.ReadUInt16LittleEndian(pe[4..]) switch { 0x8664 => Architecture.X64, 0x014C => Architecture.X86, 0xAA64 => Architecture.Arm64, _ => null };
    private static string? CustomRoot(string dir) => string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) ? null : PathSafety.NormalizeFull(dir) is var root && Path.GetFileName(root).Equals("bin", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(root) is { } p ? p : root;
    private static InstalledBinary? Inspect(DatabaseEngineType e, string root, BinarySource src, string ver) => FindExecutable(e.Metadata().ServerExecutables, root) is { } s ? new() { Engine = e, Version = ver, Source = src, RootDirectory = root, ServerBinaryPath = s, ClientBinaryPath = FindExecutable(e.Metadata().ClientExecutables, root) } : null;
    public static string? ExtractVersion(string output) { var s = output.AsSpan(); var nl = s.IndexOfAny('\r', '\n'); var exe = (nl < 0 ? s : s[..nl]).IndexOf(".exe", StringComparison.OrdinalIgnoreCase); return VersionPattern().Match(exe >= 0 ? output[(exe + 4)..] : output) is { Success: true } m ? m.Value : null; }
    public static string? ReadScoopManifestVersion(string dir) => ReadScoopManifestVersion(dir, null);

    private static string? ReadScoopManifestVersion(string dir, ConcurrentDictionary<(string, DateTime, long), string?>? cache)
    {
        try
        {
            if (ScoopCli.ManifestPath(dir) is not { } p) return null;
            if (cache is not null && TryFileKey(p, out var k)) return cache.TryGetValue(k, out var v) ? v : cache[k] = ParseManifestVersion(File.ReadAllBytes(p));
            return ParseManifestVersion(File.ReadAllBytes(p));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private static string? ParseManifestVersion(byte[] utf8)
    {
        var r = new Utf8JsonReader(utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? utf8.AsSpan(3) : utf8.AsSpan());
        if (!r.Read() || r.TokenType != JsonTokenType.StartObject) return null;
        while (r.Read() && r.TokenType != JsonTokenType.EndObject) { if (r.TokenType != JsonTokenType.PropertyName) continue; var match = r.ValueTextEquals("version"u8); if (!r.Read()) return null; if (match) return r.TokenType == JsonTokenType.String ? r.GetString() : null; r.Skip(); }
        return null;
    }

    private async Task<string?> RunVersionAsync(string exe, CancellationToken ct)
    {
        var hasKey = TryFileKey(exe, out var key); if (hasKey && _versionCache.TryGetValue(key, out var c)) return c;
        try { var res = await ProcessRunner.RunAsync(new(exe, ["--version"]), TimeSpan.FromSeconds(8), ct).ConfigureAwait(false); if (res.TimedOut) return null; if (hasKey) _versionCache[key] = res.Output; return res.Output; }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    public static string? ReadFileVersion(string exe) { try { var i = FileVersionInfo.GetVersionInfo(exe); if ((i.ProductVersion ?? i.FileVersion) is not { } raw || string.IsNullOrWhiteSpace(raw) || ExtractVersion(raw) is not { } ver) return null; var parts = ver.Split('.'); return parts.Length == 4 && parts[3] == "0" ? string.Join('.', parts[..3]) : ver; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    public static string FallbackVersion(string root) => Path.GetFileName(root) is var n && ExtractVersion(n) is { } v ? v : SemanticVersion.ExtractNumericComponents(n) is { Count: > 0 } p ? string.Join('.', p.Take(3)) : "0.0.0";
    public static string? FindExecutable(IEnumerable<string> relPaths, string root) => relPaths.Select(r => Path.Combine(root, r)).FirstOrDefault(File.Exists);
    private static bool TryFileKey(string path, out (string, DateTime, long) key) { try { var i = new FileInfo(path); if (!i.Exists) { key = default; return false; } key = (NormalizeKey(i.FullName), i.LastWriteTimeUtc, i.Length); return true; } catch (IOException) { key = default; return false; } }
    private static string ResolveLink(string path) { try { var i = new DirectoryInfo(path); return i.Attributes.HasFlag(FileAttributes.ReparsePoint) ? i.ResolveLinkTarget(true)?.FullName ?? path : path; } catch (IOException) { return path; } }
    private static string NormalizeKey(string path) { try { var n = PathSafety.NormalizeFull(path); return OperatingSystem.IsWindows() ? n.ToUpperInvariant() : n; } catch { return OperatingSystem.IsWindows() ? path.ToUpperInvariant() : path; } }
    private static IEnumerable<string> SafeDirs(string path) { try { return Directory.Exists(path) ? Directory.GetDirectories(path) : []; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; } }
    [GeneratedRegex(@"(?<![0-9.])\d+(?:\.\d+){1,3}(?![0-9])")] private static partial Regex VersionPattern();
}
