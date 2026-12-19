using System.ComponentModel;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.App.Views;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KuraTako.App;

public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    private readonly AppState _state;
    private readonly List<Action> _badgeSubs = [];
    private readonly Dictionary<NavigationViewItem, InfoBadge> _badges = [];
    private bool _closeConfirmed;
    private bool _exiting;

    /// <summary>The notification-area icon, when Explorer accepted it; closing the window hides it there.</summary>
    public TrayIcon? Tray { get; set; }

    /// <summary>The databases are handled and the window is about to close: the app should end.</summary>
    public event Action? Exited;

    public MainWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        InfoBars.CollapseWhenClosed(Banner);
        SystemBackdrop = new MicaBackdrop();

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var w = Math.Min((int)(1180 * scale), (int)(work.Width * 0.92));
        var h = Math.Min((int)(760 * scale), (int)(work.Height * 0.92));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p) { p.PreferredMinimumWidth = Math.Min((int)(900 * scale), w); p.PreferredMinimumHeight = Math.Min((int)(560 * scale), h); }
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        Activated += (_, e) => AppTitleText.Opacity = e.WindowActivationState == WindowActivationState.Deactivated ? 0.5 : 1;

        _state.Instances.CollectionChanged += (_, _) => { RebuildInstanceItems(); UpdateSummary(); };
        _state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.RunningCount)) UpdateSummary(); };
        _state.Notified += (msg, kind) =>
        {
            ShowBanner("", msg, kind);
            if (kind == NoticeKind.Error && !AppWindow.IsVisible) Tray?.ShowNotification("發生錯誤", msg);
        };
        _state.ScoopJobFinished += OnScoopJobFinished;
        AppWindow.Closing += OnClosing;
        Nav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => UpdatePaneFooter());

        RebuildInstanceItems();
        UpdateSummary();
        UpdatePaneFooter();
        ShowContent(null);
    }

    public void SelectInstance(InstanceViewModel vm) =>
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, vm));

    public void ShowVersionCenter() => Nav.SelectedItem = VersionCenterItem;

    /// <summary>The Version Center's PHP and Node.js tab.</summary>
    public void ShowRuntimeVersions()
    {
        _state.VersionCenterShowsRuntimes = true;
        // Already showing the Version Center: open it again so it picks the tab.
        if (ReferenceEquals(Nav.SelectedItem, VersionCenterItem)) ShowContent(new VersionCenterView(_state, this));
        else ShowVersionCenter();
    }

    /// <summary>Brings the window back from the notification area (or from being minimized) to the front.</summary>
    public void ShowAndActivate()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore();
        AppWindow.Show();
        Activate();
        SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    public void ShowSettings() => Nav.SelectedItem = Nav.SettingsItem;

    private void RebuildInstanceItems()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag as InstanceViewModel;
        foreach (var unsub in _badgeSubs) unsub();
        _badgeSubs.Clear();
        _badges.Clear();
        Nav.MenuItems.Clear();
        foreach (var vm in _state.Instances)
        {
            var badge = new InfoBadge { Width = 8, Height = 8, Background = vm.StatusBrush };
            PropertyChangedEventHandler onChanged = (_, e) => { if (e.PropertyName == nameof(InstanceViewModel.StatusBrush)) badge.Background = vm.StatusBrush; };
            vm.PropertyChanged += onChanged;
            _badgeSubs.Add(() => vm.PropertyChanged -= onChanged);

            var item = new NavigationViewItem
            {
                Tag = vm, Height = 52, Content = new InstanceNavItem(vm),
                Icon = new FontIcon { Glyph = "\uE1D3", Foreground = vm.AccentBrush },
                InfoBadge = Nav.IsPaneOpen ? null : badge,
            };
            ToolTipService.SetToolTip(item, vm.Details);
            _badges[item] = badge;
            Nav.MenuItems.Add(item);
        }
        if (selected is not null && _state.Instances.Contains(selected)) SelectInstance(selected);
    }

    private void UpdateSummary() =>
        RunningSummary.Text = _state.Instances.Count == 0 ? "尚未建立任何實例" : $"{_state.RunningCount} / {_state.Instances.Count} 個實例運行中";

    private void UpdatePaneFooter()
    {
        var open = Nav.IsPaneOpen;
        PaneFooterPanel.Margin = open ? new Thickness(12, 4, 12, 8) : new Thickness(4, 4, 4, 8);
        RunningSummary.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        StartAllLabel.Visibility = StopAllLabel.Visibility = CloseShopLabel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        StartAllIcon.FontSize = StopAllIcon.FontSize = CloseShopIcon.FontSize = open ? 12 : 16;
        BulkButtons.ColumnDefinitions[1].Width = open ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        BulkButtons.ColumnSpacing = open ? 6 : 0;
        Grid.SetColumn(StopAllButton, open ? 1 : 0);
        Grid.SetRow(StopAllButton, open ? 0 : 1);
        Grid.SetRow(CloseShopButton, open ? 1 : 2);
        foreach (var btn in (ReadOnlySpan<Button>)[StartAllButton, StopAllButton, CloseShopButton])
        {
            btn.HorizontalAlignment = open ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
            btn.Width = open ? double.NaN : 40;
            btn.Height = open ? double.NaN : 36;
            btn.Padding = open ? new Thickness(11, 5, 11, 6) : new Thickness(0);
        }
        foreach (var (item, badge) in _badges) item.InfoBadge = open ? null : badge;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) =>
        ShowContent(args.IsSettingsSelected ? new SettingsView(_state)
            : args.SelectedItem is NavigationViewItem { Tag: InstanceViewModel vm } ? new InstanceDetailView(_state, this, vm)
            : ReferenceEquals(args.SelectedItem, VersionCenterItem) ? new VersionCenterView(_state, this)
            : null);

    private async void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == NewInstanceItem) await ShowCreateInstanceDialogAsync();
    }

    public async Task ShowCreateInstanceDialogAsync(DatabaseEngineType? engine = null)
    {
        var dialog = new CreateInstanceDialog(_state, engine) { XamlRoot = Content.XamlRoot };
        if (await Dialogs.ShowAsync(dialog) is null) return;
        if (dialog.GoToVersionCenter) ShowVersionCenter();
        else if (dialog.Created is { } vm) { SelectInstance(vm); if (dialog.StartAfterCreate) await _state.StartAsync(vm); }
    }

    public async Task InstallWithScoopAsync(ScoopPackage? package)
    {
        if (_state.IsScoopBusy) { ShowVersionCenter(); return; }
        if (package?.Runtime is { } runtime && !await RuntimeInstallDialog.ShowAsync(Content.XamlRoot, package, runtime, _state.DefaultStatus(runtime)?.IsManaged == true)) return;
        if (!_state.IsScoopInstalled && !(await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, package, atStartup: false)).Install) return;
        ShowVersionCenter();
        await (package is null ? _state.InstallScoopAsync() : _state.InstallScoopPackageAsync(package));
    }

    public async Task OfferScoopSetupAsync()
    {
        var s = _state.Settings;
        if (!s.PromptInstallScoop || !s.AutoScanScoop || _state.IsScoopInstalled || _state.IsScoopBusy) return;
        var answer = await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, package: null, atStartup: true);
        if (answer.DontAskAgain) _state.SaveSettings(_state.Settings with { PromptInstallScoop = false });
        if (!answer.Install) return;
        ShowVersionCenter();
        await _state.InstallScoopAsync();
    }

    private void OnScoopJobFinished(ScoopJob job)
    {
        if (job.State == ScoopJobState.Canceled) return;
        if (!AppWindow.IsVisible) Tray?.ShowNotification(job.Title, job.Status);
        if (ContentHost.Content is VersionCenterView) return;
        var failed = job.State == ScoopJobState.Failed;
        ShowBanner(job.Title, job.Status, failed ? NoticeKind.Error : NoticeKind.Success);
        if (failed) { var b = new Button { Content = $"查看{job.Verb}過程" }; b.Click += (_, _) => ShowVersionCenter(); Banner.ActionButton = b; }
    }

    private void ShowContent(UIElement? view) { ContentHost.Content = view ?? new WelcomeView(_state, this); Banner.IsOpen = false; }

    private void ShowBanner(string title, string message, NoticeKind kind)
    {
        Banner.Severity = kind switch
        {
            NoticeKind.Error => InfoBarSeverity.Error,
            NoticeKind.Warning => InfoBarSeverity.Warning,
            _ => InfoBarSeverity.Success,
        };
        Banner.Title = title; Banner.Message = message; Banner.ActionButton = null; Banner.IsOpen = true;
    }

    private async void OnStartAll(object sender, RoutedEventArgs e) => await _state.StartAllAsync();
    private async void OnStopAll(object sender, RoutedEventArgs e) => await _state.StopAllAsync();
    private async void OnCloseShop(object sender, RoutedEventArgs e) => await ExitAsync(stopDatabases: true);

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        args.Cancel = true;
        if (_exiting) return;
        if (_state.Settings.CloseToTray && Tray is { IsVisible: true } tray)
        {
            AppWindow.Hide();
            if (!_state.Settings.TrayHintShown)
            {
                tray.ShowNotification("KuraTako 仍在通知區域執行", "資料庫會繼續運作。按一下 KuraTako 圖示即可再開啟；要停止所有資料庫並結束，請在圖示的選單選「關店」。", quiet: true);
                _state.SaveSettings(_state.Settings with { TrayHintShown = true });
            }
            return;
        }
        await ExitAsync(stopDatabases: _state.Settings.QuitBehavior == QuitBehavior.StopAll);
    }

    /// <summary>
    /// Ends KuraTako: cancels a Scoop run, stops every database first when <paramref name="stopDatabases"/> (關店 always
    /// does), then closes. The window comes back to show the progress, since this can take a few seconds per database.
    /// </summary>
    public async Task ExitAsync(bool stopDatabases)
    {
        if (_exiting) return;
        _exiting = true;
        var stopDbs = stopDatabases && _state.AnyActive;
        if (stopDbs || _state.IsScoopBusy)
        {
            ShowAndActivate();
            ClosingText.Text = _state.IsScoopBusy ? $"正在中止{_state.ScoopJob?.Verb}…" : "正在停止所有資料庫…";
            ClosingOverlay.Visibility = Visibility.Visible;
            await _state.CancelScoopJobAsync();
            if (stopDbs) { ClosingText.Text = "正在停止所有資料庫…"; await _state.StopAllAsync(); }
        }
        _closeConfirmed = true;
        Exited?.Invoke();
        Close();
    }
}
