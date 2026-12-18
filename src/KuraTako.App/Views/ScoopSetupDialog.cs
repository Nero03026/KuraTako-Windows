using KuraTako.Core.Binaries;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

/// <summary>
/// Asks before installing Scoop, and says exactly what that changes for the user: it is the one install that
/// touches more than KuraTako's own folders (the user PATH, and possibly the PowerShell execution policy).
/// </summary>
public static class ScoopSetupDialog
{
    public sealed record Answer(bool Install, bool DontAskAgain);

    /// <param name="package">The package the user asked for, which then installs right after Scoop.</param>
    /// <param name="atStartup">Offered at launch: adds 「不再詢問」 and a softer dismiss button.</param>
    public static async Task<Answer> ShowAsync(XamlRoot xamlRoot, string scoopRoot, ScoopPackage? package, bool atStartup)
    {
        var content = new StackPanel { Spacing = 16 };
        content.Children.Add(new TextBlock
        {
            // Broken by hand at the sentence end: CJK text otherwise wraps in the middle of a word.
            Text = package is null
                ? "Scoop 是不需要系統管理員權限的 Windows 套件管理工具。\n安裝後，就能在「版本中心」一鍵安裝各種資料庫與版本。"
                : $"{package.DisplayName} 需要透過 Scoop 安裝，請先安裝 Scoop。\nScoop 裝好後，會自動接著安裝 {package.DisplayName}。",
            TextWrapping = TextWrapping.Wrap,
        });

        var details = new StackPanel { Spacing = 8 };
        details.Children.Add(Bullet("安裝位置", scoopRoot));
        details.Children.Add(Bullet("環境變數", "將 Scoop 的 shims 資料夾加入目前使用者的 PATH"));
        details.Children.Add(Bullet("Git", "一併安裝（Scoop 更新套件清單需要）"));
        details.Children.Add(Bullet("執行原則", "若仍是預設值，改為 RemoteSigned（僅限目前使用者）"));
        details.Children.Add(Bullet("來源", "官方安裝程式 get.scoop.sh，約需 1～3 分鐘"));
        content.Children.Add(new Border
        {
            Child = details,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(6),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorSecondaryBrush"],
            BorderBrush = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
        });

        var dontAsk = atStartup ? new CheckBox { Content = "啟動時不再詢問（之後仍可在版本中心安裝）" } : null;
        if (dontAsk is not null) content.Children.Add(dontAsk);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = package is null ? "安裝 Scoop？" : "需要先安裝 Scoop",
            Content = content,
            PrimaryButtonText = package is null ? "安裝 Scoop" : "開始安裝",
            CloseButtonText = atStartup ? "稍後再說" : "取消",
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await Dialogs.ShowAsync(dialog);
        return new Answer(result == ContentDialogResult.Primary, dontAsk?.IsChecked == true);
    }

    /// <summary>A label / value row; long values wrap under themselves rather than under the label.</summary>
    private static Grid Bullet(string label, string value)
    {
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Opacity = 0.65,
        });
        var text = new TextBlock
        {
            Text = value,
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
        };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        return row;
    }
}
