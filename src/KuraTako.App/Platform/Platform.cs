using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Networking;
using Microsoft.Win32;
using Windows.ApplicationModel.DataTransfer;

namespace KuraTako.App.Platform;

public static class Shell
{
    /// <summary>
    /// Opens a PowerShell window that runs <paramref name="command"/>. PowerShell gets a console of its own, which
    /// Windows shows in the user's default terminal app (Windows Terminal unless changed).
    /// </summary>
    /// <remarks>
    /// Not <c>wt.exe new-tab</c>: a tab opened that way takes the default profile's settings, and when that profile has
    /// <c>"elevate": true</c> Windows Terminal opens an elevated window instead, which from KuraTako showed nothing at
    /// all, so the command never ran. wt.exe has no switch to turn that off; the console hand-off ignores it.
    /// </remarks>
    public static void OpenPowerShell(string command, string windowTitle)
    {
        var script = $"$Host.UI.RawUI.WindowTitle = {SafeFormat.PowerShellQuote(windowTitle)}; {command}";
        if (!TryStart(ScoopCli.PowerShellPath(), ["-NoLogo", "-NoExit", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))], newConsole: true))
            throw new InvalidOperationException("無法啟動 Windows PowerShell。");
    }

    /// <summary>Starts a database client (<see cref="DatabaseClients"/>) with an instance's connection.</summary>
    /// <exception cref="Win32Exception">The program could not be started.</exception>
    public static void StartDatabaseClient(DatabaseClientCommand command)
    {
        var psi = new ProcessStartInfo(command.ExecutablePath)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(command.ExecutablePath) ?? string.Empty,
        };
        // HeidiSQL reads its raw command line with patterns, so it gets one built from fixed switches and values
        // DatabaseClients has checked; every other client gets its arguments one by one.
        if (command.CommandLine is { } line) psi.Arguments = line;
        else foreach (var a in command.Arguments) psi.ArgumentList.Add(a);
        using var _ = Process.Start(psi);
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

/// <summary>Where Windows says a program is installed: its uninstall entry and its App Paths key, both only read.</summary>
public static class InstalledPrograms
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths";

    /// <summary>
    /// Paths to <paramref name="executable"/> named by the uninstall entries whose name contains
    /// <paramref name="displayName"/> (their InstallLocation, or the program their icon comes from), and by its App
    /// Paths key; per user first, then 64- and 32-bit per machine. They may not exist.
    /// </summary>
    public static IEnumerable<string> Locations(string executable, string displayName)
    {
        List<string> found = [];
        (RegistryHive Hive, RegistryView View)[] roots =
            [(RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32)];
        foreach (var (hive, view) in roots)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using (var appPath = root.OpenSubKey($@"{AppPaths}\{executable}"))
                    if (appPath?.GetValue(null) is string path) found.Add(path.Trim('"'));
                using var uninstall = root.OpenSubKey(Uninstall);
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is not string display || !display.Contains(displayName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.GetValue("InstallLocation") is string { Length: > 0 } location)
                        found.Add(Path.Combine(location.Trim('"'), executable));
                    // "C:\Program Files\DBeaver\dbeaver.exe,0"
                    if (entry.GetValue("DisplayIcon") is string icon && icon.Split(',')[0].Trim('"') is var program &&
                        Path.GetFileName(program).Equals(executable, StringComparison.OrdinalIgnoreCase))
                        found.Add(program);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        }
        return found;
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
