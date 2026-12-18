using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Processes;

namespace KuraTako.Core.Binaries;

/// <summary>
/// Runs Scoop for the user: installs Scoop itself and the packages in <see cref="ScoopCatalog"/>, all in the
/// per-user Scoop root without admin rights. Scripts run in Windows PowerShell 5.1 (always present, and what Scoop
/// supports) with a process-scoped execution policy bypass, and are passed with <c>-EncodedCommand</c> so no
/// quoting layer can reinterpret them. Every value spliced into a script goes through <see cref="SafeFormat.PowerShellQuote"/>.
/// </summary>
public static class ScoopCli
{
    /// <summary>Scoop's official installer (redirects to ScoopInstaller/Install on GitHub).</summary>
    public const string InstallerUrl = "https://get.scoop.sh";

    /// <summary>Prefix of KuraTako's own progress lines, as in instance logs.</summary>
    public const string StepPrefix = "[KuraTako] ";

    /// <summary>Downloads (MongoDB is ~400 MB) plus Git and bucket clones can take a while on a slow line.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    /// <summary>The root <c>scoop install</c> writes to: <c>%SCOOP%</c>, else <c>%USERPROFILE%\scoop</c>.</summary>
    public static string UserRoot() =>
        UserRoot(Environment.GetEnvironmentVariable("SCOOP"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string UserRoot(string? scoopVariable, string userProfile) =>
        string.IsNullOrWhiteSpace(scoopVariable) ? Path.Combine(userProfile, "scoop") : scoopVariable.Trim();

    public static string ScriptPath(string root) => Path.Combine(root, "apps", "scoop", "current", "bin", "scoop.ps1");

    public static bool IsInstalled(string root) => File.Exists(ScriptPath(root));

    public static bool IsInstalled(string root, ScoopPackage package) =>
        Directory.Exists(Path.Combine(root, "apps", package.Name, "current"));

    /// <summary>Windows PowerShell 5.1, which ships with every supported Windows version.</summary>
    public static string PowerShellPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>
    /// Runs the official installer into <paramref name="root"/>, then installs Git when it is missing: Scoop needs
    /// Git to update its package lists and to add the Versions / Extras buckets. Following Scoop's documented setup,
    /// a Restricted or unset CurrentUser execution policy is raised to RemoteSigned so <c>scoop</c> also works in the
    /// user's own terminal; a deliberate AllSigned is left alone (KuraTako itself bypasses the policy per process).
    /// </summary>
    public static CommandSpec InstallScoop(string root, string powerShell)
    {
        var script = $$"""
            {{Preamble}}
            $ErrorActionPreference = 'Stop'
            $user = Get-ExecutionPolicy -Scope CurrentUser
            if ($user -eq 'Restricted' -or ($user -eq 'Undefined' -and (Get-ExecutionPolicy -Scope LocalMachine) -notin 'RemoteSigned', 'Unrestricted', 'Bypass')) {
                try { Set-ExecutionPolicy -ExecutionPolicy RemoteSigned -Scope CurrentUser -Force -ErrorAction SilentlyContinue } catch { }
                if ((Get-ExecutionPolicy -Scope CurrentUser) -eq 'RemoteSigned') {
                    Write-Output {{Step("已將目前使用者的 PowerShell 執行原則設為 RemoteSigned。")}}
                } else {
                    Write-Output {{Step("無法變更 PowerShell 執行原則；KuraTako 仍可使用 Scoop，但在終端機執行 scoop 可能被阻擋。")}}
                }
            }
            Write-Output {{Step("下載 Scoop 官方安裝程式（get.scoop.sh）…")}}
            $installer = Join-Path ([IO.Path]::GetTempPath()) ('kuratako-scoop-' + [guid]::NewGuid().ToString('N') + '.ps1')
            Invoke-WebRequest -UseBasicParsing -Uri {{Quote(InstallerUrl)}} -OutFile $installer
            try {
                $global:LASTEXITCODE = 0
                & $installer -ScoopDir {{Quote(root)}}
                $code = $LASTEXITCODE
            } finally {
                Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue
            }
            if ($code) { exit $code }
            $ErrorActionPreference = 'Continue'
            $scoop = {{Quote(ScriptPath(root))}}
            if (-not (Test-Path -LiteralPath $scoop)) {
                Write-Output {{Step("安裝程式已結束，但找不到 scoop.ps1。")}}
                exit 1
            }
            {{EnsureGit("Scoop 更新套件清單需要")}}
            exit 0
            """;
        return Script(root, powerShell, script);
    }

    /// <summary>
    /// Installs <paramref name="package"/> with the Scoop found in <paramref name="root"/>. Packages outside the
    /// main bucket first get their bucket added, which needs Git, so Git is installed first if it is missing.
    /// </summary>
    public static CommandSpec InstallPackage(string root, ScoopPackage package, string powerShell)
    {
        var bucketStep = package.Bucket == "main"
            ? string.Empty
            : $$"""
                if (-not (Test-Path -LiteralPath {{Quote(Path.Combine(root, "buckets", package.Bucket))}})) {
                    {{EnsureGit($"新增 {package.Bucket} bucket 需要")}}
                    Write-Output {{Step($"新增 Scoop 的 {package.Bucket} bucket…")}}
                    & $scoop bucket add {{Quote(package.Bucket)}}
                    if ($LASTEXITCODE) { exit $LASTEXITCODE }
                }
                """;
        var spec = package.Bucket == "main" ? package.Name : $"{package.Bucket}/{package.Name}";
        var script = $$"""
            {{Preamble}}
            $ErrorActionPreference = 'Continue'
            $scoop = {{Quote(ScriptPath(root))}}
            {{bucketStep}}
            Write-Output {{Step($"以 Scoop 安裝 {spec}…")}}
            & $scoop install {{Quote(spec)}}
            exit $LASTEXITCODE
            """;
        return Script(root, powerShell, script);
    }

    /// <summary>
    /// The line that explains a failed run: the last one that reads like an error (Scoop prints <c>ERROR …</c>,
    /// the installer ends with <c>Abort.</c> after its reason), otherwise the last line. Scoop's own
    /// <c>ERROR</c> / <c>WARN</c> tag is dropped: the UI already presents the line as the failure.
    /// </summary>
    public static string SummarizeFailure(string output)
    {
        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.Equals("Abort.", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var line = lines.LastOrDefault(l => FailureMarkers.Any(m => l.Contains(m, StringComparison.OrdinalIgnoreCase)))
            ?? lines.LastOrDefault();
        if (line is null) return "沒有任何輸出。";
        foreach (var tag in LevelTags)
        {
            if (line.Length > tag.Length && line.StartsWith(tag, StringComparison.Ordinal)) return line[tag.Length..].TrimStart();
        }
        return line;
    }

    private static readonly string[] LevelTags = ["ERROR ", "WARN "];

    /// <summary>Decodes the script of a command built here (for tests and diagnostics).</summary>
    public static string DecodeScript(CommandSpec command) =>
        Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1]));

    private static readonly string[] FailureMarkers = ["error", "abort", "fail", "couldn't", "could not", "denied", "無法", "失敗"];

    private const string Preamble = """
        [Console]::OutputEncoding = [Text.Encoding]::UTF8
        $ProgressPreference = 'SilentlyContinue'
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        """;

    private static string EnsureGit(string reason) => $$"""
        if (-not (Get-Command git -CommandType Application -ErrorAction Ignore)) {
            Write-Output {{Step($"安裝 Git（{reason}）…")}}
            & $scoop install git
            if ($LASTEXITCODE) { exit $LASTEXITCODE }
        }
        """;

    private static string Step(string message) => Quote(StepPrefix + message);

    private static string Quote(string value) => SafeFormat.PowerShellQuote(value);

    private static CommandSpec Script(string root, string powerShell, string script) =>
        new(powerShell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass",
            "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))])
        {
            // Shims first: a tool Scoop installs in this run (Git) is then found by the next step, before any re-login.
            Environment = new Dictionary<string, string>
            {
                ["PATH"] = Path.Combine(root, "shims") + Path.PathSeparator + (System.Environment.GetEnvironmentVariable("PATH") ?? string.Empty),
            },
            WorkingDirectory = Path.GetTempPath(),
        };
}
