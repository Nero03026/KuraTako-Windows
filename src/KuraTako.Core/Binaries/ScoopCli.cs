using System.Buffers;
using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Processes;

namespace KuraTako.Core.Binaries;

public static class ScoopCli
{
    public const string InstallerUrl = "https://get.scoop.sh";
    public const string StepPrefix = "[KuraTako] ";
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(30);

    private static readonly SearchValues<string> FailureSearch =
        SearchValues.Create(["error", "abort", "fail", "couldn't", "could not", "denied", "無法", "失敗"], StringComparison.OrdinalIgnoreCase);

    public static string UserRoot() => UserRoot(Environment.GetEnvironmentVariable("SCOOP"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    public static string UserRoot(string? scoopVar, string profile) => string.IsNullOrWhiteSpace(scoopVar) ? Path.Combine(profile, "scoop") : scoopVar.Trim();
    public static string ScriptPath(string root) => Path.Combine(root, "apps", "scoop", "current", "bin", "scoop.ps1");
    public static bool IsInstalled(string root) => File.Exists(ScriptPath(root));
    public static bool IsInstalled(string root, ScoopPackage package) => Directory.Exists(Path.Combine(root, "apps", package.Name, "current"));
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
        try { $global:LASTEXITCODE = 0; & $installer -ScoopDir {{Quote(root)}}; $code = $LASTEXITCODE } finally { Remove-Item -LiteralPath $installer -ErrorAction SilentlyContinue }
        if ($code) { exit $code }
        $ErrorActionPreference = 'Continue'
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
                & $scoop bucket add {{Quote(package.Bucket)}}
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
            & $scoop install {{Quote(spec)}}
            exit $LASTEXITCODE
            """);
    }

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

    private static bool IsCliXml(ReadOnlySpan<char> line) =>
        line.Equals("#< CLIXML", StringComparison.Ordinal) || (line.StartsWith("<Objs ", StringComparison.Ordinal) && line.EndsWith("</Objs>", StringComparison.Ordinal));

    private static string StripLevelTag(ReadOnlySpan<char> line) =>
        line.Length > 6 && line.StartsWith("ERROR ", StringComparison.Ordinal) ? line[6..].TrimStart().ToString() :
        line.Length > 5 && line.StartsWith("WARN ", StringComparison.Ordinal) ? line[5..].TrimStart().ToString() : line.ToString();

    public static string DecodeScript(CommandSpec command) => Encoding.Unicode.GetString(Convert.FromBase64String(command.Arguments[^1]));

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
            Environment = new Dictionary<string, string> { ["PATH"] = Path.Combine(root, "shims") + Path.PathSeparator + (Environment.GetEnvironmentVariable("PATH") ?? string.Empty) },
            WorkingDirectory = Path.GetTempPath(),
        };
}
