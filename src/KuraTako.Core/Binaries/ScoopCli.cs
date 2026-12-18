using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Processes;
using KuraTako.Core.Storage;

namespace KuraTako.Core.Binaries;

public static class ScoopCli
{
    public const string InstallerUrl = "https://get.scoop.sh";
    public const string StepPrefix = "[KuraTako] ";
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    private static readonly SearchValues<string> FailureSearch =
        SearchValues.Create(["error", "abort", "fail", "couldn't", "could not", "can't", "cannot", "denied", "無法", "失敗"], StringComparison.OrdinalIgnoreCase);

    private static readonly string[] ManifestNames = ["scoop-manifest.json", "manifest.json"];

    public static string UserRoot() => UserRoot(Environment.GetEnvironmentVariable("SCOOP"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public static string UserRoot(string? scoopVar, string profile) => string.IsNullOrWhiteSpace(scoopVar) ? Path.Combine(profile, "scoop") : scoopVar.Trim();
    public static string ScriptPath(string root) => Path.Combine(root, "apps", "scoop", "current", "bin", "scoop.ps1");
    public static bool IsInstalled(string root) => File.Exists(ScriptPath(root));
    public static bool IsInstalled(string root, ScoopPackage package) => IsInstalled(root, package.Name);
    public static bool IsInstalled(string root, string package) => ManifestPath(Path.Combine(root, "apps", package, "current")) is not null;

    /// <summary>
    /// What Scoop calls a failed installation: the app folder exists, but the install never finished (no manifest
    /// in <c>current</c>, see <see cref="ManifestPath"/>). Scoop ignores it until the next <c>scoop install</c> of
    /// the app repairs or purges it first; <c>scoop uninstall</c> removes it as well.
    /// </summary>
    public static bool IsUnfinished(string root, string package) =>
        Directory.Exists(Path.Combine(root, "apps", package)) && !IsInstalled(root, package);

    /// <summary>
    /// The manifest Scoop saves into an app's version folder as the last step of an install (scoop-manifest.json;
    /// manifest.json in older Scoop). Without it Scoop counts the app as a failed install, even when its files and
    /// "current" link are in place (a failure while creating shims leaves exactly that), and the next
    /// <c>scoop install</c> removes it before installing again.
    /// </summary>
    public static string? ManifestPath(string versionDirectory)
    {
        foreach (var name in ManifestNames)
        {
            var path = Path.Combine(versionDirectory, name);
            if (File.Exists(path)) return path;
        }
        return null;
    }
    public static string PowerShellPath() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    public static CommandSpec InstallScoop(string root, string powerShell) => Script(root, powerShell, $$"""
        {{Preamble}}
        $ErrorActionPreference = 'Stop'
        $user = Get-ExecutionPolicy -Scope CurrentUser
        if ($user -eq 'Restricted' -or ($user -eq 'Undefined' -and (Get-ExecutionPolicy -Scope LocalMachine) -notin 'RemoteSigned', 'Unrestricted', 'Bypass')) {
            try { Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser -Force -ErrorAction SilentlyContinue } catch { }
            Write-Output $(if ((Get-ExecutionPolicy -Scope CurrentUser) -eq 'RemoteSigned') { {{Step("已將目前使用者的 PowerShell 執行原則設為 RemoteSigned。")}} } else { {{Step("無法變更 PowerShell 執行原則；KuraTako 仍可使用 Scoop，但在終端機執行 scoop 可能被阻擋。")}} })
        }
        Write-Output {{Step("下載 Scoop 官方安裝程式（get.scoop.sh）…")}}
        $installer = Join-Path ([IO.Path]::GetTempPath()) ('kuratako-scoop-' + [guid]::NewGuid().ToString('N') + '.ps1')
        Invoke-WebRequest -UseBasicParsing -Uri {{Quote(InstallerUrl)}} -OutFile $installer
        # From here as in a console: with 'Stop', anything a native command writes to stderr would end the merged call.
        $ErrorActionPreference = 'Continue'
        try { $global:LASTEXITCODE = 0; & $installer -ScoopDir {{Quote(root)}} *>&1 | Write-PlainLine; $code = $LASTEXITCODE } finally { Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue }
        if ($code) { exit $code }
        $scoop = {{Quote(ScriptPath(root))}}
        if (-not (Test-Path -LiteralPath $scoop)) { Write-Output {{Step("安裝程式已結束，但找不到 scoop.ps1。")}}; exit 1 }
        {{EnsureGit("Scoop 更新套件清單需要")}}
        exit 0
        """);

    public static CommandSpec InstallPackage(string root, ScoopPackage package, string powerShell)
    {
        var bucketStep = package.Bucket == "main" ? string.Empty : $$"""
            if (-not (Test-Path -LiteralPath {{Quote(Path.Combine(root, "buckets", package.Bucket))}})) {
                {{EnsureGit($"新增 {package.Bucket} bucket 需要")}}
                Write-Output {{Step($"新增 Scoop 的 {package.Bucket} bucket…")}}
                & $scoop bucket add {{Quote(package.Bucket)}} *>&1 | Write-PlainLine
                if ($LASTEXITCODE) { exit $LASTEXITCODE }
            }
            """;
        var spec = package.Bucket == "main" ? package.Name : $"{package.Bucket}/{package.Name}";
        return Script(root, powerShell, $$"""
            {{Preamble}}
            $ErrorActionPreference = 'Continue'
            $scoop = {{Quote(ScriptPath(root))}}
            {{bucketStep}}
            Write-Output {{Step($"以 Scoop 安裝 {spec}…")}}
            & $scoop install {{Quote(spec)}} *>&1 | Write-PlainLine
            exit $LASTEXITCODE
            """);
    }

    /// <summary>
    /// <c>scoop uninstall</c> of one package: every installed version of it, its shims and PATH entries. Data the
    /// manifest persists (<c>persist\&lt;package&gt;</c>) stays, as without <c>--purge</c> in a terminal.
    /// </summary>
    public static CommandSpec UninstallPackage(string root, string package, string powerShell)
    {
        if (!IsPackageName(package)) throw new ArgumentException($"Not a Scoop package name: {package}", nameof(package));
        return Script(root, powerShell, $$"""
            {{Preamble}}
            $ErrorActionPreference = 'Continue'
            $scoop = {{Quote(ScriptPath(root))}}
            Write-Output {{Step($"以 Scoop 移除 {package}…")}}
            & $scoop uninstall {{Quote(package)}} *>&1 | Write-PlainLine
            exit $LASTEXITCODE
            """);
    }

    /// <summary>
    /// Letters, digits, '.', '_' and '-', not starting with a punctuation mark (Scoop would read a leading '-' as an
    /// option): what Scoop manifests are named. Package names here come from folder names under apps.
    /// </summary>
    public static bool IsPackageName([NotNullWhen(true)] string? name) =>
        name is { Length: > 0 } && PathSafety.IsSafePathComponent(name) && char.IsAsciiLetterOrDigit(name[0]) &&
        name.AsSpan().IndexOfAnyExcept(PackageNameChars) < 0;

    private static readonly SearchValues<char> PackageNameChars =
        SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-");

    public static string SummarizeFailure(string output)
    {
        var span = output.AsSpan();
        ReadOnlySpan<char> fallback = default;
        for (var pos = span.Length; pos > 0;)
        {
            var nl = span[..pos].LastIndexOfAny('\r', '\n');
            var line = span[(nl + 1)..pos].Trim();
            pos = nl;
            if (line.IsEmpty || line.Equals("Abort.", StringComparison.OrdinalIgnoreCase) || IsCliXml(line)) continue;
            if (fallback.IsEmpty) fallback = line;
            if (line.IndexOfAny(FailureSearch) >= 0) return StripLevelTag(line);
        }
        return fallback.IsEmpty ? "沒有任何輸出。" : StripLevelTag(fallback);
    }

    /// <summary>The failure line, followed by what to do when the failure has a known remedy.</summary>
    public static string DescribeFailure(string output)
    {
        var summary = SummarizeFailure(output);
        return IsShimFailure(output) ? $"{summary} {ShimFailureHint}" : summary;
    }

    // Scoop checks each file to shim right after extracting it; an antivirus still scanning the new executables can
    // hide one for that moment although it is there (the case this was found with ran ESET, right after downloading
    // the package). The next install cleans up the failed one first and passes, so the App retries it by itself.
    internal const string ShimFailureHint = "剛解壓縮的檔案暫時無法讀取，通常是防毒軟體還在掃描新檔案，自動重試後仍未成功。請稍後再按「重新安裝」：Scoop 會先清除這次未完成的安裝，再重新安裝。";

    /// <summary>Scoop stopped at <c>Can't shim '…': File doesn't exist.</c> (see <see cref="ShimFailureHint"/>).</summary>
    public static bool IsShimFailure(string output) =>
        SummarizeFailure(output).StartsWith("Can't shim ", StringComparison.OrdinalIgnoreCase);

    /// <summary>The waits before installing again after a <see cref="IsShimFailure">shim failure</see>, one per retry.</summary>
    public static IReadOnlyList<TimeSpan> ShimRetryDelays { get; } = [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    /// <summary>
    /// How long to wait before running a failed <c>scoop install</c> again, or null to give up: only a
    /// <see cref="IsShimFailure">shim failure</see> is retried, <see cref="ShimRetryDelays"/> times.
    /// </summary>
    public static TimeSpan? RetryDelay(string output, int retriesSoFar) =>
        retriesSoFar >= 0 && retriesSoFar < ShimRetryDelays.Count && IsShimFailure(output) ? ShimRetryDelays[retriesSoFar] : null;

    private static bool IsCliXml(ReadOnlySpan<char> line) =>
        line.Equals("#< CLIXML", StringComparison.Ordinal) || (line.StartsWith("<Objs ", StringComparison.Ordinal) && line.EndsWith("</Objs>", StringComparison.Ordinal));

    private static string StripLevelTag(ReadOnlySpan<char> line) =>
        line.Length > 6 && line.StartsWith("ERROR ", StringComparison.Ordinal) ? line[6..].TrimStart().ToString() :
        line.Length > 5 && line.StartsWith("WARN ", StringComparison.Ordinal) ? line[5..].TrimStart().ToString() : line.ToString();

    public static string DecodeScript(CommandSpec command) => Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1]));

    // Without a console (ProcessRunner starts it with CreateNoWindow), Windows PowerShell run with -EncodedCommand also
    // writes Write-Host, error and progress records to stderr as one CLIXML block that only ends when the process does,
    // and error records reach stdout in no other form. So every call that may write them is merged into output (*>&1)
    // and turned into plain lines by Write-PlainLine, in order and as they happen; the trap does the same for a
    // terminating error of the script itself.
    private const string Preamble = """
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        trap { Write-Output ('ERROR ' + $_.Exception.Message); exit 1 }
        function Write-PlainLine {
            begin { $pending = '' }
            process {
                $item = $_
                if ($item -is [Management.Automation.InformationRecord] -and $item.MessageData -is [Management.Automation.HostInformationMessage]) {
                    # Write-Host -NoNewline: joined with what follows, as a console shows it.
                    if ($item.MessageData.NoNewLine) { $pending += $item.MessageData.Message; return }
                    $text = $item.MessageData.Message
                }
                elseif ($item -is [Management.Automation.ErrorRecord]) { $text = $item.Exception.Message }
                else { $text = "$item" }
                Write-Output ($pending + $text)
                $pending = ''
            }
            end { if ($pending) { Write-Output $pending } }
        }
        """;

    private static string EnsureGit(string reason) => $$"""
        if (-not (Get-Command git -CommandType Application -ErrorAction Ignore)) {
            Write-Output {{Step($"安裝 Git（{reason}）…")}}
            & $scoop install git *>&1 | Write-PlainLine
            if ($LASTEXITCODE) { exit $LASTEXITCODE }
        }
        """;

    private static string Step(string message) => Quote(StepPrefix + message);
    private static string Quote(string value) => SafeFormat.PowerShellQuote(value);

    private static CommandSpec Script(string root, string powerShell, string script) =>
        new(powerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))])
        {
            Environment = new Dictionary<string, string> { ["PATH"] = Path.Combine(root, "shims") + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty) },
            WorkingDirectory = Path.GetTempPath(),
        };
}
