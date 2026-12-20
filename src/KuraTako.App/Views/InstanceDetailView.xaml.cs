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
    private readonly AppState _state; private readonly MainWindow _window;
    private readonly ObservableCollection<LogLine> _filtered = [];
    private ScrollViewer? _logScroller; private bool _suppressToggles, _scrollPending;
    private (DatabaseClient Client, string? Path)? _client;

    public InstanceDetailView(AppState state, MainWindow window, InstanceViewModel viewModel)
    {
        (_state, _window, ViewModel) = (state, window, viewModel);
        InitializeComponent();
        InfoBars.CollapseWhenClosed(CliMissingInfo);
        _suppressToggles = true; (AutoStartSwitch.IsOn, LockConfigSwitch.IsOn) = (viewModel.AutoStart, viewModel.LockCustomConfig); _suppressToggles = false;
        UpdateCliSection(); _ = UpdateClientSectionAsync();
        var layout = state.Paths.InstanceLayout(viewModel.Id);
        (ServerPathText.Text, DataPathText.Text, ConfigPathText.Text, LogList.ItemsSource) = (viewModel.Instance.ServerBinaryPath, layout.DataDirectory, layout.ConfigFile(viewModel.Engine), viewModel.Logs);
        Loaded += (_, _) => { ViewModel.Logs.CollectionChanged += OnLogsChanged; ViewModel.PropertyChanged += OnVmChanged; _state.PropertyChanged += OnStateChanged; };
        Unloaded += (_, _) => { ViewModel.Logs.CollectionChanged -= OnLogsChanged; ViewModel.PropertyChanged -= OnVmChanged; _state.PropertyChanged -= OnStateChanged; };
    }

    public InstanceViewModel ViewModel { get; }
    private void OnVmChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(InstanceViewModel.HasCli)) UpdateCliSection(); }
    private void OnStateChanged(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(AppState.IsJobRunning)) UpdateCliSection(); }

    private void UpdateCliSection()
    {
        CliSection.Visibility = ViewModel.HasCli ? Visibility.Visible : Visibility.Collapsed;
        var missing = !ViewModel.HasCli && ViewModel.Engine == DatabaseEngineType.MongoDb;
        CliMissingInfo.IsOpen = missing;
        if (!missing) return;
        var mongosh = ScoopCatalog.All.First(p => p.Name == "mongosh");
        (CliMissingInfo.Title, CliMissingInfo.Message) = ("找不到 mongosh", "MongoDB 伺服器沒有附命令列工具，需另外安裝 mongosh 才能開啟 CLI。");
        CliMissingInfo.ActionButton = Ui.Button(_state.IsJobRunning ? "安裝進行中…" : "以 Scoop 安裝", async (_, _) => await _window.InstallWithScoopAsync(mongosh), enabled: !_state.IsJobRunning);
    }

    private async void OnStart(object s, RoutedEventArgs e) => await _state.StartAsync(ViewModel);
    private async void OnStop(object s, RoutedEventArgs e) => await _state.StopAsync(ViewModel);
    private async void OnRestart(object s, RoutedEventArgs e) => await _state.RestartAsync(ViewModel);
    private async void OnTestConnection(object s, RoutedEventArgs e) => await _state.TestConnectionAsync(ViewModel);
    private void OnCopyUrl(object s, RoutedEventArgs e) { Shell.CopyToClipboard(ViewModel.ConnectionUrl); _state.Notify("已複製連線網址。"); }
    private void OnCopyCli(object s, RoutedEventArgs e) { if (ViewModel.CliCommand is { } c) { Shell.CopyToClipboard(c); _state.Notify("已複製 CLI 指令。"); } }
    private void OnOpenFolder(object s, RoutedEventArgs e) => Shell.OpenFolder(_state.Paths.InstanceLayout(ViewModel.Id).RootDirectory);
    private void OnOpenCli(object s, RoutedEventArgs e) { if (ViewModel.CliCommand is { } cmd) try { Shell.OpenPowerShell(cmd, $"KuraTako · {ViewModel.Name}"); } catch (InvalidOperationException ex) { _state.Notify(ex.Message, true); } }
    private void OnEditConfig(object s, RoutedEventArgs e) => OpenExisting(_state.Paths.InstanceLayout(ViewModel.Id).ConfigFile(ViewModel.Engine), "設定檔尚未產生，請先啟動一次實例。");
    private void OnOpenLogFile(object s, RoutedEventArgs e) => OpenExisting(_state.Paths.InstanceLayout(ViewModel.Id).ServiceLogFile, "目前還沒有日誌檔。");
    private void OpenExisting(string path, string missing) { if (File.Exists(path)) Shell.OpenTextFile(path); else _state.Notify(missing, true); }
    private async void OnDelete(object s, RoutedEventArgs e) { if (await Ui.ConfirmAsync(XamlRoot, $"刪除「{ViewModel.Name}」？", "會停止服務並永久刪除此實例的資料、設定與日誌。此動作無法復原。", "刪除")) await _state.DeleteInstanceAsync(ViewModel); }
    private void OnAutoStartToggled(object s, RoutedEventArgs e) { if (!_suppressToggles && AutoStartSwitch.IsOn != ViewModel.AutoStart) _state.UpdateOptions(ViewModel, o => o with { AutoStart = AutoStartSwitch.IsOn }); }
    private void OnLockConfigToggled(object s, RoutedEventArgs e) { if (!_suppressToggles && LockConfigSwitch.IsOn != ViewModel.LockCustomConfig) _state.UpdateOptions(ViewModel, o => o with { LockCustomConfig = LockConfigSwitch.IsOn }); }
    private void OnTabChanged(SelectorBar s, SelectorBarSelectionChangedEventArgs a) { var logs = s.SelectedItem == LogsTab; (OverviewPanel.Visibility, LogsPanel.Visibility) = (logs ? Visibility.Collapsed : Visibility.Visible, logs ? Visibility.Visible : Visibility.Collapsed); if (logs) ScrollToEnd(); }
    private void OnClearLogs(object s, RoutedEventArgs e) { _state.ClearLogs(ViewModel); _filtered.Clear(); }

    private async Task UpdateClientSectionAsync()
    {
        var supported = DatabaseClients.For(ViewModel.Engine).ToList();
        ClientSection.Visibility = supported.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (supported.Count == 0) return;
        var clients = await Task.WhenAll(supported.Select(async c => (Client: c, Path: await _state.FindDatabaseClientAsync(c))));
        var found = clients.Where(c => c.Path is not null).ToList();
        var pref = found.FindIndex(c => c.Client.Id.Equals(_state.Settings.PreferredDbClient, StringComparison.OrdinalIgnoreCase));
        _client = pref >= 0 ? found[pref] : found.Count > 0 ? found[0] : null;
        OpenClientText.Text = _client is { } primary ? $"以 {primary.Client.Name} 開啟" : "以資料庫工具開啟";
        AutomationProperties.SetName(OpenClientButton, OpenClientText.Text);
        ClientHint.Text = found.Count > 0 ? string.Empty : $"找不到 {string.Join(" 或 ", clients.Select(c => c.Client.Name))}。安裝後即可使用；裝在其他位置時，請從按鈕右側的選單指定。";
        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        foreach (var (c, p) in clients)
        {
            var item = new MenuFlyoutItem { Text = p is null ? $"{c.Name}：找不到，指定位置…" : $"以 {c.Name} 開啟", Icon = p is not null && _client?.Client == c ? new FontIcon { Glyph = "\uE73E" } : null };
            item.Click += async (_, _) => { if (p is not null) _state.OpenInDatabaseClient(ViewModel, c, p); else if (await PickClientAsync(c) is { } picked) _state.OpenInDatabaseClient(ViewModel, c, picked); await UpdateClientSectionAsync(); };
            menu.Items.Add(item);
        }
        var loc = new MenuFlyoutSubItem { Text = "指定程式位置", Icon = new FontIcon { Glyph = "\uE838" } };
        foreach (var (c, p) in clients) { var i = new MenuFlyoutItem { Text = p is null ? $"{c.Name}…" : $"{c.Name}（{p}）…" }; i.Click += async (_, _) => { if (await PickClientAsync(c) is not null) await UpdateClientSectionAsync(); }; loc.Items.Add(i); }
        menu.Items.Add(new MenuFlyoutSeparator()); menu.Items.Add(loc); OpenClientButton.Flyout = menu;
    }

    private async Task<string?> PickClientAsync(DatabaseClient c)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FileOpenPicker(_window.AppWindow.Id) { FileTypeFilter = { ".exe" } };
        if (await picker.PickSingleFileAsync() is not { } res) return null;
        _state.SetDatabaseClientPath(c, res.Path); return res.Path;
    }

    private void OnOpenClient(SplitButton s, SplitButtonClickEventArgs a) { if (_client is { Path: { } p } c) _state.OpenInDatabaseClient(ViewModel, c.Client, p); else OpenClientButton.Flyout?.ShowAt(OpenClientButton); _ = UpdateClientSectionAsync(); }

    private void OnFilterChanged(object s, TextChangedEventArgs e)
    {
        var f = FilterBox.Text.Trim();
        if (f.Length == 0) LogList.ItemsSource = ViewModel.Logs;
        else { _filtered.Clear(); foreach (var l in ViewModel.Logs.Where(l => l.Text.Contains(f, StringComparison.OrdinalIgnoreCase))) _filtered.Add(l); LogList.ItemsSource = _filtered; }
        ScrollToEnd();
    }

    private void OnLogsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        var f = FilterBox.Text.Trim();
        if (f.Length > 0)
        {
            if (e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null) { foreach (var l in e.NewItems.OfType<LogLine>().Where(l => l.Text.Contains(f, StringComparison.OrdinalIgnoreCase))) _filtered.Add(l); while (_filtered.Count > InstanceProcessManager.MaxBufferedLines) _filtered.RemoveAt(0); }
            else if (e.Action == NotifyCollectionChangedAction.Remove && e.OldItems is not null) foreach (var l in e.OldItems.OfType<LogLine>()) _filtered.Remove(l);
            else if (e.Action == NotifyCollectionChangedAction.Reset) _filtered.Clear();
        }
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
    }

    private void ScrollToEnd()
    {
        if (_scrollPending || FollowCheck.IsChecked != true || LogsPanel.Visibility != Visibility.Visible) return;
        _scrollPending = true;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { _scrollPending = false; _logScroller ??= Ui.FindDescendant<ScrollViewer>(LogList); _logScroller?.ChangeView(null, _logScroller.ExtentHeight, null, disableAnimation: true); });
    }
}
