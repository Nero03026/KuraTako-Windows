using System.ComponentModel;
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

    private readonly AppState _state;
    private readonly List<Action> _statusBadgeSubscriptions = [];
    private readonly Dictionary<NavigationViewItem, InfoBadge> _statusBadges = [];
    private bool _closeConfirmed;

    public MainWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        InfoBars.CollapseWhenClosed(Banner);
        SystemBackdrop = new MicaBackdrop();
        // AppWindow sizes are in physical pixels: scale the design size by DPI, then fit and center it
        // on the work area (the DPI seen before the first show can belong to another monitor).
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var width = Math.Min((int)(1180 * scale), (int)(work.Width * 0.92));
        var height = Math.Min((int)(760 * scale), (int)(work.Height * 0.92));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(900 * scale), width);
            presenter.PreferredMinimumHeight = Math.Min((int)(560 * scale), height);
        }
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        // Draw our own title bar so Mica runs edge to edge; caption buttons follow the app's light / dark mode.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;
        Activated += (_, e) => AppTitleText.Opacity = e.WindowActivationState == WindowActivationState.Deactivated ? 0.5 : 1;

        _state.Instances.CollectionChanged += (_, _) =>
        {
            RebuildInstanceItems();
            UpdateSummary();
        };
        RebuildInstanceItems();
        _state.PropertyChanged += OnStateChanged;
        _state.Notified += ShowBanner;
        _state.ScoopJobFinished += OnScoopJobFinished;
        AppWindow.Closing += OnClosing;
        UpdateSummary();
        Nav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => UpdatePaneFooter());
        UpdatePaneFooter();
        ShowContent(null);
    }

    public void SelectInstance(InstanceViewModel vm) =>
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, vm));

    /// <summary>One NavigationViewItem per instance, keeping the current selection when it still exists.</summary>
    private void RebuildInstanceItems()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag as InstanceViewModel;
        foreach (var unsubscribe in _statusBadgeSubscriptions) unsubscribe();
        _statusBadgeSubscriptions.Clear();
        _statusBadges.Clear();
        Nav.MenuItems.Clear();
        foreach (var vm in _state.Instances)
        {
            var item = new NavigationViewItem
            {
                Tag = vm,
                Height = 52,
                Content = new InstanceNavItem(vm),
                Icon = new FontIcon { Glyph = "\uE1D3", Foreground = vm.AccentBrush },
            };
            ToolTipService.SetToolTip(item, vm.Details);
            // The collapsed pane hides InstanceNavItem and its status dot, so the icon carries it as a badge.
            var badge = new InfoBadge { Width = 8, Height = 8, Background = vm.StatusBrush };
            PropertyChangedEventHandler onChanged = (_, e) =>
            {
                if (e.PropertyName == nameof(InstanceViewModel.StatusBrush)) badge.Background = vm.StatusBrush;
            };
            vm.PropertyChanged += onChanged;
            _statusBadgeSubscriptions.Add(() => vm.PropertyChanged -= onChanged);
            _statusBadges[item] = badge;
            item.InfoBadge = Nav.IsPaneOpen ? null : badge;
            Nav.MenuItems.Add(item);
        }
        if (selected is not null && _state.Instances.Contains(selected)) SelectInstance(selected);
    }

    public void ShowVersionCenter() => Nav.SelectedItem = VersionCenterItem;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.RunningCount)) UpdateSummary();
    }

    private void UpdateSummary() =>
        RunningSummary.Text = _state.Instances.Count == 0
            ? "尚未建立任何實例"
            : $"{_state.RunningCount} / {_state.Instances.Count} 個實例運行中";

    /// <summary>
    /// The collapsed pane is only as wide as a nav icon: hide the summary and labels and stack the bulk
    /// buttons as icon-only buttons (their tooltips carry the labels), so nothing wraps or gets clipped.
    /// </summary>
    private void UpdatePaneFooter()
    {
        var open = Nav.IsPaneOpen;
        PaneFooterPanel.Margin = open ? new Thickness(12, 4, 12, 8) : new Thickness(4, 4, 4, 8);
        RunningSummary.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        BulkButtons.Orientation = open ? Orientation.Horizontal : Orientation.Vertical;
        foreach (var label in new[] { StartAllLabel, StopAllLabel })
            label.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (var icon in new[] { StartAllIcon, StopAllIcon })
            icon.FontSize = open ? 12 : 16;
        foreach (var button in new[] { StartAllButton, StopAllButton })
        {
            button.Width = open ? double.NaN : 40;
            button.Height = open ? double.NaN : 36;
            button.Padding = open ? new Thickness(11, 5, 11, 6) : new Thickness(0);
        }
        // Expanded items show the status dot in InstanceNavItem; only the collapsed icons need the badge.
        foreach (var (item, badge) in _statusBadges) item.InfoBadge = open ? null : badge;
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected) ShowContent(new SettingsView(_state));
        else if (args.SelectedItem is NavigationViewItem { Tag: InstanceViewModel vm }) ShowContent(new InstanceDetailView(_state, this, vm));
        else if (ReferenceEquals(args.SelectedItem, VersionCenterItem)) ShowContent(new VersionCenterView(_state, this));
        else ShowContent(null);
    }

    private async void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == NewInstanceItem) await ShowCreateInstanceDialogAsync();
    }

    public async Task ShowCreateInstanceDialogAsync(DatabaseEngineType? engine = null)
    {
        var dialog = new CreateInstanceDialog(_state, engine) { XamlRoot = Content.XamlRoot };
        if (await Dialogs.ShowAsync(dialog) is null) return;
        if (dialog.GoToVersionCenter) ShowVersionCenter();
        else if (dialog.Created is { } vm)
        {
            SelectInstance(vm);
            if (dialog.StartAfterCreate) await _state.StartAsync(vm);
        }
    }

    // MARK: - Scoop

    /// <summary>
    /// Every "install" button ends here: confirms first when Scoop itself is missing (it changes the user PATH),
    /// then shows the version center, where the progress card lives.
    /// </summary>
    public async Task InstallWithScoopAsync(ScoopPackage? package)
    {
        if (_state.IsScoopBusy)
        {
            ShowVersionCenter();
            return;
        }
        if (!_state.IsScoopInstalled)
        {
            var answer = await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, package, atStartup: false);
            if (!answer.Install) return;
        }
        ShowVersionCenter();
        await (package is null ? _state.InstallScoopAsync() : _state.InstallScoopPackageAsync(package));
    }

    /// <summary>At launch: offers to install Scoop when it is missing, unless the user said not to ask again.</summary>
    public async Task OfferScoopSetupAsync()
    {
        var settings = _state.Settings;
        if (!settings.PromptInstallScoop || !settings.AutoScanScoop || _state.IsScoopInstalled || _state.IsScoopBusy) return;
        var answer = await ScoopSetupDialog.ShowAsync(Content.XamlRoot, _state.ScoopInstallRoot, package: null, atStartup: true);
        if (answer.DontAskAgain) _state.SaveSettings(_state.Settings with { PromptInstallScoop = false });
        if (!answer.Install) return;
        ShowVersionCenter();
        await _state.InstallScoopAsync();
    }

    /// <summary>The version center shows the outcome on its card; anywhere else, say it in the banner.</summary>
    private void OnScoopJobFinished(ScoopJob job)
    {
        if (ContentHost.Content is VersionCenterView || job.State == ScoopJobState.Canceled) return;
        var failed = job.State == ScoopJobState.Failed;
        ShowBanner(job.Title, job.Status, failed);
        if (failed)
        {
            // The reason is usually in the full output, which lives on the version center's job card.
            var details = new Button { Content = "查看安裝過程" };
            details.Click += (_, _) => ShowVersionCenter();
            Banner.ActionButton = details;
        }
    }

    private void ShowContent(UIElement? view)
    {
        ContentHost.Content = view ?? new WelcomeView(_state, this);
        Banner.IsOpen = false;
    }

    private void ShowBanner(string message, bool isError) => ShowBanner("", message, isError);

    private void ShowBanner(string title, string message, bool isError)
    {
        Banner.Severity = isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        Banner.Title = title;
        Banner.Message = message;
        Banner.ActionButton = null;
        Banner.IsOpen = true;
    }

    private async void OnStartAll(object sender, RoutedEventArgs e) => await _state.StartAllAsync();

    private async void OnStopAll(object sender, RoutedEventArgs e) => await _state.StopAllAsync();

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed) return;
        var stopDatabases = _state.Settings.QuitBehavior == QuitBehavior.StopAll && _state.AnyActive;
        if (!stopDatabases && !_state.IsScoopBusy) return;
        args.Cancel = true;
        ClosingText.Text = _state.IsScoopBusy ? "正在中止安裝…" : "正在停止所有資料庫…";
        ClosingOverlay.Visibility = Visibility.Visible;
        // An install left running would carry on with no window to report to.
        await _state.CancelScoopJobAsync();
        if (stopDatabases)
        {
            ClosingText.Text = "正在停止所有資料庫…";
            await _state.StopAllAsync();
        }
        _closeConfirmed = true;
        Close();
    }
}
