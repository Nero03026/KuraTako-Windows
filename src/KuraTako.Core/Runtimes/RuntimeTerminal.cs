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
    public static string Script(InstalledRuntime runtime, string workingDirectory)
    {
        var entries = PathEntries(runtime);
        if (entries.FirstOrDefault(e => e.Contains(';')) is { } bad)
            throw new InvalidOperationException($"「{bad}」的路徑含有分號（;），無法加入 PATH。請把這個版本移到名稱沒有分號的資料夾。");
        var path = string.Concat(entries.Select(e => e + ";"));
        var script = new StringBuilder();
        script.Append($"$env:PATH = {SafeFormat.PowerShellQuote(path)} + $env:PATH; ");
        if (runtime.Runtime == RuntimeType.Php)
        {
            script.Append(PhpIniScanDirectory(runtime) is { } scan
                ? $"$env:PHP_INI_SCAN_DIR = {SafeFormat.PowerShellQuote(scan)}; "
                : "Remove-Item Env:PHP_INI_SCAN_DIR -ErrorAction Ignore; ");
            script.Append("Remove-Item Env:PHPRC -ErrorAction Ignore; ");
        }
        script.Append($"Set-Location -LiteralPath {SafeFormat.PowerShellQuote(workingDirectory)}; ");
        script.Append($"Write-Host {SafeFormat.PowerShellQuote($"這個終端機使用 {runtime.DisplayName}：{runtime.ExecutablePath}")}");
        return script.ToString();
    }

    public static string WindowTitle(InstalledRuntime runtime) => $"KuraTako · {runtime.DisplayName}";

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
