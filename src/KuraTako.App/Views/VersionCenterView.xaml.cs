using System.ComponentModel;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace KuraTako.App.Views;

public sealed partial class VersionCenterView : UserControl
{
    private readonly AppState _state;
    private readonly MainWindow _window;

    public VersionCenterView(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.PropertyChanged += OnStateChanged;
            _state.Binaries.CollectionChanged += OnBinariesChanged;
        };
        Unloaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStateChanged;
            _state.Binaries.CollectionChanged -= OnBinariesChanged;
        };
        Render();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.IsScanning) or nameof(AppState.ScoopRoots)) Render();
    }

    private void OnBinariesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Render();

    private void Render()
    {
        ScanRing.IsActive = _state.IsScanning;
        if (!_state.Settings.AutoScanScoop)
        {
            ScoopInfo.Severity = InfoBarSeverity.Informational;
            ScoopInfo.Title = "Scoop 掃描已關閉";
            ScoopInfo.Message = "可在「設定」中重新開啟自動掃描 Scoop。";
            ScoopInfo.ActionButton = null;
        }
        else if (_state.ScoopRoots.Count > 0)
        {
            ScoopInfo.Severity = InfoBarSeverity.Success;
            ScoopInfo.Title = "已偵測到 Scoop";
            ScoopInfo.Message = $"掃描位置：{string.Join("、", _state.ScoopRoots)}。以 Scoop 安裝新版本後按「重新掃描」即可使用。";
            ScoopInfo.ActionButton = null;
        }
        else
        {
            ScoopInfo.Severity = InfoBarSeverity.Informational;
            ScoopInfo.Title = "未偵測到 Scoop";
            ScoopInfo.Message = "Scoop 是不需要系統管理員權限的套件管理工具，最方便取得各資料庫版本。也可以直接下載官方 ZIP 解壓縮後用「新增資料夾」加入。";
            var copy = new Button { Content = "複製 Scoop 安裝指令" };
            copy.Click += (_, _) => Copy(ScoopCatalog.InstallScoopCommand, "已複製 Scoop 安裝指令，請貼到 PowerShell 執行。");
            ScoopInfo.ActionButton = copy;
        }

        EngineList.Children.Clear();
        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
            EngineList.Children.Add(BuildEngineCard(engine));
    }

    private Border BuildEngineCard(DatabaseEngineType engine)
    {
        var binaries = _state.Binaries.Where(b => b.Engine == engine).ToList();
        var stack = new StackPanel { Spacing = 10 };

        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        header.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = AppBrushes.Accent(engine), VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = engine.DisplayName(), Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] });
        header.Children.Add(new TextBlock
        {
            Text = binaries.Count == 0 ? "未偵測到" : $"{binaries.Count} 個版本",
            Opacity = 0.65,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(header);

        foreach (var binary in binaries) stack.Children.Add(BuildBinaryRow(binary));

        var packages = ScoopCatalog.For(engine).ToList();
        if (packages.Count > 0)
        {
            var expander = new Expander
            {
                Header = "以 Scoop 安裝其他版本",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                IsExpanded = binaries.Count == 0,
            };
            var list = new StackPanel { Spacing = 6 };
            foreach (var package in packages)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = $"{package.Label}{(package.Recommended ? "（推薦）" : string.Empty)} — {package.Subtitle}" });
                text.Children.Add(new TextBlock
                {
                    Text = package.InstallCommand,
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas"),
                    Opacity = 0.7,
                    IsTextSelectionEnabled = true,
                });
                row.Children.Add(text);
                var copy = IconButton("\uE8C8", "複製安裝指令");
                copy.VerticalAlignment = VerticalAlignment.Center;
                copy.Click += (_, _) => Copy(package.InstallCommand, $"已複製「{package.InstallCommand}」，請貼到 PowerShell 執行，完成後按「重新掃描」。");
                Grid.SetColumn(copy, 1);
                row.Children.Add(copy);
                list.Children.Add(row);
            }
            expander.Content = list;
            stack.Children.Add(expander);
        }
        else if (binaries.Count == 0)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "Scoop 尚未提供此引擎的 Windows 版本；如有可用的建置，請用「新增資料夾」加入。",
                Opacity = 0.65,
                TextWrapping = TextWrapping.Wrap,
            });
        }

        return new Border
        {
            Child = stack,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
        };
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

    /// <summary>An icon-only button; the label doubles as tooltip and screen-reader name.</summary>
    private static Button IconButton(string glyph, string label)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 } };
        ToolTipService.SetToolTip(button, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        return button;
    }

    private static Border Badge(string text) => new()
    {
        Padding = new Thickness(6, 1, 6, 1),
        CornerRadius = new CornerRadius(4),
        Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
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
