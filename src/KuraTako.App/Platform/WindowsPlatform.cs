using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Networking;
using KuraTako.Core.Processes;
using KuraTako.Core.Runtimes;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using Windows.ApplicationModel.DataTransfer;

namespace KuraTako.App.Platform;

internal static class Win32
{
    [DllImport("kernel32.dll", SetLastError = true)] public static extern SafeProcessHandle OpenProcess(uint a, [MarshalAs(UnmanagedType.Bool)] bool i, int id);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool K32EnumProcesses([Out] int[] ids, int cb, out int needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] public static extern bool QueryFullProcessImageNameW(SafeProcessHandle p, uint f, [Out] char[] n, ref int s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern SafeFileHandle CreateFileW(string n, uint a, uint sh, IntPtr sec, uint d, uint f, IntPtr t);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern int GetFinalPathNameByHandleW(SafeFileHandle f, [Out] char[] p, int s, uint fl);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool DeviceIoControl(SafeFileHandle d, uint c, byte[] i, int ins, IntPtr o, int os, out int r, IntPtr ov);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string? n);
    [DllImport("kernel32.dll")] public static extern IntPtr GetProcAddress(IntPtr m, IntPtr ord);
    [DllImport("ntdll.dll")] public static extern uint NtQueryInformationProcess(SafeProcessHandle p, int c, IntPtr i, int l, out int r);
    [DllImport("iphlpapi.dll")] public static extern uint GetExtendedTcpTable(IntPtr t, ref int s, [MarshalAs(UnmanagedType.Bool)] bool sort, int fam, int cls, uint res);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool Shell_NotifyIconW(uint m, ref NOTIFYICONDATAW d);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr SendMessageTimeoutW(IntPtr h, uint m, IntPtr w, string l, uint f, uint t, out IntPtr r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowExW(uint ex, string c, string n, uint s, int x, int y, int w, int h, IntPtr p, IntPtr m, IntPtr i, IntPtr lp);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadImageW(IntPtr i, string n, uint t, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr i);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int idx);
    [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int idx, uint dpi);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] public static extern bool DestroyMenu(IntPtr m);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenuW(IntPtr m, uint f, nuint id, string? t);
    [DllImport("user32.dll")] public static extern bool SetMenuDefaultItem(IntPtr m, uint i, uint p);
    [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(IntPtr m, uint f, int x, int y, IntPtr h, IntPtr t);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool ShutdownBlockReasonCreate(IntPtr h, string r);
    [DllImport("user32.dll")] public static extern bool ShutdownBlockReasonDestroy(IntPtr h);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct WNDCLASSEXW { public uint cbSize, style; public IntPtr lpfnWndProc; public int cbClsExtra, cbWndExtra; public IntPtr hInstance, hIcon, hCursor, hbrBackground; public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct NOTIFYICONDATAW { public uint cbSize; public IntPtr hWnd; public uint uID, uFlags, uCallbackMessage; public IntPtr hIcon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip; public uint dwState, dwStateMask; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo; public uint uVersion; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle; public uint dwInfoFlags; public Guid guidItem; public IntPtr hBalloonIcon; }
}

public static class Shell
{
    public static void OpenPowerShell(string cmd, string title) { var s = $"$Host.UI.RawUI.WindowTitle = {SafeFormat.PowerShellQuote(title)}; {cmd}"; if (!TryStart(ScoopCli.PowerShellPath(), ["-NoLogo", "-NoExit", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(s))], true)) throw new InvalidOperationException("無法啟動 Windows PowerShell。"); }
    public static void StartDatabaseClient(DatabaseClientCommand c) { var psi = new ProcessStartInfo(c.ExecutablePath) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(c.ExecutablePath) ?? string.Empty }; if (c.CommandLine is { } l) psi.Arguments = l; else foreach (var a in c.Arguments) psi.ArgumentList.Add(a); using var _ = Process.Start(psi); }
    public static void OpenFolder(string path) { Directory.CreateDirectory(path); TryStart("explorer.exe", [path]); }
    public static void OpenUrl(Uri url) { if (url.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("Only https links are opened.", nameof(url)); try { using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); } catch (Win32Exception) { } }
    public static void OpenTextFile(string path) { try { using var _ = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, Verb = "open" }); } catch (Win32Exception) { TryStart("notepad.exe", [path]); } }
    public static void CopyToClipboard(string text) { var pkg = new DataPackage(); pkg.SetText(text); Clipboard.SetContent(pkg); Clipboard.Flush(); }
    private static bool TryStart(string exe, IEnumerable<string> args, bool newConsole = false) { var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = !newConsole }; foreach (var a in args) psi.ArgumentList.Add(a); try { using var _ = Process.Start(psi); return true; } catch (Win32Exception) { return false; } }
}

public static class InstalledPrograms
{
    public static IEnumerable<string> Locations(string exe, string dispName)
    {
        List<string> found = [];
        foreach (var (hive, view) in (ReadOnlySpan<(RegistryHive, RegistryView)>)[(RegistryHive.CurrentUser, RegistryView.Default), (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32)])
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using (var ap = root.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\App Paths\{exe}")) if (ap?.GetValue(null) is string p) found.Add(p.Trim('"'));
                using var un = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var n in un?.GetSubKeyNames() ?? [])
                {
                    using var e = un!.OpenSubKey(n);
                    if (e?.GetValue("DisplayName") is not string d || !d.Contains(dispName, StringComparison.OrdinalIgnoreCase)) continue;
                    if (e.GetValue("InstallLocation") is string { Length: > 0 } loc) found.Add(Path.Combine(loc.Trim('"'), exe));
                    if (e.GetValue("DisplayIcon") is string ic && ic.Split(',')[0].Trim('"') is var p && Path.GetFileName(p).Equals(exe, StringComparison.OrdinalIgnoreCase)) found.Add(p);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        return found;
    }
}

public sealed class WindowsPortOwnerLookup : IPortOwnerLookup
{
    public string? DescribeListener(int port) { if (TcpListeners.All().Where(l => l.Port == port).Select(l => (int?)l.Pid).FirstOrDefault() is not { } pid) return null; try { using var p = Process.GetProcessById(pid); return $"{p.ProcessName}.exe (PID {pid})"; } catch (ArgumentException) { return $"PID {pid}"; } }
}

public sealed class WindowsRunningPrograms : IRunningPrograms
{
    public IReadOnlyList<RunningProgram> List(Func<string, bool> include)
    {
        List<(int Id, string Image, string? Cmd)> found = []; var buf = ArrayPool<char>.Shared.Rent(32768);
        try { foreach (var pid in EnumPids()) { if (pid is 0 or 4) continue; using var h = Win32.OpenProcess(0x1000, false, pid); if (!h.IsInvalid && ImagePath(h, buf) is { } img && include(img)) found.Add((pid, img, CommandLine(h))); } }
        finally { ArrayPool<char>.Shared.Return(buf); }
        if (found.Count == 0) return [];
        var ports = TcpListeners.All().GroupBy(l => l.Pid).ToDictionary(g => g.Key, g => (IReadOnlyList<int>)g.Select(l => l.Port).Distinct().Order().ToList());
        return found.OrderBy(f => Path.GetFileName(f.Image), StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Id).Select(f => new RunningProgram(f.Id, f.Image, f.Cmd, ports.GetValueOrDefault(f.Id) ?? [])).ToList();
    }

    public string RealPath(string dir)
    {
        using var h = Win32.CreateFileW(dir, 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero); if (h.IsInvalid) return dir;
        var buf = ArrayPool<char>.Shared.Rent(32768);
        try { var len = Win32.GetFinalPathNameByHandleW(h, buf, buf.Length, 0); if (len <= 0 || len >= buf.Length) return dir; var s = buf.AsSpan(0, len); return s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? string.Concat(@"\\", s[8..]) : s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..].ToString() : s.ToString(); }
        finally { ArrayPool<char>.Shared.Return(buf); }
    }

    public IReadOnlyList<RunningProgram> End(IReadOnlyList<RunningProgram> progs, TimeSpan timeout)
    {
        List<(RunningProgram P, Process Proc)> ending = []; List<RunningProgram> failed = []; var buf = ArrayPool<char>.Shared.Rent(32768);
        try
        {
            foreach (var p in progs)
            {
                Process proc; try { proc = Process.GetProcessById(p.Id); } catch (ArgumentException) { continue; }
                using var h = Win32.OpenProcess(0x1000, false, p.Id);
                if (h.IsInvalid || !string.Equals(ImagePath(h, buf), p.ImagePath, StringComparison.OrdinalIgnoreCase)) { proc.Dispose(); continue; }
                try { proc.Kill(true); ending.Add((p, proc)); } catch (InvalidOperationException) { proc.Dispose(); } catch (AggregateException) { ending.Add((p, proc)); }
                catch (Exception e) when (e is Win32Exception or NotSupportedException) { bool ex; try { ex = proc.HasExited; } catch (Exception x) when (x is Win32Exception or InvalidOperationException) { ex = false; } if (!ex) failed.Add(p); proc.Dispose(); }
            }
        }
        finally { ArrayPool<char>.Shared.Return(buf); }
        var dl = DateTime.UtcNow + timeout;
        foreach (var (p, proc) in ending) using (proc) { var left = dl - DateTime.UtcNow; if (!proc.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero)) failed.Add(p); }
        return failed;
    }

    private static ReadOnlySpan<int> EnumPids() { var p = new int[1024]; for (var i = 0; i < 4; i++) { if (!Win32.K32EnumProcesses(p, p.Length * 4, out var need)) return []; var n = need / 4; if (n < p.Length) return p.AsSpan(0, n); p = new int[p.Length * 2]; } return p; }
    private static string? ImagePath(SafeProcessHandle h, char[] buf) { var n = buf.Length; return Win32.QueryFullProcessImageNameW(h, 0, buf, ref n) ? new string(buf, 0, n) : null; }

    private static string? CommandLine(SafeProcessHandle h)
    {
        for (int sz = 2048, i = 0; i < 3; i++)
        {
            var buf = Marshal.AllocHGlobal(sz);
            try { var st = Win32.NtQueryInformationProcess(h, 60, buf, sz, out var need); if (st is 0xC0000004 or 0x80000005 or 0xC0000023) { sz = Math.Max(need, sz * 2); continue; } if (st != 0) return null; var b = (ushort)Marshal.ReadInt16(buf); var ptr = Marshal.ReadIntPtr(buf, IntPtr.Size); return b == 0 || ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(ptr, b / 2); }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return null;
    }
}

internal static class TcpListeners
{
    public static List<(int Port, int Pid)> All() { List<(int, int)> found = []; Read(found, 2, 24, 8, 20); Read(found, 23, 56, 20, 52); return found; }
    private static void Read(List<(int, int)> found, int fam, int rowSz, int portOff, int pidOff)
    {
        var sz = 0; if (Win32.GetExtendedTcpTable(IntPtr.Zero, ref sz, false, fam, 3, 0) != 122 || sz <= 0) return;
        for (var i = 0; i < 3; i++)
        {
            var buf = Marshal.AllocHGlobal(sz);
            try { var r = Win32.GetExtendedTcpTable(buf, ref sz, false, fam, 3, 0); if (r == 122) continue; if (r != 0) return; for (int k = 0, n = Marshal.ReadInt32(buf); k < n; k++) { var row = buf + 4 + k * rowSz; var raw = (uint)Marshal.ReadInt32(row + portOff); found.Add(((int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF)), Marshal.ReadInt32(row + pidOff))); } return; }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mtx; private readonly EventWaitHandle _act; private readonly RegisteredWaitHandle _wait;
    private SingleInstance(Mutex m, EventWaitHandle a) { (_mtx, _act) = (m, a); _wait = ThreadPool.RegisterWaitForSingleObject(a, (_, _) => ActivationRequested?.Invoke(), null, Timeout.Infinite, false); }
    public event Action? ActivationRequested;
    public void Dispose() { _wait.Unregister(null); _act.Dispose(); _mtx.Dispose(); }

    public static SingleInstance? TryClaim(string dataDir)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDir)).ToUpperInvariant())))[..16];
        var act = new EventWaitHandle(false, EventResetMode.AutoReset, $"KuraTako.Activate.{key}"); var mtx = new Mutex(false, $"KuraTako.Instance.{key}", out var created);
        if (created) return new(mtx, act);
        Win32.AllowSetForegroundWindow(unchecked((uint)-1)); act.Set(); act.Dispose(); mtx.Dispose(); return null;
    }
}

public sealed class RegistryUserEnvironment(string userKey = RegistryUserEnvironment.UserKey) : IUserEnvironment
{
    public const string UserKey = "Environment";
    public string? GetUser(string n) { using var k = Registry.CurrentUser.OpenSubKey(userKey); return k?.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string; }
    public string? GetMachine(string n) { using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"); return k?.GetValue(n, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string; }
    public string Expand(string v) => Environment.ExpandEnvironmentVariables(v);
    public void Broadcast() { if (userKey == UserKey) Win32.SendMessageTimeoutW(new(0xFFFF), 0x001A, IntPtr.Zero, "Environment", 0x0002, 5000, out _); }

    public void SetUser(string name, string? value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(userKey, true);
        if (value is null) { k.DeleteValue(name, false); return; }
        var exists = k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
        var kind = exists ? k.GetValueKind(name) : RegistryValueKind.Unknown;
        if (kind != RegistryValueKind.ExpandString) kind = value.Contains('%') || (!exists && name.Equals(RuntimeDefaults.PathVariable, StringComparison.OrdinalIgnoreCase)) ? RegistryValueKind.ExpandString : RegistryValueKind.String;
        k.SetValue(name, value, kind);
    }
}

public sealed class WindowsJunctions : IJunctions
{
    public void Create(string link, string target)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException($"找不到資料夾「{full}」。");
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new IOException($"「{full}」是網路位置，Windows 的 junction 只能指向本機的資料夾。");
        var (sub, prt) = (Encoding.Unicode.GetBytes(@"\??\" + full), Encoding.Unicode.GetBytes(full));
        var names = sub.Length + 2 + prt.Length + 2;
        if (8 + names > ushort.MaxValue) throw new PathTooLongException($"路徑過長，無法建立連結：「{full}」。");
        Directory.CreateDirectory(link);
        try
        {
            using var h = Win32.CreateFileW(link, 0x40000000, 0, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero); if (h.IsInvalid) throw new Win32Exception();
            var buf = new byte[16 + names];
            BinaryPrimitives.WriteUInt32LittleEndian(buf, 0xA0000003); BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(4), (ushort)(8 + names));
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(10), (ushort)sub.Length); BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12), (ushort)(sub.Length + 2)); BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(14), (ushort)prt.Length);
            sub.CopyTo(buf, 16); prt.CopyTo(buf, 16 + sub.Length + 2);
            if (!Win32.DeviceIoControl(h, 0x000900A4, buf, buf.Length, IntPtr.Zero, 0, out _, IntPtr.Zero)) throw new Win32Exception();
        }
        catch { try { Directory.Delete(link); } catch (IOException) { } throw; }
    }

    public string? Target(string link) { try { var i = new DirectoryInfo(link); return i.Exists && i.Attributes.HasFlag(FileAttributes.ReparsePoint) && i.LinkTarget is { } t ? Path.GetFullPath(t.StartsWith(@"\??\", StringComparison.Ordinal) ? t[4..] : t, Path.GetDirectoryName(i.FullName)!) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; } }
    public void Delete(string link) { var i = new DirectoryInfo(link); if (!i.Exists) return; if (!i.Attributes.HasFlag(FileAttributes.ReparsePoint) && i.EnumerateFileSystemInfos().Any()) throw new IOException($"「{link}」不是 KuraTako 建立的連結，KuraTako 不會刪除它。請自行移走這個資料夾後再試一次。"); i.Delete(); }
}

public sealed record TrayMenuItem(string Text, Action? Invoke = null, bool Enabled = true, bool Checked = false, bool IsDefault = false, IReadOnlyList<TrayMenuItem>? Children = null) { public static readonly TrayMenuItem Separator = new("-"); }

public sealed class TrayIcon : IDisposable
{
    private delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
    private delegate int SetAppModeFn(int m); private delegate bool AllowDarkFn(IntPtr h, bool a); private delegate void VoidFn();
    private static readonly IntPtr UxTheme = Environment.OSVersion.Version.Build >= 18362 && NativeLibrary.TryLoad("uxtheme.dll", out var h) ? h : IntPtr.Zero;

    private readonly WndProc _wndProc; private readonly IntPtr _hwnd; private readonly uint _taskbarCreated; private readonly string _iconPath; private readonly Action<Exception> _onError;
    private IntPtr _icon; private string _tooltip; private bool _disposed;
    public event Action? Invoked; public event Func<IReadOnlyList<TrayMenuItem>>? MenuRequested; public event Action<bool>? SessionEnding; public event Func<string?>? SessionEndQuery;
    public bool IsVisible { get; private set; }

    public TrayIcon(string iconPath, string tooltip, Action<Exception> onError)
    {
        (_iconPath, _tooltip, _onError, _wndProc) = (iconPath, tooltip, onError, WindowProc);
        var mod = Win32.GetModuleHandleW(null);
        var wc = new Win32.WNDCLASSEXW { cbSize = (uint)Marshal.SizeOf<Win32.WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc), hInstance = mod, lpszClassName = "KuraTako.NotifyIconWindow" };
        if (Win32.RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != 1410) throw new Win32Exception();
        _hwnd = Win32.CreateWindowExW(0, wc.lpszClassName, "KuraTako", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, mod, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new Win32Exception();
        _taskbarCreated = Win32.RegisterWindowMessageW("TaskbarCreated");
        if (Ux<SetAppModeFn>(135) is { } set) { set(1); Ux<AllowDarkFn>(133)?.Invoke(_hwnd, true); RefreshDark(); }
        LoadIcon(); IsVisible = Add();
    }

    public void SetTooltip(string text) { _tooltip = text; if (IsVisible) { var d = NewData(0x84); Win32.Shell_NotifyIconW(1, ref d); } }
    public bool ShowNotification(string title, string text, bool quiet = false) { if (!IsVisible) return false; var d = NewData(0x10); (d.szInfoTitle, d.szInfo, d.dwInfoFlags) = (Trunc(title, 63), Trunc(text, 255), quiet ? 0x10u : 0); return Win32.Shell_NotifyIconW(1, ref d); }
    public void Dispose() { if (_disposed) return; _disposed = true; if (IsVisible) { var d = NewData(0); Win32.Shell_NotifyIconW(2, ref d); IsVisible = false; } Win32.DestroyWindow(_hwnd); if (_icon != IntPtr.Zero) Win32.DestroyIcon(_icon); }

    private bool Add() { var d = NewData(0x87); if (!Win32.Shell_NotifyIconW(0, ref d)) { Win32.Shell_NotifyIconW(2, ref d); if (!Win32.Shell_NotifyIconW(0, ref d)) return false; } d.uVersion = 4; Win32.Shell_NotifyIconW(4, ref d); return true; }
    private void LoadIcon() { var sz = Win32.GetSystemMetricsForDpi(49, Win32.GetDpiForSystem()); var ic = Win32.LoadImageW(IntPtr.Zero, _iconPath, 1, sz, sz, 0x10); if (ic == IntPtr.Zero) return; if (_icon != IntPtr.Zero) Win32.DestroyIcon(_icon); _icon = ic; }
    private Win32.NOTIFYICONDATAW NewData(uint flags) => new() { cbSize = (uint)Marshal.SizeOf<Win32.NOTIFYICONDATAW>(), hWnd = _hwnd, uID = 1, uFlags = flags, uCallbackMessage = 0x8001, hIcon = _icon, szTip = Trunc(_tooltip, 127), szInfo = string.Empty, szInfoTitle = string.Empty };
    private static string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
    private static void RefreshDark() { Ux<VoidFn>(104)?.Invoke(); Ux<VoidFn>(136)?.Invoke(); }
    private static T? Ux<T>(int ord) where T : Delegate => UxTheme == IntPtr.Zero ? null : Win32.GetProcAddress(UxTheme, ord) is var p && p != IntPtr.Zero ? Marshal.GetDelegateForFunctionPointer<T>(p) : null;

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr w, IntPtr l)
    {
        try
        {
            if (msg == 0x8001) { var ev = (uint)(l.ToInt64() & 0xFFFF); if (ev is 0x400 or 0x401) Invoked?.Invoke(); else if (ev == 0x7B) ShowMenu((short)(w.ToInt64() & 0xFFFF), (short)((w.ToInt64() >> 16) & 0xFFFF)); return IntPtr.Zero; }
            if (msg == _taskbarCreated && _taskbarCreated != 0) { LoadIcon(); IsVisible = Add(); return IntPtr.Zero; }
            if (msg == 0x1A && l != IntPtr.Zero && Marshal.PtrToStringUni(l) == "ImmersiveColorSet") RefreshDark();
            else if (msg == 0x11) { if (SessionEndQuery?.Invoke() is { } r) Win32.ShutdownBlockReasonCreate(hwnd, r); return 1; }
            else if (msg == 0x16) { if (w != IntPtr.Zero) SessionEnding?.Invoke((l.ToInt64() & 1) != 0); else Win32.ShutdownBlockReasonDestroy(hwnd); return IntPtr.Zero; }
        }
        catch (Exception e) { _onError(e); }
        return Win32.DefWindowProcW(hwnd, msg, w, l);
    }

    private void ShowMenu(int x, int y)
    {
        if (MenuRequested?.Invoke() is not { Count: > 0 } items) return;
        List<Action?> actions = []; var menu = BuildMenu(items, actions);
        try { Win32.SetForegroundWindow(_hwnd); var cmd = Win32.TrackPopupMenuEx(menu, 0x122u | (Win32.GetSystemMetrics(40) != 0 ? 0x8u : 0u), x, y, _hwnd, IntPtr.Zero); Win32.PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero); if (cmd > 0 && cmd <= actions.Count) actions[cmd - 1]?.Invoke(); }
        finally { Win32.DestroyMenu(menu); }
    }

    private static IntPtr BuildMenu(IReadOnlyList<TrayMenuItem> items, List<Action?> actions)
    {
        var menu = Win32.CreatePopupMenu();
        foreach (var item in items)
        {
            if (ReferenceEquals(item, TrayMenuItem.Separator)) { Win32.AppendMenuW(menu, 0x800, 0, null); continue; }
            var (text, flags) = (item.Text.Replace("&", "&&", StringComparison.Ordinal), (item.Enabled ? 0u : 0x1u) | (item.Checked ? 0x8u : 0u));
            if (item.Children is { Count: > 0 } ch) { Win32.AppendMenuW(menu, flags | 0x10, (nuint)BuildMenu(ch, actions), text); continue; }
            actions.Add(item.Invoke); Win32.AppendMenuW(menu, flags, (uint)actions.Count, text); if (item.IsDefault) Win32.SetMenuDefaultItem(menu, (uint)actions.Count, 0);
        }
        return menu;
    }
}
