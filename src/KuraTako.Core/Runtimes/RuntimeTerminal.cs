using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;

namespace KuraTako.Core.Runtimes;

/// <summary>
/// The PowerShell commands that make one terminal use a chosen PHP or Node.js version. They change only that
/// terminal's own environment: nothing is written to the user's PATH or other variables.
/// </summary>
public static class RuntimeTerminal
{
    /// <summary>
    /// Folders to put first on PATH: the version's own folder, and for Node.js the folder npm installs global
    /// packages into when its npmrc sets one (Scoop sets <c>persist\&lt;package&gt;\bin</c>), so their commands match it.
    /// </summary>
    public static IReadOnlyList<string> PathEntries(InstalledRuntime runtime)
    {
        List<string> entries = [runtime.RootDirectory];
        if (runtime.Runtime == RuntimeType.Node && NpmGlobalPrefix(runtime.RootDirectory) is { } prefix &&
            !entries.Contains(prefix, StringComparer.OrdinalIgnoreCase))
            entries.Add(prefix);
        return entries;
    }

    /// <summary>
    /// The <c>prefix</c> set in the npmrc that ships with Node.js (<c>node_modules\npm\npmrc</c>), when it names an
    /// existing folder. <c>${VAR}</c> references are expanded as npm does.
    /// </summary>
    public static string? NpmGlobalPrefix(string nodeRoot)
    {
        string[] lines;
        try { lines = File.ReadAllLines(Path.Combine(nodeRoot, "node_modules", "npm", "npmrc")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (!line.StartsWith("prefix", StringComparison.OrdinalIgnoreCase)) continue;
            var eq = line.IndexOf('=');
            if (eq < 0 || line[..eq].Trim().Length != "prefix".Length) continue;
            var value = ExpandNpmVariables(line[(eq + 1)..].Trim().Trim('"'));
            return value.Length > 0 && Path.IsPathFullyQualified(value) && Directory.Exists(value) ? value : null;
        }
        return null;
    }

    /// <summary>
    /// For PHP: the folders Scoop's packages keep php.ini and conf.d in (<c>cli</c>, linked to the persisted copy), which
    /// is also where <see cref="PhpExtensions"/> writes KuraTako's ini file for other builds. Null for a build that only
    /// reads the php.ini next to php.exe (the official ZIP, Laragon).
    /// </summary>
    public static string? PhpIniScanDirectory(InstalledRuntime php)
    {
        var cli = Path.Combine(php.RootDirectory, "cli");
        return Directory.Exists(cli) ? $"{cli};{Path.Combine(cli, "conf.d")}" : null;
    }

    /// <summary>
    /// The script run in the new terminal. Besides PATH, PHP needs <c>PHP_INI_SCAN_DIR</c> set for this version (or
    /// removed): Scoop sets one for the whole user, so another PHP would read that package's php.ini and load
    /// extensions built for a different PHP. <c>PHPRC</c> is removed for the same reason.
    /// </summary>
    /// <exception cref="InvalidOperationException">A folder to put on PATH has a ';' in its name: PATH can't hold it
    /// (PowerShell finds no command in a quoted entry).</exception>
    public static string Script(InstalledRuntime runtime, string workingDirectory) =>
        Script([runtime], workingDirectory, [($"這個終端機使用 {runtime.DisplayName}：{runtime.ExecutablePath}", false)]);

    /// <summary>
    /// The script for a terminal opened in a project (<see cref="ProjectVersions"/>): the versions it asks for go first
    /// on PATH, and a runtime it doesn't ask for is left to the default. Each runtime's line says what it uses and why,
    /// in yellow when the project asks for a version that isn't installed.
    /// </summary>
    /// <exception cref="InvalidOperationException">As for <see cref="Script(InstalledRuntime, string)"/>.</exception>
    public static string ProjectScript(IReadOnlyList<ProjectRuntime> plan, string workingDirectory)
    {
        var chosen = plan.Where(p => p.Chosen is not null).Select(p => p.Chosen!).ToList();
        var lines = plan.Select(p => (p.Chosen is { } c ? $"{p.Describe()}：{c.ExecutablePath}" : p.Describe(), p.Unmet)).ToList();
        return Script(chosen, workingDirectory, lines);
    }

    private static string Script(IReadOnlyList<InstalledRuntime> runtimes, string workingDirectory, IReadOnlyList<(string Text, bool Warning)> lines)
    {
        var entries = runtimes.SelectMany(PathEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (entries.FirstOrDefault(e => e.Contains(';')) is { } bad)
            throw new InvalidOperationException($"「{bad}」的路徑含有分號（;），無法加入 PATH。請把這個版本移到名稱沒有分號的資料夾。");
        var script = new StringBuilder();
        if (entries.Count > 0)
            script.Append($"$env:PATH = {SafeFormat.PowerShellQuote(string.Concat(entries.Select(e => e + ";")))} + $env:PATH; ");
        if (runtimes.FirstOrDefault(r => r.Runtime == RuntimeType.Php) is { } php)
        {
            script.Append(PhpIniScanDirectory(php) is { } scan
                ? $"$env:PHP_INI_SCAN_DIR = {SafeFormat.PowerShellQuote(scan)}; "
                : "Remove-Item Env:PHP_INI_SCAN_DIR -ErrorAction Ignore; ");
            script.Append("Remove-Item Env:PHPRC -ErrorAction Ignore; ");
        }
        script.Append($"Set-Location -LiteralPath {SafeFormat.PowerShellQuote(workingDirectory)}");
        foreach (var (text, warning) in lines)
            script.Append($"; Write-Host {SafeFormat.PowerShellQuote(text)}{(warning ? " -ForegroundColor Yellow" : string.Empty)}");
        return script.ToString();
    }

    public static string WindowTitle(InstalledRuntime runtime) => $"KuraTako · {runtime.DisplayName}";

    public static string ProjectWindowTitle(string folder) => $"KuraTako · {RecentProjects.Name(folder)}";

    private static string ExpandNpmVariables(string value)
    {
        var result = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            var end = value[i] == '$' && i + 1 < value.Length && value[i + 1] == '{' ? value.IndexOf('}', i + 2) : -1;
            if (end < 0) { result.Append(value[i]); continue; }
            result.Append(Environment.GetEnvironmentVariable(value[(i + 2)..end]) ?? string.Empty);
            i = end;
        }
        return result.ToString();
    }
}
