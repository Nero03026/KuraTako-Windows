using System.Collections.ObjectModel;
using System.Collections.Specialized;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

public sealed partial class InstanceDetailView : UserControl
{
    private readonly AppState _state;
    private readonly ObservableCollection<string> _filtered = [];
    private bool _suppressToggles;

    public InstanceDetailView(AppState state, InstanceViewModel viewModel)
    {
        _state = state;
        ViewModel = viewModel;
        InitializeComponent();

        _suppressToggles = true;
        AutoStartSwitch.IsOn = viewModel.AutoStart;
        LockConfigSwitch.IsOn = viewModel.LockCustomConfig;
        _suppressToggles = false;
        CliSection.Visibility = viewModel.HasCli ? Visibility.Visible : Visibility.Collapsed;
        if (!viewModel.HasCli && viewModel.Engine == DatabaseEngineType.MongoDb)
        {
            // The MongoDB server ZIP has no shell; point to the separate mongosh package.
            var install = ScoopCatalog.All.First(p => p.Name == "mongosh").InstallCommand;
            CliMissingHint.Text = $"找不到 mongosh，無法開啟 CLI。請用 Scoop 安裝（{install}）或安裝官方 MSI，之後重新選取此實例。";
            CliMissingHint.Visibility = Visibility.Visible;
        }
        var layout = state.Paths.InstanceLayout(viewModel.Id);
        PathsText.Text = $"伺服器：{viewModel.Instance.ServerBinaryPath}\n資料目錄：{layout.DataDirectory}\n設定檔：{layout.ConfigFile(viewModel.Engine)}";
        LogList.ItemsSource = viewModel.Logs;

        Loaded += (_, _) => ViewModel.Logs.CollectionChanged += OnLogsChanged;
        Unloaded += (_, _) => ViewModel.Logs.CollectionChanged -= OnLogsChanged;
    }

    public InstanceViewModel ViewModel { get; }

    private async void OnStart(object sender, RoutedEventArgs e) => await _state.StartAsync(ViewModel);

    private async void OnStop(object sender, RoutedEventArgs e) => await _state.StopAsync(ViewModel);

    private async void OnRestart(object sender, RoutedEventArgs e) => await _state.RestartAsync(ViewModel);

    private async void OnTestConnection(object sender, RoutedEventArgs e) => await _state.TestConnectionAsync(ViewModel);

    private void OnCopyUrl(object sender, RoutedEventArgs e)
    {
        Shell.CopyToClipboard(ViewModel.ConnectionUrl);
        _state.Notify("已複製連線網址。");
    }

    private void OnCopyCli(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CliCommand is not { } command) return;
        Shell.CopyToClipboard(command);
        _state.Notify("已複製 CLI 指令。");
    }

    private void OnOpenCli(object sender, RoutedEventArgs e)
    {
        if (ViewModel.CliCommand is not { } command) return;
        try
        {
            Shell.OpenPowerShell(command, $"KuraTako · {ViewModel.Name}", _state.Settings.PreferredTerminal);
        }
        catch (InvalidOperationException ex)
        {
            _state.Notify(ex.Message, isError: true);
        }
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e) =>
        Shell.OpenFolder(_state.Paths.InstanceLayout(ViewModel.Id).RootDirectory);

    private void OnEditConfig(object sender, RoutedEventArgs e)
    {
        var config = _state.Paths.InstanceLayout(ViewModel.Id).ConfigFile(ViewModel.Engine);
        if (File.Exists(config)) Shell.OpenTextFile(config);
        else _state.Notify("設定檔尚未產生，請先啟動一次實例。", isError: true);
    }

    private void OnOpenLogFile(object sender, RoutedEventArgs e)
    {
        var log = _state.Paths.InstanceLayout(ViewModel.Id).ServiceLogFile;
        if (File.Exists(log)) Shell.OpenTextFile(log);
        else _state.Notify("目前還沒有日誌檔。", isError: true);
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"刪除「{ViewModel.Name}」？",
            Content = "會停止服務並永久刪除此實例的資料、設定與日誌。此動作無法復原。",
            PrimaryButtonText = "刪除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await Dialogs.ShowAsync(dialog) != ContentDialogResult.Primary) return;
        await _state.DeleteInstanceAsync(ViewModel);
    }

    private void OnAutoStartToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggles) return;
        var on = AutoStartSwitch.IsOn;
        _state.UpdateOptions(ViewModel, o => o with { AutoStart = on });
    }

    private void OnLockConfigToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggles) return;
        var on = LockConfigSwitch.IsOn;
        _state.UpdateOptions(ViewModel, o => o with { LockCustomConfig = on });
    }

    private void OnTabChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        var showLogs = sender.SelectedItem == LogsTab;
        OverviewPanel.Visibility = showLogs ? Visibility.Collapsed : Visibility.Visible;
        LogsPanel.Visibility = showLogs ? Visibility.Visible : Visibility.Collapsed;
        if (showLogs) ScrollToEnd();
    }

    private void OnClearLogs(object sender, RoutedEventArgs e)
    {
        _state.ClearLogs(ViewModel);
        _filtered.Clear();
    }

    private void OnFilterChanged(object sender, TextChangedEventArgs e)
    {
        var filter = FilterBox.Text.Trim();
        if (filter.Length == 0)
        {
            LogList.ItemsSource = ViewModel.Logs;
        }
        else
        {
            _filtered.Clear();
            foreach (var line in ViewModel.Logs.Where(l => l.Contains(filter, StringComparison.OrdinalIgnoreCase))) _filtered.Add(line);
            LogList.ItemsSource = _filtered;
        }
        ScrollToEnd();
    }

    private void OnLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var filter = FilterBox.Text.Trim();
        if (filter.Length > 0 && e.Action == NotifyCollectionChangedAction.Add && e.NewItems is not null)
        {
            foreach (var line in e.NewItems.OfType<string>().Where(l => l.Contains(filter, StringComparison.OrdinalIgnoreCase)))
                _filtered.Add(line);
        }
        if (e.Action == NotifyCollectionChangedAction.Add) ScrollToEnd();
    }

    /// <summary>
    /// Scrolls the log to the bottom after layout. Not ScrollIntoView: log lines are strings, and a repeated
    /// line would scroll to its first occurrence.
    /// </summary>
    private void ScrollToEnd()
    {
        if (FollowCheck.IsChecked != true || LogsPanel.Visibility != Visibility.Visible) return;
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            _logScroller ??= FindDescendant<ScrollViewer>(LogList);
            _logScroller?.ChangeView(null, _logScroller.ExtentHeight, null, disableAnimation: true);
        });
    }

    private ScrollViewer? _logScroller;

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
