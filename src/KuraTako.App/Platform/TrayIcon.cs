using System.Runtime.InteropServices;

namespace KuraTako.App.Platform;

/// <summary>One entry of the notification-area menu. Use <see cref="Separator"/> for a divider.</summary>
public sealed record TrayMenuItem(string Text, Action? Invoke = null, bool Enabled = true, bool Checked = false, bool IsDefault = false,
    IReadOnlyList<TrayMenuItem>? Children = null)
{
    public static readonly TrayMenuItem Separator = new("-");
}

/// <summary>
/// The notification-area icon (the macOS MenuBarExtra), through Shell_NotifyIcon. Its messages go to a hidden top-level
/// window created on the calling (UI) thread, so every event below is raised on that thread. A top-level window, unlike
/// a message-only one, also receives the TaskbarCreated broadcast, so the icon comes back after Explorer restarts.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = 0x8000 + 1; // WM_APP + 1
    private const uint IconId = 1;
    private const string WindowClass = "KuraTako.NotifyIconWindow";

    private readonly WndProc _wndProc; // referenced so the GC keeps the callback alive
    private readonly IntPtr _hwnd;
    private readonly uint _taskbarCreated;
    private readonly string _iconPath;
    private readonly Action<Exception> _onError;
    private IntPtr _icon;
    private string _tooltip;
    private bool _disposed;

    public TrayIcon(string iconPath, string tooltip, Action<Exception> onError)
    {
        _iconPath = iconPath;
        _tooltip = tooltip;
        _onError = onError;
        _wndProc = WindowProc;
        var module = GetModuleHandleW(null);
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(), lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = module, lpszClassName = WindowClass,
        };
        if (RegisterClassExW(ref wc) == 0 && Marshal.GetLastWin32Error() != ErrorClassAlreadyExists)
            throw new System.ComponentModel.Win32Exception();
        _hwnd = CreateWindowExW(0, WindowClass, "KuraTako", WsPopup, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
        if (_hwnd == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        DarkMenus.Enable(_hwnd);
        LoadIcon();
        IsVisible = Add();
    }

    /// <summary>Left click, or Enter / Space on the focused icon.</summary>
    public event Action? Invoked;
    /// <summary>Right click or the context-menu key: the items to show, built at that moment.</summary>
    public event Func<IReadOnlyList<TrayMenuItem>>? MenuRequested;
    /// <summary>
    /// Windows is ending the session (true: only this app, as Restart Manager does for an installer; false: logoff or
    /// shutdown). The process may end as soon as the handler returns.
    /// </summary>
    public event Action<bool>? SessionEnding;
    /// <summary>Asked before the session ends; return text to show as the reason shutdown waits, or null.</summary>
    public event Func<string?>? SessionEndQuery;

    /// <summary>Whether the icon is in the notification area (Explorer may not be running).</summary>
    public bool IsVisible { get; private set; }

    public void SetTooltip(string text)
    {
        _tooltip = text;
        if (IsVisible) Notify(NimModify, NifTip | NifShowTip);
    }

    /// <summary>
    /// A notification from the icon, shown by Windows 10 and 11 as a toast whose header already carries KuraTako's icon
    /// and name. (NIIF_LARGE_ICON with this small icon would make Windows reject the call with ERROR_INCORRECT_SIZE.)
    /// </summary>
    public bool ShowNotification(string title, string text, bool quiet = false)
    {
        if (!IsVisible) return false;
        var data = NewData(NifInfo);
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(text, 255);
        data.dwInfoFlags = quiet ? NiifNoSound : 0;
        return Shell_NotifyIconW(NimModify, ref data);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (IsVisible) { var data = NewData(0); Shell_NotifyIconW(NimDelete, ref data); IsVisible = false; }
        DestroyWindow(_hwnd);
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
    }

    private bool Add()
    {
        var data = NewData(NifMessage | NifIcon | NifTip | NifShowTip);
        if (!Shell_NotifyIconW(NimAdd, ref data))
        {
            // Left over from a previous run of this window (not normally possible) or Explorer not ready: replace it.
            Shell_NotifyIconW(NimDelete, ref data);
            if (!Shell_NotifyIconW(NimAdd, ref data)) return false;
        }
        data.uVersion = NotifyIconVersion4;
        Shell_NotifyIconW(NimSetVersion, ref data);
        return true;
    }

    private void LoadIcon()
    {
        var size = GetSystemMetricsForDpi(SmCxSmIcon, GetDpiForSystem());
        var icon = LoadImageW(IntPtr.Zero, _iconPath, ImageIcon, size, size, LrLoadFromFile);
        if (icon == IntPtr.Zero) return;
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = icon;
    }

    private bool Notify(uint message, uint flags) { var data = NewData(flags); return Shell_NotifyIconW(message, ref data); }

    private NOTIFYICONDATAW NewData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = IconId, uFlags = flags,
        uCallbackMessage = CallbackMessage, hIcon = _icon, szTip = Truncate(_tooltip, 127), szInfo = string.Empty, szInfoTitle = string.Empty,
    };

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (msg == CallbackMessage)
            {
                switch ((uint)(lParam.ToInt64() & 0xFFFF))
                {
                    case NinSelect or NinKeySelect: Invoked?.Invoke(); break;
                    case WmContextMenu: ShowMenu((short)(wParam.ToInt64() & 0xFFFF), (short)((wParam.ToInt64() >> 16) & 0xFFFF)); break;
                }
                return IntPtr.Zero;
            }
            if (msg == _taskbarCreated && _taskbarCreated != 0)
            {
                LoadIcon();
                IsVisible = Add();
                return IntPtr.Zero;
            }
            switch (msg)
            {
                case WmSettingChange when lParam != IntPtr.Zero && Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet":
                    DarkMenus.Refresh();
                    break;
                case WmQueryEndSession:
                    if (SessionEndQuery?.Invoke() is { } reason) ShutdownBlockReasonCreate(hwnd, reason);
                    return 1;
                case WmEndSession:
                    if (wParam != IntPtr.Zero) SessionEnding?.Invoke((lParam.ToInt64() & EndSessionCloseApp) != 0);
                    else ShutdownBlockReasonDestroy(hwnd);
                    return IntPtr.Zero;
            }
        }
        catch (Exception e) { _onError(e); }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowMenu(int x, int y)
    {
        if (MenuRequested?.Invoke() is not { Count: > 0 } items) return;
        var actions = new List<Action?>();
        var menu = BuildMenu(items, actions);
        try
        {
            // Without the foreground the menu would not close when clicking elsewhere (documented TrackPopupMenu caveat).
            SetForegroundWindow(_hwnd);
            var align = GetSystemMetrics(SmMenuDropAlignment) != 0 ? TpmRightAlign : TpmLeftAlign;
            var command = TrackPopupMenuEx(menu, TpmReturnCmd | TpmRightButton | TpmBottomAlign | align, x, y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, WmNull, IntPtr.Zero, IntPtr.Zero);
            if (command > 0 && command <= actions.Count) actions[command - 1]?.Invoke();
        }
        finally { DestroyMenu(menu); }
    }

    private static IntPtr BuildMenu(IReadOnlyList<TrayMenuItem> items, List<Action?> actions)
    {
        var menu = CreatePopupMenu();
        foreach (var item in items)
        {
            if (ReferenceEquals(item, TrayMenuItem.Separator)) { AppendMenuW(menu, MfSeparator, 0, null); continue; }
            // '&' marks an access key in menu text; names typed by the user are shown as they are.
            var text = item.Text.Replace("&", "&&", StringComparison.Ordinal);
            var flags = (item.Enabled ? 0u : MfGrayed) | (item.Checked ? MfChecked : 0u);
            if (item.Children is { Count: > 0 } children)
            {
                AppendMenuW(menu, flags | MfPopup, (nuint)BuildMenu(children, actions), text);
                continue;
            }
            actions.Add(item.Invoke);
            var id = (uint)actions.Count;
            AppendMenuW(menu, flags, id, text);
            if (item.IsDefault) SetMenuDefaultItem(menu, id, 0);
        }
        return menu;
    }

    private delegate IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    private const int ErrorClassAlreadyExists = 1410;
    private const uint WsPopup = 0x80000000;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4, NotifyIconVersion4 = 4;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10, NifShowTip = 0x80;
    private const uint NiifNoSound = 0x10;
    private const uint NinSelect = 0x400, NinKeySelect = 0x401, WmContextMenu = 0x7B, WmNull = 0;
    private const uint WmQueryEndSession = 0x11, WmEndSession = 0x16, WmSettingChange = 0x1A;
    private const long EndSessionCloseApp = 0x1;
    private const uint MfGrayed = 0x1, MfChecked = 0x8, MfPopup = 0x10, MfSeparator = 0x800;
    private const uint TpmLeftAlign = 0x0, TpmRightAlign = 0x8, TpmBottomAlign = 0x20, TpmRightButton = 0x2, TpmReturnCmd = 0x100;
    private const int SmCxSmIcon = 49, SmMenuDropAlignment = 40;
    private const uint ImageIcon = 1, LrLoadFromFile = 0x10;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr LoadImageW(IntPtr instance, string name, uint type, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpm);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);
    [DllImport("user32.dll")] private static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);
}

/// <summary>
/// Lets this process's Win32 menus follow the Windows app theme (dark or light), as the shell's own menus do. Windows
/// offers this only through uxtheme exports without names, known by ordinal since Windows 10 1903 and used by many
/// desktop apps; when they are missing the menus simply stay light.
/// </summary>
internal static class DarkMenus
{
    private delegate int SetPreferredAppModeFn(int mode);
    private delegate bool AllowDarkModeForWindowFn(IntPtr hwnd, bool allow);
    private delegate void VoidFn();

    private const int AllowDark = 1;
    private static readonly IntPtr UxTheme = Environment.OSVersion.Version.Build >= 18362 && NativeLibrary.TryLoad("uxtheme.dll", out var h) ? h : IntPtr.Zero;

    public static void Enable(IntPtr hwnd)
    {
        if (Get<SetPreferredAppModeFn>(135) is not { } setMode) return;
        setMode(AllowDark);
        Get<AllowDarkModeForWindowFn>(133)?.Invoke(hwnd, true);
        Refresh();
    }

    /// <summary>After the user switches between light and dark.</summary>
    public static void Refresh()
    {
        Get<VoidFn>(104)?.Invoke(); // RefreshImmersiveColorPolicyState
        Get<VoidFn>(136)?.Invoke(); // FlushMenuThemes
    }

    private static T? Get<T>(int ordinal) where T : Delegate
    {
        if (UxTheme == IntPtr.Zero) return null;
        var proc = GetProcAddress(UxTheme, ordinal);
        return proc == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(proc);
    }

    [DllImport("kernel32.dll")] private static extern IntPtr GetProcAddress(IntPtr module, IntPtr ordinal);
}
