using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using KuraTako.Core.Engines;
using Windows.ApplicationModel.DataTransfer;

namespace KuraTako.App.Platform;

/// <summary>Launches external programs. Every argument goes through <c>ArgumentList</c>.</summary>
public static class Shell
{
    public const string WindowsTerminal = "wt.exe";
    public const string WindowsPowerShell = "powershell.exe";

    /// <summary>
    /// Opens a PowerShell window running <paramref name="command"/>. The script is passed with
    /// <c>-EncodedCommand</c>, so no quoting layer (wt.exe treats <c>;</c> as its own separator) can reinterpret it.
    /// </summary>
    public static void OpenPowerShell(string command, string windowTitle, string preferredTerminal)
    {
        var script = $"$Host.UI.RawUI.WindowTitle = {SafeFormat.PowerShellQuote(windowTitle)}; {command}";
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        string[] powershellArgs = [WindowsPowerShell, "-NoLogo", "-NoExit", "-EncodedCommand", encoded];

        if (preferredTerminal.Equals(WindowsTerminal, StringComparison.OrdinalIgnoreCase) &&
            TryStart(WindowsTerminal, ["new-tab", .. powershellArgs]))
            return;
        if (!TryStart(WindowsPowerShell, powershellArgs[1..], newConsole: true))
            throw new InvalidOperationException("無法啟動 PowerShell。");
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        TryStart("explorer.exe", [path]);
    }

    public static void RevealFile(string path) => TryStart("explorer.exe", [$"/select,{path}"]);

    /// <summary>Opens a text file in its associated editor, or Notepad when the extension (.conf) has none.</summary>
    public static void OpenTextFile(string path)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" });
        }
        catch (Win32Exception)
        {
            TryStart("notepad.exe", [path]);
        }
    }

    public static void OpenUrl(string url)
    {
        using var _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    public static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private static bool TryStart(string executable, IEnumerable<string> arguments, bool newConsole = false)
    {
        var psi = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = !newConsole };
        foreach (var arg in arguments) psi.ArgumentList.Add(arg);
        try
        {
            using var _ = Process.Start(psi);
            return true;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
