using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KuraTako.App.Views;

/// <summary>Serializes WinUI ContentDialogs (only one may be open per thread).</summary>
public static class Dialogs
{
    private static bool s_open;

    public static async Task<ContentDialogResult?> ShowAsync(ContentDialog dialog)
    {
        if (s_open) return null;
        s_open = true;
        try { return await dialog.ShowAsync(); }
        finally { s_open = false; }
    }
}

internal static class InfoBars
{
    public static void CollapseWhenClosed(params InfoBar[] bars)
    {
        foreach (var bar in bars)
        {
            Sync(bar);
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (d, _) => Sync((InfoBar)d));
        }
    }

    private static void Sync(InfoBar bar) => bar.Visibility = bar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
}

internal static class Ui
{
    public static T Resource<T>(string key) => (T)Application.Current.Resources[key];

    public static StackPanel Stack(Orientation orientation = Orientation.Vertical, double spacing = 0, VerticalAlignment valign = VerticalAlignment.Stretch, params UIElement[] children)
    {
        var panel = new StackPanel { Orientation = orientation, Spacing = spacing, VerticalAlignment = valign };
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }

    public static Grid TwoCol(UIElement left, FrameworkElement? right, GridLength leftWidth, GridLength rightWidth, double spacing = 12, Thickness padding = default)
    {
        var grid = new Grid { ColumnSpacing = spacing, Padding = padding };
        grid.ColumnDefinitions.Add(new() { Width = leftWidth });
        grid.ColumnDefinitions.Add(new() { Width = rightWidth });
        grid.Children.Add(left);
        if (right is not null) { Grid.SetColumn(right, 1); grid.Children.Add(right); }
        return grid;
    }

    public static Border Card(UIElement child, string bgKey = "CardBackgroundFillColorDefaultBrush", Thickness? padding = null, double radius = 8) => new()
    {
        Child = child, Padding = padding ?? new Thickness(16), CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
        Background = Resource<Brush>(bgKey), BorderBrush = Resource<Brush>("CardStrokeColorDefaultBrush"),
    };

    public static Border Badge(string text, string bgKey = "SubtleFillColorSecondaryBrush") => new()
    {
        Padding = new Thickness(6, 1, 6, 1), CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center,
        Background = Resource<Brush>(bgKey),
        Child = new TextBlock { Text = text, Style = Resource<Style>("CaptionTextBlockStyle") },
    };

    /// <summary>A label and its explanation side by side, as in the dialogs that list what will change.</summary>
    public static Grid Bullet(string label, string value)
    {
        var caption = Resource<Style>("CaptionTextBlockStyle");
        return TwoCol(
            new TextBlock { Text = label, Style = caption, Opacity = 0.65, TextWrapping = TextWrapping.Wrap },
            new TextBlock { Text = value, Style = caption, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            new GridLength(112), new GridLength(1, GridUnitType.Star));
    }

    public static Button IconButton(string glyph, string label, RoutedEventHandler? onClick = null)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = Resource<Style>("IconButtonStyle") };
        ToolTipService.SetToolTip(button, label);
        AutomationProperties.SetName(button, label);
        if (onClick is not null) button.Click += onClick;
        return button;
    }

    public static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}

/// <summary>
/// Before Scoop installs PHP or Node.js: unlike the database packages, their manifests change the user's
/// environment (shims, PATH, PHP_INI_SCAN_DIR), which the person should know about first.
/// </summary>
public static class RuntimeInstallDialog
{
    /// <param name="hasDefault">KuraTako manages a default version of <paramref name="runtime"/>, which it puts back afterwards.</param>
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, ScoopPackage package, RuntimeType runtime, bool hasDefault)
    {
        Grid Bullet(string label, string value) => Ui.Bullet(label, value);

        var details = runtime == RuntimeType.Php
            ? Ui.Stack(spacing: 8, children: [
                Bullet("php 指令", "加入 Scoop 的 shims：新開的終端機輸入 php，會用到最後以 Scoop 安裝的 PHP。系統 PATH 中的 PHP（例如 Laragon 加入的）仍然優先。"),
                Bullet("PHP_INI_SCAN_DIR", "設為這個版本的設定資料夾。其他 PHP（例如 Laragon 的）也會讀到其中的 php.ini。"),
            ])
            : Ui.Stack(spacing: 8, children: [
                Bullet("PATH", "把這個版本加到目前使用者 PATH 的最前面：新開的終端機輸入 node，會用到它。系統 PATH 中的 Node.js（例如官方安裝程式裝的）仍然優先。"),
            ]);

        var content = Ui.Stack(spacing: 16, children: [
            new TextBlock { Text = $"Scoop 安裝 {runtime.DisplayName()} 時，會變更目前使用者的環境設定：", TextWrapping = TextWrapping.Wrap },
            Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new Thickness(14, 12, 14, 12), radius: 6),
            new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
                Text = hasDefault
                    ? $"你已在 KuraTako 設定預設的 {runtime.DisplayName()}：安裝完成後，KuraTako 會恢復這些設定，新開的終端機仍使用你選的預設版本。"
                    : "從 KuraTako「開啟終端機」時，一律使用你選的版本，不受這些設定影響。",
            },
        ]);

        var result = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = xamlRoot, Content = content, Title = $"安裝 {package.DisplayName}？",
            PrimaryButtonText = "安裝", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
        });
        return result == ContentDialogResult.Primary;
    }
}

/// <summary>
/// Before the first default PHP or Node.js version: KuraTako's folder goes on the user PATH once, after which
/// switching versions only re-points it.
/// </summary>
public static class RuntimeDefaultDialog
{
    public static async Task<bool> ShowAsync(XamlRoot xamlRoot, InstalledRuntime runtime, IReadOnlyList<string> pathEntries)
    {
        var type = runtime.Runtime;
        var details = Ui.Stack(spacing: 8, children: [
            Ui.Bullet("PATH", $"把 KuraTako 的資料夾加到最前面：\n{string.Join("\n", pathEntries)}\n" +
                (type == RuntimeType.Node ? "這個資料夾指向你選的版本；其中的 bin 放 Scoop 版 Node.js 的 npm 全域套件指令。" : "這個資料夾指向你選的版本。")),
        ]);
        if (type == RuntimeType.Php)
            details.Children.Add(Ui.Bullet("PHP_INI_SCAN_DIR", "設為這個資料夾的 cli 設定資料夾：Scoop 的 PHP 把 php.ini 放在那裡，其他 PHP 讀自己資料夾中的 php.ini。"));

        var content = Ui.Stack(spacing: 16, children: [
            new TextBlock { Text = "第一次設定預設版本時，KuraTako 會變更目前使用者的環境變數，之後切換版本都不用再改：", TextWrapping = TextWrapping.Wrap },
            Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new Thickness(14, 12, 14, 12), radius: 6),
            new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
                Text = "現在已開啟的終端機與程式（例如 VS Code）要重新開啟一次，才會讀到新的 PATH；之後切換版本，已開啟的終端機也會立即生效。" +
                       $"系統 PATH 中的 {type.DisplayName()} 仍然優先，KuraTako 會在版本中心列出來。",
            },
        ]);

        var result = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = xamlRoot, Content = content, Title = $"把 {runtime.DisplayName} 設為預設？",
            PrimaryButtonText = "設為預設", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary,
        });
        return result == ContentDialogResult.Primary;
    }
}

public static class ScoopSetupDialog
{
    public sealed record Answer(bool Install, bool DontAskAgain);

    public static async Task<Answer> ShowAsync(XamlRoot xamlRoot, string scoopRoot, ScoopPackage? package, bool atStartup)
    {
        var caption = Ui.Resource<Style>("CaptionTextBlockStyle");
        Grid Bullet(string label, string value) => Ui.TwoCol(
            new TextBlock { Text = label, Style = caption, Opacity = 0.65 },
            new TextBlock { Text = value, Style = caption, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            new GridLength(64), new GridLength(1, GridUnitType.Star));

        var details = Ui.Stack(spacing: 8, children: [
            Bullet("安裝位置", scoopRoot),
            Bullet("環境變數", "將 Scoop 的 shims 資料夾加入目前使用者的 PATH"),
            Bullet("Git", "一併安裝（Scoop 更新套件清單需要）"),
            Bullet("執行原則", "若仍是預設值，改為 RemoteSigned（僅限目前使用者）"),
            Bullet("來源", "官方安裝程式 get.scoop.sh，約需 1～3 分鐘"),
        ]);

        var content = Ui.Stack(spacing: 16, children: [
            new TextBlock
            {
                Text = package is null
                    ? "Scoop 是不需要系統管理員權限的 Windows 套件管理工具。\n安裝後，就能在「版本中心」一鍵安裝各種資料庫與版本。"
                    : $"{package.DisplayName} 需要透過 Scoop 安裝，請先安裝 Scoop。\nScoop 裝好後，會自動接著安裝 {package.DisplayName}。",
                TextWrapping = TextWrapping.Wrap,
            },
            Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new Thickness(14, 12, 14, 12), radius: 6),
        ]);

        var dontAsk = atStartup ? new CheckBox { Content = "啟動時不再詢問（之後仍可在版本中心安裝）" } : null;
        if (dontAsk is not null) content.Children.Add(dontAsk);

        var result = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = xamlRoot, Content = content, DefaultButton = ContentDialogButton.Primary,
            Title = package is null ? "安裝 Scoop？" : "需要先安裝 Scoop",
            PrimaryButtonText = package is null ? "安裝 Scoop" : "開始安裝",
            CloseButtonText = atStartup ? "稍後再說" : "取消",
        });
        return new Answer(result == ContentDialogResult.Primary, dontAsk?.IsChecked == true);
    }
}
