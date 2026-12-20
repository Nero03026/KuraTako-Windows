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
using Microsoft.UI.Xaml.Shapes;

namespace KuraTako.App;

public sealed partial class MainWindow : Window
{
    private readonly AppState _state;
    private readonly List<Action> _badgeSubs = [];
    private readonly Dictionary<NavigationViewItem, InfoBadge> _badges = [];
    private bool _closeConfirmed, _exiting;

    public TrayIcon? Tray { get; set; }
    public event Action? Exited;

    public MainWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        InfoBars.CollapseWhenClosed(Banner);
        SystemBackdrop = new MicaBackdrop();
        var scale = Win32.GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var (w, h) = (Math.Min((int)(1180 * scale), (int)(work.Width * 0.92)), Math.Min((int)(760 * scale), (int)(work.Height * 0.92)));
        AppWindow.MoveAndResize(new(work.X + (work.Width - w) / 2, work.Y + (work.Height - h) / 2, w, h));
        if (AppWindow.Presenter is OverlappedPresenter p) (p.PreferredMinimumWidth, p.PreferredMinimumHeight) = (Math.Min((int)(900 * scale), w), Math.Min((int)(560 * scale), h));
        if (System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico") is var icon && File.Exists(icon)) AppWindow.SetIcon(icon);
        ExtendsContentIntoTitleBar = true; SetTitleBar(AppTitleBar); AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        Activated += (_, e) => AppTitleText.Opacity = e.WindowActivationState == WindowActivationState.Deactivated ? 0.5 : 1;

        _state.Instances.CollectionChanged += (_, _) => { RebuildInstanceItems(); UpdateSummary(); };
        _state.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AppState.RunningCount)) UpdateSummary(); };
        _state.Notified += (msg, kind) => { ShowBanner("", msg, kind); if (kind == NoticeKind.Error && !AppWindow.IsVisible) Tray?.ShowNotification("發生錯誤", msg); };
        _state.JobFinished += OnJobFinished;
        AppWindow.Closing += OnClosing;
        Nav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => UpdatePaneFooter());
        RebuildInstanceItems(); UpdateSummary(); UpdatePaneFooter(); ShowContent(null);
    }

    public void SelectInstance(InstanceViewModel vm) => Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, vm));
    public void ShowVersionCenter() => Nav.SelectedItem = VersionCenterItem;
    public void ShowSettings() => Nav.SelectedItem = Nav.SettingsItem;
    public void ShowRuntimeVersions() { _state.VersionCenterShowsRuntimes = true; if (ReferenceEquals(Nav.SelectedItem, VersionCenterItem)) ShowContent(new VersionCenterView(_state, this)); else ShowVersionCenter(); }
    public void ShowAndActivate() { if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p) p.Restore(); AppWindow.Show(); Activate(); Win32.SetForegroundWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)); }

    private void RebuildInstanceItems()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag as InstanceViewModel;
        foreach (var unsub in _badgeSubs) unsub();
        _badgeSubs.Clear(); _badges.Clear(); Nav.MenuItems.Clear();
        foreach (var vm in _state.Instances)
        {
            var badge = new InfoBadge { Width = 8, Height = 8, Background = vm.StatusBrush };
            var (nameText, subText) = (Ui.Text(vm.Name, trim: true), Ui.Text(vm.Subtitle, 0.65, caption: true));
            var dot = new Ellipse { Width = 9, Height = 9, Margin = new(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Fill = vm.StatusBrush };
            ToolTipService.SetToolTip(dot, vm.StatusLabel);
            PropertyChangedEventHandler onChanged = (_, e) => { if (e.PropertyName is nameof(InstanceViewModel.StatusBrush) or nameof(InstanceViewModel.StatusLabel)) { badge.Background = dot.Fill = vm.StatusBrush; ToolTipService.SetToolTip(dot, vm.StatusLabel); } else if (e.PropertyName == nameof(InstanceViewModel.Name)) nameText.Text = vm.Name; else if (e.PropertyName == nameof(InstanceViewModel.Subtitle)) subText.Text = vm.Subtitle; };
            vm.PropertyChanged += onChanged; _badgeSubs.Add(() => vm.PropertyChanged -= onChanged);
            var item = new NavigationViewItem { Tag = vm, Height = 52, Content = Ui.TwoCol(Ui.Stack(valign: VerticalAlignment.Center, children: [nameText, subText]), dot, new(1, GridUnitType.Star), GridLength.Auto, 10), Icon = new FontIcon { Glyph = "\uE1D3", Foreground = vm.AccentBrush }, InfoBadge = Nav.IsPaneOpen ? null : badge };
            ToolTipService.SetToolTip(item, vm.Details); _badges[item] = badge; Nav.MenuItems.Add(item);
        }
        if (selected is not null && _state.Instances.Contains(selected)) SelectInstance(selected);
    }

    private void UpdateSummary() => RunningSummary.Text = _state.Instances.Count == 0 ? "尚未建立任何實例" : $"{_state.RunningCount} / {_state.Instances.Count} 個實例運行中";

    private void UpdatePaneFooter()
    {
        var open = Nav.IsPaneOpen;
        PaneFooterPanel.Margin = new(open ? 12 : 4, 4, open ? 12 : 4, 8);
        RunningSummary.Visibility = StartAllLabel.Visibility = StopAllLabel.Visibility = CloseShopLabel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        StartAllIcon.FontSize = StopAllIcon.FontSize = CloseShopIcon.FontSize = open ? 12 : 16;
        BulkButtons.ColumnDefinitions[1].Width = open ? new(1, GridUnitType.Star) : new(0); BulkButtons.ColumnSpacing = open ? 6 : 0;
        Grid.SetColumn(StopAllButton, open ? 1 : 0); Grid.SetRow(StopAllButton, open ? 0 : 1); Grid.SetRow(CloseShopButton, open ? 1 : 2);
        foreach (var btn in (ReadOnlySpan<Button>)[StartAllButton, StopAllButton, CloseShopButton]) { btn.HorizontalAlignment = open ? HorizontalAlignment.Stretch : HorizontalAlignment.Left; (btn.Width, btn.Height) = open ? (double.NaN, double.NaN) : (40, 36); btn.Padding = open ? new(11, 5, 11, 6) : new(0); }
        foreach (var (item, badge) in _badges) item.InfoBadge = open ? null : badge;
    }

    private void OnSelectionChanged(NavigationView s, NavigationViewSelectionChangedEventArgs a) => ShowContent(a.IsSettingsSelected ? new SettingsView(_state) : a.SelectedItem is NavigationViewItem { Tag: InstanceViewModel vm } ? new InstanceDetailView(_state, this, vm) : ReferenceEquals(a.SelectedItem, VersionCenterItem) ? new VersionCenterView(_state, this) : null);
    private async void OnItemInvoked(NavigationView s, NavigationViewItemInvokedEventArgs a) { if (a.InvokedItemContainer == NewInstanceItem) await ShowCreateInstanceDialogAsync(); }

    public async Task ShowCreateInstanceDialogAsync(DatabaseEngineType? engine = null)
    {
        var dialog = new CreateInstanceDialog(_state, engine) { XamlRoot = Content.XamlRoot };
        if (await Dialogs.ShowAsync(dialog) is null) return;
        if (dialog.GoToVersionCenter) ShowVersionCenter();
        else if (dialog.Created is { } vm) { SelectInstance(vm); if (dialog.StartAfterCreate) await _state.StartAsync(vm); }
    }

    public async Task InstallWithScoopAsync(ScoopPackage? pkg)
    {
        if (_state.IsJobRunning) { ShowVersionCenter(); return; }
        if (pkg?.Runtime is { } rt && !await RuntimeInstallDialog.ShowAsync(Content.XamlRoot, pkg, rt, _state.DefaultStatus(rt)?.IsManaged == true)) return;
        if (!_state.IsScoopInstalled && !(await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, pkg, false)).Install) return;
        ShowVersionCenter(); await (pkg is null ? _state.InstallScoopAsync() : _state.InstallScoopPackageAsync(pkg));
    }

    public async Task OfferScoopSetupAsync()
    {
        if (!_state.Settings.PromptInstallScoop || !_state.Settings.AutoScanScoop || _state.IsScoopInstalled || _state.IsJobRunning) return;
        var ans = await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, null, true);
        if (ans.DontAskAgain) _state.SaveSettings(_state.Settings with { PromptInstallScoop = false });
        if (!ans.Install) return; ShowVersionCenter(); await _state.InstallScoopAsync();
    }

    private void OnJobFinished(InstallJob job)
    {
        if (job.State == InstallJobState.Canceled) return;
        if (!AppWindow.IsVisible) Tray?.ShowNotification(job.Title, job.Status);
        if (ContentHost.Content is VersionCenterView) return;
        var failed = job.State == InstallJobState.Failed;
        ShowBanner(job.Title, job.Status, failed ? NoticeKind.Error : NoticeKind.Success);
        if (failed) Banner.ActionButton = Ui.Button($"查看{job.Verb}過程", (_, _) => ShowVersionCenter());
    }

    private void ShowContent(UIElement? view) { ContentHost.Content = view ?? new WelcomeView(_state, this); Banner.IsOpen = false; }
    private void ShowBanner(string title, string msg, NoticeKind kind) { Banner.Severity = kind switch { NoticeKind.Error => InfoBarSeverity.Error, NoticeKind.Warning => InfoBarSeverity.Warning, _ => InfoBarSeverity.Success }; (Banner.Title, Banner.Message, Banner.ActionButton, Banner.IsOpen) = (title, msg, null, true); }
    private async void OnStartAll(object s, RoutedEventArgs e) => await _state.StartAllAsync();
    private async void OnStopAll(object s, RoutedEventArgs e) => await _state.StopAllAsync();
    private async void OnCloseShop(object s, RoutedEventArgs e) => await ExitAsync(true);

    private async void OnClosing(AppWindow s, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return; args.Cancel = true; if (_exiting) return;
        if (_state.Settings.CloseToTray && Tray is { IsVisible: true } tray)
        {
            AppWindow.Hide();
            if (!_state.Settings.TrayHintShown) { tray.ShowNotification("KuraTako 仍在通知區域執行", "資料庫會繼續運作。按一下 KuraTako 圖示即可再開啟；要停止所有資料庫並結束，請在圖示的選單選「關店」。", true); _state.SaveSettings(_state.Settings with { TrayHintShown = true }); }
            return;
        }
        await ExitAsync(_state.Settings.QuitBehavior == QuitBehavior.StopAll);
    }

    public async Task ExitAsync(bool stopDatabases)
    {
        if (_exiting) return; _exiting = true;
        var stopDbs = stopDatabases && _state.AnyActive;
        if (stopDbs || _state.IsJobRunning)
        {
            ShowAndActivate(); ClosingText.Text = _state.IsJobRunning ? $"正在中止{_state.Job?.Verb}…" : "正在停止所有資料庫…"; ClosingOverlay.Visibility = Visibility.Visible;
            await _state.CancelJobAsync();
            if (stopDbs) { ClosingText.Text = "正在停止所有資料庫…"; await _state.StopAllAsync(); }
        }
        _closeConfirmed = true; Exited?.Invoke(); Close();
    }
}
