using System.Collections.ObjectModel;
using System.Collections.Specialized;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using Microsoft.UI.Xaml;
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
        try { Shell.OpenPowerShell(command, $"KuraTako · {ViewModel.Name}", _state.Settings.PreferredTerminal); }
        catch (InvalidOperationException ex) { _state.Notify(ex.Message, isError: true); }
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
