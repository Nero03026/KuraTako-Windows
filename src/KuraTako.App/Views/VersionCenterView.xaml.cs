using System.Collections.Specialized;
using System.ComponentModel;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace KuraTako.App.Views;

public sealed partial class VersionCenterView : UserControl
{
    private readonly AppState _state;
    private readonly MainWindow _window;
    private ScoopJob? _job;

    public VersionCenterView(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.PropertyChanged += OnStateChanged;
            _state.Binaries.CollectionChanged += OnBinariesChanged;
            AttachJob();
        };
        Unloaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStateChanged;
            _state.Binaries.CollectionChanged -= OnBinariesChanged;
            DetachJob();
        };
        Render();
        AttachJob();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.IsScanning) or nameof(AppState.ScoopRoots) or nameof(AppState.IsScoopBusy)
            or nameof(AppState.IsScoopInstalled))
            Render();
        if (e.PropertyName == nameof(AppState.ScoopJob)) AttachJob();
    }

    private void OnBinariesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Render();

    private void Render()
    {
        ScanRing.IsActive = _state.IsScanning;
        RenderScoopInfo();
        EngineList.Children.Clear();
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
            EngineList.Children.Add(BuildEngineCard(engine));
    }

    private void RenderScoopInfo()
    {
        ScoopInfo.ActionButton = null;
        if (!_state.Settings.AutoScanScoop)
        {
            ScoopInfo.Severity = InfoBarSeverity.Informational;
            ScoopInfo.Title = "Scoop 掃描已關閉";
            ScoopInfo.Message = "可在「設定」中重新開啟；用下方按鈕安裝時也會自動開啟。";
        }
        else if (_state.IsScoopInstalled || _state.ScoopRoots.Count > 0)
        {
            ScoopInfo.Severity = InfoBarSeverity.Success;
            ScoopInfo.Title = "已安裝 Scoop";
            ScoopInfo.Message = $"掃描位置：{string.Join("、", _state.ScoopRoots.DefaultIfEmpty(_state.ScoopInstallRoot))}";
        }
        else
        {
            ScoopInfo.Severity = InfoBarSeverity.Informational;
            ScoopInfo.Title = "尚未安裝 Scoop";
            ScoopInfo.Message = "Scoop 是不需要系統管理員權限的套件管理工具，安裝後即可在下方一鍵安裝各個資料庫版本。";
            var install = new Button
            {
                Content = "安裝 Scoop",
                Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                IsEnabled = !_state.IsScoopBusy,
            };
            install.Click += async (_, _) => await _window.InstallWithScoopAsync(null);
            ScoopInfo.ActionButton = install;
        }
    }

    // MARK: - Engine cards

    private Border BuildEngineCard(DatabaseEngineType engine)
    {
        var binaries = _state.Binaries.Where(b => b.Engine == engine).ToList();
        var stack = new StackPanel { Spacing = 10 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = AppBrushes.Accent(engine), VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = engine.DisplayName(), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        header.Children.Add(new TextBlock
        {
            Text = binaries.Count == 0 ? "尚未安裝" : $"{binaries.Count} 個版本",
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(header);

        foreach (var binary in binaries) stack.Children.Add(BuildBinaryRow(binary));

        var packages = ScoopCatalog.For(engine).ToList();
        // Once every package is installed there is nothing left to offer: the binaries above already list them.
        if (packages.Count > 0 && !packages.All(_state.IsScoopPackageInstalled))
        {
            var list = new StackPanel { Spacing = 4 };
            foreach (var package in packages) list.Children.Add(BuildPackageRow(package));
            stack.Children.Add(new Expander
            {
                Header = binaries.Count == 0 ? "以 Scoop 安裝" : "以 Scoop 安裝其他版本",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = binaries.Count == 0,
                Content = list,
            });
        }
        else if (packages.Count == 0 && binaries.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Scoop 目前沒有提供此引擎的 Windows 版本；如有可用的建置，請用「新增資料夾」加入。",
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return Card(stack);
    }

    private Grid BuildPackageRow(ScoopPackage package)
    {
        var row = new Grid { ColumnSpacing = 12, Padding = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var installed = _state.IsScoopPackageInstalled(package);
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = package.Label, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        if (package.Recommended) title.Children.Add(Badge("推薦"));
        if (installed) title.Children.Add(Badge("已安裝"));
        text.Children.Add(title);
        text.Children.Add(new TextBlock
        {
            Text = package.Subtitle,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
        });
        row.Children.Add(text);

        if (!installed)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var install = new Button { Content = "安裝", IsEnabled = !_state.IsScoopBusy, MinWidth = 72 };
            ToolTipService.SetToolTip(install, _state.IsScoopBusy ? "另一項安裝正在進行" : $"以 Scoop 安裝 {package.DisplayName}");
            AutomationProperties.SetName(install, $"安裝 {package.DisplayName}");
            install.Click += async (_, _) => await _window.InstallWithScoopAsync(package);
            actions.Children.Add(install);
            var copy = IconButton("\uE8C8", "複製 Scoop 安裝指令");
            copy.Click += (_, _) => Copy(package.InstallCommand, $"已複製「{package.InstallCommand}」，可貼到 PowerShell 自行執行。");
            actions.Children.Add(copy);
            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
        }
        return row;
    }

    private Grid BuildBinaryRow(InstalledBinary binary)
    {
        var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(20, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var refs = _state.ReferenceCount(binary);
        var info = new StackPanel { Spacing = 2 };
        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        title.Children.Add(new TextBlock { Text = binary.Version, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        title.Children.Add(Badge(binary.PackageName is { } pkg ? $"Scoop · {pkg}" : binary.Source.BadgeTitle()));
        if (refs > 0) title.Children.Add(Badge($"{refs} 個實例使用中"));
        info.Children.Add(title);
        info.Children.Add(new TextBlock
        {
            Text = binary.RootDirectory,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.65,
            IsTextSelectionEnabled = true,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        row.Children.Add(info);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        var create = new Button { Content = "建立實例" };
        create.Click += async (_, _) => await _window.ShowCreateInstanceDialogAsync(binary.Engine);
        actions.Children.Add(create);
        var open = IconButton("\uE838", "開啟資料夾");
        open.Click += (_, _) => Shell.OpenFolder(binary.RootDirectory);
        actions.Children.Add(open);
        if (binary.Source == BinarySource.Custom)
        {
            var remove = IconButton("\uE711", "從清單移除");
            remove.IsEnabled = refs == 0;
            ToolTipService.SetToolTip(remove, refs == 0 ? "從清單移除（不會刪除檔案）" : "仍有實例使用此版本，無法移除");
            remove.Click += async (_, _) => await _state.RemoveCustomDirectoryAsync(binary);
            actions.Children.Add(remove);
        }
        Grid.SetColumn(actions, 1);
        row.Children.Add(actions);
        return row;
    }

    // MARK: - Scoop job card

    private void AttachJob()
    {
        if (!ReferenceEquals(_job, _state.ScoopJob))
        {
            DetachJob();
            _job = _state.ScoopJob;
            if (_job is not null)
            {
                _job.PropertyChanged += OnJobChanged;
                _job.Output.CollectionChanged += OnJobOutput;
                JobLog.ItemsSource = _job.Output;
                JobLogExpander.IsExpanded = false;
            }
        }
        UpdateJobCard();
    }

    private void DetachJob()
    {
        if (_job is null) return;
        _job.PropertyChanged -= OnJobChanged;
        _job.Output.CollectionChanged -= OnJobOutput;
        _job = null;
    }

    private void OnJobChanged(object? sender, PropertyChangedEventArgs e) => UpdateJobCard();

    private void OnJobOutput(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (JobLogExpander.IsExpanded) ScrollLogToEnd();
    }

    private void OnJobLogExpanding(Expander sender, ExpanderExpandingEventArgs args) =>
        DispatcherQueue.TryEnqueue(ScrollLogToEnd);

    private void ScrollLogToEnd()
    {
        if (_job is { Output.Count: > 0 } job) JobLog.ScrollIntoView(job.Output[^1]);
    }

    private void UpdateJobCard()
    {
        var job = _job;
        JobCard.Visibility = job is null || job.IsDismissed ? Visibility.Collapsed : Visibility.Visible;
        if (job is null) return;

        JobTitle.Text = job.Title;
        JobStatus.Text = job.Status;
        // Progress lines change every moment: one trimmed line keeps the card from jumping. The outcome may wrap.
        JobStatus.MaxLines = job.IsRunning ? 1 : 3;
        JobRing.IsActive = job.IsRunning;
        JobRing.Visibility = job.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        JobProgress.Visibility = job.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        JobButton.Content = job.IsRunning ? "取消" : "關閉";
        JobIcon.Visibility = job.IsRunning ? Visibility.Collapsed : Visibility.Visible;
        (JobIcon.Glyph, var brush) = job.State switch
        {
            ScoopJobState.Succeeded => ("\uEC61", "SystemFillColorSuccessBrush"),
            ScoopJobState.Failed => ("\uEB90", "SystemFillColorCriticalBrush"),
            _ => ("\uE946", "SystemFillColorNeutralBrush"),
        };
        JobIcon.Foreground = (Brush)Application.Current.Resources[brush];
        // A failure is explained by the output: open it.
        if (job.State == ScoopJobState.Failed) JobLogExpander.IsExpanded = true;
    }

    private void OnJobButton(object sender, RoutedEventArgs e)
    {
        if (_job is not { } job) return;
        if (job.IsRunning) job.Cancel();
        else
        {
            job.Dismiss();
            UpdateJobCard();
        }
    }

    // MARK: - Helpers

    private static Border Card(UIElement child) => new()
    {
        Child = child,
        Padding = new Thickness(16),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
    };

    /// <summary>An icon-only button; the label doubles as tooltip and screen-reader name.</summary>
    private static Button IconButton(string glyph, string label)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            Style = (Style)Application.Current.Resources["IconButtonStyle"],
        };
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        return button;
    }

    private static Border Badge(string text) => new()
    {
        Padding = new Thickness(6, 1, 6, 1),
        CornerRadius = new CornerRadius(4),
        Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"] },
    };

    private void Copy(string text, string message)
    {
        Shell.CopyToClipboard(text);
        _state.Notify(message);
    }

    private async void OnRescan(object sender, RoutedEventArgs e) => await _state.RescanBinariesAsync();

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(_window.AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        if (result is null) return;

        var found = await _state.AddCustomDirectoryAsync(result.Path);
        if (found.Count == 0)
            _state.Notify($"在「{result.Path}」中找不到支援的資料庫伺服器執行檔（例如 bin\\mysqld.exe、bin\\postgres.exe、redis-server.exe）。", isError: true);
        else
            _state.Notify($"已加入：{string.Join("、", found.Select(b => $"{b.Engine.DisplayName()} {b.Version}"))}");
    }
}
