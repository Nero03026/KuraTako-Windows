using System.Collections.ObjectModel;
using System.Collections.Specialized;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

public sealed partial class InstanceDetailView : UserControl
{
    private readonly AppState _state;
    private readonly MainWindow _window;
    private readonly ObservableCollection<LogLine> _filtered = [];
    private ScrollViewer? _logScroller;
    private bool _suppressToggles;
    private bool _scrollPending;
    /// <summary>The client the "open with" button starts: the one used last, when it is found.</summary>
    private (DatabaseClient Client, string? Path)? _client;

    public InstanceDetailView(AppState state, MainWindow window, InstanceViewModel viewModel)
    {
        _state = state;
        _window = window;
        ViewModel = viewModel;
        InitializeComponent();
        InfoBars.CollapseWhenClosed(CliMissingInfo);

        _suppressToggles = true;
        AutoStartSwitch.IsOn = viewModel.AutoStart;
        LockConfigSwitch.IsOn = viewModel.LockCustomConfig;
        _suppressToggles = false;

        UpdateCliSection();
        UpdateClientSection();
        var layout = state.Paths.InstanceLayout(viewModel.Id);
        ServerPathText.Text = viewModel.Instance.ServerBinaryPath;
        DataPathText.Text = layout.DataDirectory;
        ConfigPathText.Text = layout.ConfigFile(viewModel.Engine);
        LogList.ItemsSource = viewModel.Logs;

        Loaded += (_, _) => { ViewModel.Logs.CollectionChanged += OnLogsChanged; ViewModel.PropertyChanged += OnViewModelChanged; _state.PropertyChanged += OnStateChanged; };
        Unloaded += (_, _) => { ViewModel.Logs.CollectionChanged -= OnLogsChanged; ViewModel.PropertyChanged -= OnViewModelChanged; _state.PropertyChanged -= OnStateChanged; };
    }

    public InstanceViewModel ViewModel { get; }

    private void OnViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(InstanceViewModel.HasCli)) UpdateCliSection(); }
    private void OnStateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(AppState.IsJobRunning)) UpdateCliSection(); }

    private void UpdateCliSection()
    {
        CliSection.Visibility = ViewModel.HasCli ? Visibility.Visible : Visibility.Collapsed;
        var missingMongosh = !ViewModel.HasCli && ViewModel.Engine == DatabaseEngineType.MongoDb;
        CliMissingInfo.IsOpen = missingMongosh;
        if (!missingMongosh) return;

        var mongosh = ScoopCatalog.All.First(p => p.Name == "mongosh");
        CliMissingInfo.Title = "找不到 mongosh";
        CliMissingInfo.Message = "MongoDB 伺服器沒有附命令列工具，需另外安裝 mongosh 才能開啟 CLI。";
        var install = new Button { Content = _state.IsJobRunning ? "安裝進行中…" : "以 Scoop 安裝", IsEnabled = !_state.IsJobRunning };
        install.Click += async (_, _) => await _window.InstallWithScoopAsync(mongosh);
        CliMissingInfo.ActionButton = install;
    }

    private async void OnStart(object sender, RoutedEventArgs e) => await _state.StartAsync(ViewModel);
    private async void OnStop(object sender, RoutedEventArgs e) => await _state.StopAsync(ViewModel);
    private async void OnRestart(object sender, RoutedEventArgs e) => await _state.RestartAsync(ViewModel);
    private async void OnTestConnection(object sender, RoutedEventArgs e) => await _state.TestConnectionAsync(ViewModel);
    private void OnCopyUrl(object sender, RoutedEventArgs e) { Shell.CopyToClipboard(ViewModel.ConnectionUrl); _state.Notify("已複製連線網址。"); }
    private void OnCopyCli(object sender, RoutedEventArgs e) { if (ViewModel.CliCommand is { } c) { Shell.CopyToClipboard(c); _state.Notify("已複製 CLI 指令。"); } }
    private void OnOpenFolder(object sender, RoutedEventArgs e) => Shell.OpenFolder(_state.Paths.InstanceLayout(ViewModel.Id).RootDirectory);

    private void OnOpenCli(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CliCommand is not { } command) return;
        try { Shell.OpenPowerShell(command, $"KuraTako · {ViewModel.Name}"); }
        catch (InvalidOperationException ex) { _state.Notify(ex.Message, isError: true); }
    }

    /// <summary>
    /// The "open with" button: HeidiSQL or DBeaver (<see cref="DatabaseClients"/>), the one used last first. Its menu
    /// picks another, or tells KuraTako where one is when it isn't found.
    /// </summary>
    private void UpdateClientSection()
    {
        var clients = DatabaseClients.For(ViewModel.Engine).Select(c => (Client: c, Path: _state.FindDatabaseClient(c))).ToList();
        ClientSection.Visibility = clients.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (clients.Count == 0) return;

        var found = clients.Where(c => c.Path is not null).ToList();
        var preferred = found.FindIndex(c => c.Client.Id.Equals(_state.Settings.PreferredDbClient, StringComparison.OrdinalIgnoreCase));
        _client = preferred >= 0 ? found[preferred] : found.Count > 0 ? found[0] : null;
        OpenClientText.Text = _client is { } primary ? $"以 {primary.Client.Name} 開啟" : "以資料庫工具開啟";
        AutomationProperties.SetName(OpenClientButton, OpenClientText.Text);
        ClientHint.Text = found.Count > 0 ? string.Empty
            : $"找不到 {string.Join(" 或 ", clients.Select(c => c.Client.Name))}。安裝後即可使用；裝在其他位置時，請從按鈕右側的選單指定。";

        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var (client, path) in clients)
        {
            var item = new MenuFlyoutItem { Text = path is null ? $"{client.Name}：找不到，指定位置…" : $"以 {client.Name} 開啟" };
            if (path is not null && _client?.Client == client) item.Icon = new FontIcon { Glyph = "\uE73E" };
            item.Click += async (_, _) =>
            {
                if (path is not null) _state.OpenInDatabaseClient(ViewModel, client, path);
                else if (await PickClientAsync(client) is { } picked) _state.OpenInDatabaseClient(ViewModel, client, picked);
                UpdateClientSection();
            };
            menu.Items.Add(item);
        }
        var locate = new MenuFlyoutSubItem { Text = "指定程式位置", Icon = new FontIcon { Glyph = "\uE838" } };
        foreach (var (client, path) in clients)
        {
            var item = new MenuFlyoutItem { Text = path is null ? $"{client.Name}…" : $"{client.Name}（{path}）…" };
            item.Click += async (_, _) => { if (await PickClientAsync(client) is not null) UpdateClientSection(); };
            locate.Items.Add(item);
        }
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(locate);
        OpenClientButton.Flyout = menu;
    }

    private async Task<string?> PickClientAsync(DatabaseClient client)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(_window.AppWindow.Id) { FileTypeFilter = { ".exe" } };
        if (await picker.PickSingleFileAsync() is not { } result) return null;
        _state.SetDatabaseClientPath(client, result.Path);
        return result.Path;
    }

    private void OnOpenClient(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (_client is { } c && c.Path is { } path) _state.OpenInDatabaseClient(ViewModel, c.Client, path);
        // Nothing found: the menu says where to point KuraTako.
        else OpenClientButton.Flyout?.ShowAt(OpenClientButton);
        UpdateClientSection();
    }

    private void OnEditConfig(object sender, RoutedEventArgs e) => OpenExisting(_state.Paths.InstanceLayout(ViewModel.Id).ConfigFile(ViewModel.Engine), "設定檔尚未產生，請先啟動一次實例。");
    private void OnOpenLogFile(object sender, RoutedEventArgs e) => OpenExisting(_state.Paths.InstanceLayout(ViewModel.Id).ServiceLogFile, "目前還沒有日誌檔。");
    private void OpenExisting(string path, string missing) { if (File.Exists(path)) Shell.OpenTextFile(path); else _state.Notify(missing, isError: true); }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"刪除「{ViewModel.Name}」？",
            Content = "會停止服務並永久刪除此實例的資料、設定與日誌。此動作無法復原。",
            PrimaryButtonText = "刪除", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary) await _state.DeleteInstanceAsync(ViewModel);
    }

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggles && AutoStartSwitch.IsOn != ViewModel.AutoStart) _state.UpdateOptions(ViewModel, o => o with { AutoStart = AutoStartSwitch.IsOn });
    }

    private void OnLockConfigToggled(object sender, RoutedEventArgs e)
    {
        if (!_suppressToggles && LockConfigSwitch.IsOn != ViewModel.LockCustomConfig) _state.UpdateOptions(ViewModel, o => o with { LockCustomConfig = LockConfigSwitch.IsOn });
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var showLogs = sender.SelectedItem == LogsTab;
        OverviewPanel.Visibility = showLogs ? Visibility.Collapsed : Visibility.Visible;
        LogsPanel.Visibility = showLogs ? Visibility.Visible : Visibility.Collapsed;
        if (showLogs) ScrollToEnd();
    }

    private void OnClearLogs(object sender, RoutedEventArgs e) { _state.ClearLogs(ViewModel); _filtered.Clear(); }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        var filter = FilterBox.Text.Trim();
        if (filter.Length == 0) LogList.ItemsSource = ViewModel.Logs;
        else
        {
            _filtered.Clear();
            foreach (var line in ViewModel.Logs.Where(l => l.Text.Contains(filter, StringComparison.OrdinalIgnoreCase))) _filtered.Add(line);
            LogList.ItemsSource = _filtered;
        }
        ScrollToEnd();
    }

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var filter = FilterBox.Text.Trim();
        if (filter.Length > 0)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
            {
                foreach (var line in e.NewItems.OfType<LogLine>().Where(l => l.Text.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                    _filtered.Add(line);
                while (_filtered.Count > InstanceProcessManager.MaxBufferedLines) _filtered.RemoveAt(0);
            }
            else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems is not null)
                foreach (var line in e.OldItems.OfType<LogLine>()) _filtered.Remove(line);
            else if (e.Action == NotifyCollectionChangedAction.Reset)
                _filtered.Clear();
        }
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (_scrollPending || FollowCheck.IsChecked != true || LogsPanel.Visibility != Visibility.Visible) return;
        _scrollPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _scrollPending = false;
            _logScroller ??= Ui.FindDescendant<ScrollViewer>(LogList);
            _logScroller?.ChangeView(null, _logScroller.ExtentHeight, null, disableAnimation: true);
        });
    }
}
