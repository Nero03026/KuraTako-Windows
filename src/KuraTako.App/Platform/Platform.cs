using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Engines;
using KuraTako.Core.Networking;
using Windows.ApplicationModel.DataTransfer;

namespace KuraTako.App.Platform;

public static class Shell
{
    public const string WindowsTerminal = "wt.exe";
    public const string WindowsPowerShell = "powershell.exe";

    public static void OpenPowerShell(string command, string windowTitle, string preferredTerminal)
    {
        var script = $"$Host.UI.RawUI.WindowTitle = {SafeFormat.PowerShellQuote(windowTitle)}; {command}";
        string[] psArgs = [WindowsPowerShell, "-NoLogo", "-NoExit", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))];
        if (preferredTerminal.Equals(WindowsTerminal, StringComparison.OrdinalIgnoreCase) && TryStart(WindowsTerminal, ["new-tab", .. psArgs]))
            return;
        if (!TryStart(WindowsPowerShell, psArgs[1..], newConsole: true))
            throw new InvalidOperationException("無法啟動 PowerShell。");
    }

    public static void OpenFolder(string path) { Directory.CreateDirectory(path); TryStart("explorer.exe", [path]); }

    public static void OpenUrl(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("Only https links are opened.", nameof(url));
        try { using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { }
    }

    public static void OpenTextFile(string path)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" }); }
        catch (Win32Exception) { TryStart("notepad.exe", [path]); }
    }

    public static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
        Clipboard.Flush();
    }

    private static bool TryStart(string exe, IEnumerable<string> args, bool newConsole = false)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = !newConsole };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try { using var _ = Process.Start(psi); return true; }
        catch (Win32Exception) { return false; }
    }
}

public sealed class WindowsPortOwnerLookup : IPortOwnerLookup
{
    [DllImport("iphlpapi.dll", SetLastError = false)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort, int family, int tableClass, uint reserved);

    public string? DescribeListener(int port)
    {
        var pid = FindPid(port, family: 2, rowSize: 24, portOff: 8, pidOff: 20)
               ?? FindPid(port, family: 23, rowSize: 56, portOff: 20, pidOff: 52);
        if (pid is null) return null;
        try { using var p = Process.GetProcessById(pid.Value); return $"{p.ProcessName}.exe (PID {pid})"; }
        catch (ArgumentException) { return $"PID {pid}"; }
    }

    private static int? FindPid(int port, int family, int rowSize, int portOff, int pidOff)
    {
        var size = 0;
        if (GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0) != 122 || size <= 0) return null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var r = GetExtendedTcpTable(buf, ref size, false, family, 3, 0);
                if (r == 122) continue;
                if (r != 0) return null;
                var count = Marshal.ReadInt32(buf);
                for (var i = 0; i < count; i++)
                {
                    var row = buf + 4 + i * rowSize;
                    var raw = (uint)Marshal.ReadInt32(row + portOff);
                    if ((int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)) == port) return Marshal.ReadInt32(row + pidOff);
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return null;
    }
}
