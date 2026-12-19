using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

/// <summary>
/// Picks a PHP or Node.js version to download from the official site (<see cref="RuntimeReleases"/>). The list is
/// read when the dialog opens.
/// </summary>
public static class RuntimeDownloadDialog
{
    /// <param name="folder">Where downloaded versions go (<c>bin\php</c>, <c>bin\node</c>).</param>
    /// <param name="isDownloaded">The version's folder exists already.</param>
    /// <returns>The release to download, or null when cancelled.</returns>
    public static async Task<RuntimeRelease?> ShowAsync(XamlRoot xamlRoot, RuntimeType runtime, string folder,
        Func<Task<IReadOnlyList<RuntimeRelease>>> load, Func<RuntimeRelease, bool> isDownloaded)
    {
        var caption = Ui.Resource<Style>("CaptionTextBlockStyle");
        var php = runtime == RuntimeType.Php;
        IReadOnlyList<RuntimeRelease> all = [];

        var intro = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
            Text = (php ? "從 windows.php.net 下載官方的 PHP for Windows" : "從 nodejs.org 下載官方的 Node.js") +
                   $"，確認與官方公布的 SHA-256 相符後，解壓縮到 {folder}。不需要系統管理員權限，也不會變更環境變數。" +
                   (php ? "\n\n官方的 PHP 預設沒有啟用任何擴充，KuraTako 會啟用連線資料庫與 Composer 需要的擴充（pdo_mysql、openssl 等），之後可在「PHP 擴充」變更。" : string.Empty),
        };

        var builds = new RadioButtons { MaxColumns = 2, SelectedIndex = 0, Items = { "Thread Safe（TS）", "Non Thread Safe（NTS）" } };
        AutomationProperties.SetName(builds, "建置");
        var buildNote = new TextBlock { Style = caption, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Text = "在終端機與 Composer 使用，兩種都可以；不確定就選 TS，與 Scoop 的 php 相同。" };

        var filter = new TextBox { PlaceholderText = "篩選版本，例如 22、18.17 或 >=20" };
        AutomationProperties.SetName(filter, "篩選版本");

        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 300 };
        AutomationProperties.SetName(list, "版本");
        var loading = Ui.Stack(Orientation.Horizontal, 10, children: [
            new ProgressRing { IsActive = true, Width = 18, Height = 18 },
            new TextBlock { Text = "正在讀取官方的版本清單…", VerticalAlignment = VerticalAlignment.Center },
        ]);
        var empty = new TextBlock { Text = "沒有符合的版本。", Opacity = 0.65, Visibility = Visibility.Collapsed };
        var retry = new Button { Content = "重試" };
        var error = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error, Title = "無法讀取版本清單", ActionButton = retry };
        InfoBars.CollapseWhenClosed(error);

        var content = Ui.Stack(spacing: 12, children: [intro]);
        if (php) { content.Children.Add(builds); content.Children.Add(buildNote); }
        else content.Children.Add(filter);
        foreach (var element in new UIElement[] { loading, error, empty, list }) content.Children.Add(element);

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot, Content = content, Title = $"下載 {runtime.DisplayName()}",
            PrimaryButtonText = "下載", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false,
        };

        ListViewItem Item(RuntimeRelease release, int newestMajor)
        {
            var downloaded = isDownloaded(release);
            var title = Ui.Stack(Orientation.Horizontal, 8, children: [new TextBlock { Text = release.Version, Style = Ui.Resource<Style>("BodyStrongTextBlockStyle") }]);
            if (release.Lts is { } lts) title.Children.Add(Ui.Badge($"LTS · {lts}", "SystemFillColorSuccessBackgroundBrush"));
            else if (!php && release.SemanticVersion.Major == newestMajor) title.Children.Add(Ui.Badge("Current"));
            if (downloaded) title.Children.Add(Ui.Badge("已下載"));
            var details = string.Join(" · ", new[] { release.Date is { } d ? $"{d:yyyy-MM-dd} 發布" : null, release.Size, release.FileName }.OfType<string>());
            var item = new ListViewItem
            {
                Tag = release, IsEnabled = !downloaded, Padding = new Thickness(12, 6, 12, 6),
                Content = Ui.Stack(spacing: 2, children: [title, new TextBlock { Text = details, Style = caption, Opacity = 0.65, TextTrimming = TextTrimming.CharacterEllipsis }]),
            };
            AutomationProperties.SetName(item, downloaded ? $"{release.DisplayName}（已下載）" : release.DisplayName);
            return item;
        }

        void Fill()
        {
            var text = filter.Text.Trim();
            IEnumerable<RuntimeRelease> shown =
                php ? all.Where(r => r.Build == (builds.SelectedIndex == 1 ? "NTS" : "TS"))
                // Each major version's newest, unless asked for something else: an .nvmrc may name an older one.
                : text.Length == 0 ? RuntimeReleases.NewestOfEachLine(all)
                : VersionRange.Parse(text, VersionSyntax.Npm) is { } range ? all.Where(r => range.Contains(r.SemanticVersion))
                : [];
            var newestMajor = all.Count > 0 ? all.Max(r => r.SemanticVersion.Major) : 0;
            list.Items.Clear();
            foreach (var release in shown.Take(200)) list.Items.Add(Item(release, newestMajor));
            empty.Visibility = list.Items.Count == 0 && all.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            dialog.IsPrimaryButtonEnabled = false;
        }

        async Task LoadAsync()
        {
            (loading.Visibility, error.IsOpen, retry.IsEnabled) = (Visibility.Visible, false, false);
            try
            {
                all = await load();
                Fill();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {
                error.Message = e switch
                {
                    TaskCanceledException => "連線逾時，請檢查網路後再試一次。",
                    System.Text.Json.JsonException => $"官方的版本清單格式與預期不同：{e.Message}",
                    _ => $"無法連線到官方網站：{e.Message}",
                };
                error.IsOpen = true;
            }
            finally { (loading.Visibility, retry.IsEnabled) = (Visibility.Collapsed, true); }
        }

        builds.SelectionChanged += (_, _) => Fill();
        filter.TextChanged += (_, _) => Fill();
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is ListViewItem { Tag: RuntimeRelease };
        retry.Click += async (_, _) => await LoadAsync();
        dialog.Opened += async (_, _) => await LoadAsync();

        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary && list.SelectedItem is ListViewItem { Tag: RuntimeRelease release } ? release : null;
    }
}
