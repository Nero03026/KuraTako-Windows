using System.Collections.Specialized;
using System.ComponentModel;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using KuraTako.Core.Runtimes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace KuraTako.App.Views;

public static class Dialogs { private static bool s_open; public static async Task<ContentDialogResult?> ShowAsync(ContentDialog d) { if (s_open) return null; s_open = true; try { return await d.ShowAsync(); } finally { s_open = false; } } }
internal static class InfoBars { public static void CollapseWhenClosed(params InfoBar[] bars) { foreach (var b in bars) { Sync(b); b.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (d, _) => Sync((InfoBar)d)); } } private static void Sync(InfoBar b) => b.Visibility = b.IsOpen ? Visibility.Visible : Visibility.Collapsed; }

internal static class Ui
{
    public static T Resource<T>(string key) => (T)Application.Current.Resources[key];
    public static StackPanel Stack(Orientation o = Orientation.Vertical, double spacing = 0, VerticalAlignment valign = VerticalAlignment.Stretch, params UIElement[] children) { var p = new StackPanel { Orientation = o, Spacing = spacing, VerticalAlignment = valign }; foreach (var c in children) p.Children.Add(c); return p; }
    public static Grid TwoCol(UIElement left, FrameworkElement? right, GridLength lw, GridLength rw, double spacing = 12, Thickness padding = default) { var g = new Grid { ColumnSpacing = spacing, Padding = padding }; g.ColumnDefinitions.Add(new() { Width = lw }); g.ColumnDefinitions.Add(new() { Width = rw }); g.Children.Add(left); if (right is not null) { Grid.SetColumn(right, 1); g.Children.Add(right); } return g; }
    public static Border Card(UIElement child, string bgKey = "CardBackgroundFillColorDefaultBrush", Thickness? padding = null, double radius = 8) => new() { Child = child, Padding = padding ?? new Thickness(16), CornerRadius = new(radius), BorderThickness = new(1), Background = Resource<Brush>(bgKey), BorderBrush = Resource<Brush>("CardStrokeColorDefaultBrush") };
    public static Border Badge(string text, string bgKey = "SubtleFillColorSecondaryBrush") => new() { Padding = new(6, 1, 6, 1), CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center, Background = Resource<Brush>(bgKey), Child = new TextBlock { Text = text, Style = Resource<Style>("CaptionTextBlockStyle") } };
    public static TextBlock Text(string text, double opacity = 1, bool caption = false, bool selectable = false, bool trim = false) { var tb = new TextBlock { Text = text, Opacity = opacity, IsTextSelectionEnabled = selectable, TextWrapping = trim ? TextWrapping.NoWrap : TextWrapping.Wrap }; if (caption) tb.Style = Resource<Style>("CaptionTextBlockStyle"); if (trim) tb.TextTrimming = TextTrimming.CharacterEllipsis; return tb; }
    public static TextBlock Strong(string text) => new() { Text = text, Style = Resource<Style>("BodyStrongTextBlockStyle") };
    public static InfoBar Info(InfoBarSeverity sev, string title, string msg, ButtonBase? act = null) => new() { IsOpen = true, IsClosable = false, Severity = sev, Title = title, Message = msg, ActionButton = act };
    public static Grid Bullet(string label, string val, double lw = 112) => TwoCol(Text(label, 0.65, caption: true), Text(val, caption: true, selectable: true), new(lw), new(1, GridUnitType.Star));
    public static ScrollViewer Scrolling(UIElement content) => new() { Content = content, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public static Task AlertAsync(XamlRoot root, string title, string msg) => Dialogs.ShowAsync(new() { XamlRoot = root, Title = title, CloseButtonText = "確定", DefaultButton = ContentDialogButton.Close, Content = Text(msg) });
    public static async Task<bool> ConfirmAsync(XamlRoot root, string title, object content, string primary, string close = "取消", bool primaryDefault = false) => await Dialogs.ShowAsync(new() { XamlRoot = root, Title = title, Content = content, PrimaryButtonText = primary, CloseButtonText = close, DefaultButton = primaryDefault ? ContentDialogButton.Primary : ContentDialogButton.Close }) == ContentDialogResult.Primary;
    public static Button Button(string content, RoutedEventHandler onClick, string? tip = null, string? a11y = null, bool enabled = true, bool accent = false) { var b = new Button { Content = content, IsEnabled = enabled }; if (accent) b.Style = Resource<Style>("AccentButtonStyle"); if (tip is not null) ToolTipService.SetToolTip(b, tip); if (a11y is not null) AutomationProperties.SetName(b, a11y); b.Click += onClick; return b; }
    public static Button IconButton(string glyph, string label, RoutedEventHandler? onClick = null) { var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Style = Resource<Style>("IconButtonStyle") }; ToolTipService.SetToolTip(b, label); AutomationProperties.SetName(b, label); if (onClick is not null) b.Click += onClick; return b; }
    public static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject { for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) { var c = VisualTreeHelper.GetChild(root, i); if (c is T m) return m; if (FindDescendant<T>(c) is { } n) return n; } return null; }
}

public static class RuntimeInstallDialog
{
    public static Task<bool> ShowAsync(XamlRoot root, ScoopPackage pkg, RuntimeType rt, bool hasDef)
    {
        var details = rt == RuntimeType.Php
            ? Ui.Stack(spacing: 8, children: [Ui.Bullet("php 指令", "加入 Scoop 的 shims：新開的終端機輸入 php，會用到最後以 Scoop 安裝的 PHP。系統 PATH 中的 PHP（例如 Laragon 加入的）仍然優先。"), Ui.Bullet("PHP_INI_SCAN_DIR", "設為這個版本的設定資料夾。其他 PHP（例如 Laragon 的）也會讀到其中的 php.ini。")])
            : Ui.Stack(spacing: 8, children: [Ui.Bullet("PATH", "把這個版本加到目前使用者 PATH 的最前面：新開的終端機輸入 node，會用到它。系統 PATH 中的 Node.js（例如官方安裝程式裝的）仍然優先。")]);
        var note = hasDef ? $"你已在 KuraTako 設定預設的 {rt.DisplayName()}：安裝完成後，KuraTako 會恢復這些設定，新開的終端機仍使用你選的預設版本。" : "從 KuraTako「開啟終端機」時，一律使用你選的版本，不受這些設定影響。";
        return Ui.ConfirmAsync(root, $"安裝 {pkg.DisplayName}？", Ui.Stack(spacing: 16, children: [Ui.Text($"Scoop 安裝 {rt.DisplayName()} 時，會變更目前使用者的環境設定："), Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new(14, 12, 14, 12), 6), Ui.Text(note, 0.75)]), "安裝", primaryDefault: true);
    }
}

public static class RuntimeDefaultDialog
{
    public static string Commands(RuntimeType rt) => rt == RuntimeType.Php ? "php" : "node、npm 與 npx";
    public static string ProjectFiles(RuntimeType rt) => rt == RuntimeType.Php ? ".php-version 或 composer.json 的 require.php" : ".nvmrc、.node-version 或 package.json 的 engines.node";
    public static Task<bool> ShowAsync(XamlRoot root, InstalledRuntime rt, IReadOnlyList<string> pathEntries)
    {
        var t = rt.Runtime;
        var details = Ui.Stack(spacing: 8, children: [Ui.Bullet("PATH", $"把 KuraTako 的資料夾加到最前面：\n{string.Join("\n", pathEntries)}\n" + (t == RuntimeType.Node ? "shims 依專案選擇版本，current 指向你選的預設版本，其中的 bin 放 Scoop 版 Node.js 的 npm 全域套件指令。" : "shims 依專案選擇版本，current 指向你選的預設版本。"))]);
        if (t == RuntimeType.Php) details.Children.Add(Ui.Bullet("PHP_INI_SCAN_DIR", "設為這個資料夾的 cli 設定資料夾：Scoop 的 PHP 把 php.ini 放在那裡，KuraTako 啟用的擴充也寫在那裡；其他 PHP 另外讀自己資料夾中的 php.ini。"));
        details.Children.Add(Ui.Bullet("依專案自動切換", $"執行 {Commands(t)} 時，從目前的資料夾往上找 {ProjectFiles(t)}，使用符合的版本；都沒有時使用預設版本。指定的版本沒有安裝時會顯示錯誤，不會自動下載。"));
        return Ui.ConfirmAsync(root, $"把 {rt.DisplayName} 設為預設？", Ui.Stack(spacing: 16, children: [Ui.Text("第一次設定預設版本時，KuraTako 會變更目前使用者的環境變數，之後切換版本都不用再改："), Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new(14, 12, 14, 12), 6), Ui.Text($"現在已開啟的終端機與程式（例如 VS Code）要重新開啟一次，才會讀到新的 PATH；之後切換版本，已開啟的終端機也會立即生效。系統 PATH 中的 {t.DisplayName()} 仍然優先，KuraTako 會在版本中心列出來。", 0.75)]), "設為預設", primaryDefault: true);
    }
}

public static class PhpExtensionsDialog
{
    public static async Task<IReadOnlySet<string>?> ShowAsync(XamlRoot root, InstalledRuntime php, PhpExtensionSettings settings)
    {
        List<(CheckBox Box, PhpExtensionState State)> boxes = [];
        Grid Group(PhpExtensionGroup g)
        {
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 }; grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
            var states = settings.Extensions.Where(s => s.Extension.Group == g).ToList();
            for (var i = 0; i < states.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
                var s = states[i]; var text = Ui.Stack(children: [new TextBlock { Text = s.Extension.Name }, Ui.Text(s.EnabledIn is { } f ? $"已在 {f} 啟用" : s.Available ? s.Extension.Purpose : "這個版本沒有附帶", 0.65, caption: true)]);
                ToolTipService.SetToolTip(text, s.Extension.Purpose);
                var box = new CheckBox { Content = text, IsChecked = s.Enabled, VerticalAlignment = VerticalAlignment.Top, IsEnabled = s.Available && s.EnabledIn is null };
                AutomationProperties.SetName(box, s.Extension.Name); boxes.Add((box, s)); Grid.SetRow(box, i / 2); Grid.SetColumn(box, i % 2); grid.Children.Add(box);
            }
            return grid;
        }
        var readers = php.PackageName is not null ? "KuraTako 開啟的終端機、預設版本與 Scoop 的 PHP 都會載入" : "KuraTako 開啟的終端機與預設版本會載入，其他程式（例如 Laragon 的終端機與網頁伺服器）不會";
        var content = Ui.Stack(spacing: 10, children: [Ui.Text($"勾選的擴充寫在 {settings.ConfigFile}，不會修改 php.ini。{readers}；之後執行的 php 指令就會套用。", selectable: true)]);
        if (!settings.ExtensionDirectoryExists) content.Children.Add(Ui.Info(InfoBarSeverity.Warning, "找不到擴充資料夾", $"{settings.ExtensionDirectory} 不存在，所以無法啟用擴充。請檢查 php.ini 的 extension_dir。"));
        if (settings.Duplicates is { Count: > 0 } dups) content.Children.Add(Ui.Info(InfoBarSeverity.Warning, "重複啟用", $"{string.Join("、", dups.Select(d => $"{d.Extension.Name}（{d.EnabledIn}）"))} 也在 {PhpExtensions.FileName} 中啟用，PHP 每次執行都會警告「Module already loaded」。按「儲存」會從 KuraTako 的檔案移除重複的項目。"));
        foreach (var (h, g) in (ReadOnlySpan<(string, PhpExtensionGroup)>)[("資料庫", PhpExtensionGroup.Database), ("常用", PhpExtensionGroup.Common)]) { var hd = Ui.Strong(h); hd.Margin = new(0, 4, 0, 0); content.Children.Add(hd); content.Children.Add(Group(g)); }
        var pecl = Ui.Text("Redis、MongoDB、Memcached 的 PHP 擴充是 PECL 套件，不隨 PHP 附帶，KuraTako 目前不提供。", 0.65, caption: true); pecl.Margin = new(0, 4, 0, 0); content.Children.Add(pecl);
        return await Ui.ConfirmAsync(root, $"{php.DisplayName} 的擴充", content, "儲存", primaryDefault: true) ? boxes.Where(b => b.Box.IsEnabled && b.Box.IsChecked == true).Select(b => b.State.Extension.Name).ToHashSet() : null;
    }
}

public static class ScoopSetupDialog
{
    public sealed record Answer(bool Install, bool DontAskAgain);
    public static async Task<Answer> ShowAsync(XamlRoot root, string scoopRoot, ScoopPackage? pkg, bool atStartup)
    {
        var details = Ui.Stack(spacing: 8, children: [Ui.Bullet("安裝位置", scoopRoot, 64), Ui.Bullet("環境變數", "將 Scoop 的 shims 資料夾加入目前使用者的 PATH", 64), Ui.Bullet("Git", "一併安裝（Scoop 更新套件清單需要）", 64), Ui.Bullet("執行原則", "若仍是預設值，改為 RemoteSigned（僅限目前使用者）", 64), Ui.Bullet("來源", "官方安裝程式 get.scoop.sh，約需 1～3 分鐘", 64)]);
        var intro = pkg is null ? "Scoop 是不需要系統管理員權限的 Windows 套件管理工具。\n安裝後，就能在「版本中心」一鍵安裝各種資料庫與版本。" : $"{pkg.DisplayName} 需要透過 Scoop 安裝，請先安裝 Scoop。\nScoop 裝好後，會自動接著安裝 {pkg.DisplayName}。";
        var content = Ui.Stack(spacing: 16, children: [Ui.Text(intro), Ui.Card(details, "CardBackgroundFillColorSecondaryBrush", new(14, 12, 14, 12), 6)]);
        var dontAsk = atStartup ? new CheckBox { Content = "啟動時不再詢問（之後仍可在版本中心安裝）" } : null;
        if (dontAsk is not null) content.Children.Add(dontAsk);
        return new(await Ui.ConfirmAsync(root, pkg is null ? "安裝 Scoop？" : "需要先安裝 Scoop", content, pkg is null ? "安裝 Scoop" : "開始安裝", atStartup ? "稍後再說" : "取消", primaryDefault: true), dontAsk?.IsChecked == true);
    }
}

public static class RuntimeDownloadDialog
{
    public static async Task<RuntimeRelease?> ShowAsync(XamlRoot root, RuntimeType rt, string folder, Func<Task<IReadOnlyList<RuntimeRelease>>> load, Func<RuntimeRelease, bool> isDownloaded)
    {
        var php = rt == RuntimeType.Php; IReadOnlyList<RuntimeRelease> all = [];
        var intro = Ui.Text((php ? "從 windows.php.net 下載官方的 PHP for Windows" : "從 nodejs.org 下載官方的 Node.js") + $"，確認與官方公布的 SHA-256 相符後，解壓縮到 {folder}。不需要系統管理員權限，也不會變更環境變數。" + (php ? "\n\n官方的 PHP 預設沒有啟用任何擴充，KuraTako 會啟用連線資料庫與 Composer 需要的擴充（pdo_mysql、openssl 等），之後可在「PHP 擴充」變更。" : string.Empty), selectable: true);
        var builds = new RadioButtons { MaxColumns = 2, SelectedIndex = 0, Items = { "Thread Safe（TS）", "Non Thread Safe（NTS）" } }; AutomationProperties.SetName(builds, "建置");
        var filter = new TextBox { PlaceholderText = "篩選版本，例如 22、18.17 或 >=20" }; AutomationProperties.SetName(filter, "篩選版本");
        var list = new ListView { SelectionMode = ListViewSelectionMode.Single, Height = 300 }; AutomationProperties.SetName(list, "版本");
        var loading = Ui.Stack(Orientation.Horizontal, 10, children: [new ProgressRing { IsActive = true, Width = 18, Height = 18 }, new TextBlock { Text = "正在讀取官方的版本清單…", VerticalAlignment = VerticalAlignment.Center }]);
        var empty = new TextBlock { Text = "沒有符合的版本。", Opacity = 0.65, Visibility = Visibility.Collapsed };
        var retry = new Button { Content = "重試" };
        var error = new InfoBar { IsOpen = false, IsClosable = false, Severity = InfoBarSeverity.Error, Title = "無法讀取版本清單", ActionButton = retry }; InfoBars.CollapseWhenClosed(error);
        var content = Ui.Stack(spacing: 12, children: [intro]);
        if (php) { content.Children.Add(builds); content.Children.Add(Ui.Text("在終端機與 Composer 使用，兩種都可以；不確定就選 TS，與 Scoop 的 php 相同。", 0.65, caption: true)); } else content.Children.Add(filter);
        foreach (var el in (ReadOnlySpan<UIElement>)[loading, error, empty, list]) content.Children.Add(el);
        var dialog = new ContentDialog { XamlRoot = root, Content = content, Title = $"下載 {rt.DisplayName()}", PrimaryButtonText = "下載", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Primary, IsPrimaryButtonEnabled = false };

        void Fill()
        {
            var text = filter.Text.Trim();
            IEnumerable<RuntimeRelease> shown = php ? all.Where(r => r.Build == (builds.SelectedIndex == 1 ? "NTS" : "TS")) : text.Length == 0 ? RuntimeReleases.NewestOfEachLine(all) : VersionRange.Parse(text, VersionSyntax.Npm) is { } range ? all.Where(r => range.Contains(r.SemanticVersion)) : [];
            var newest = all.Count > 0 ? all.Max(r => r.SemanticVersion.Major) : 0; list.Items.Clear();
            foreach (var r in shown.Take(200))
            {
                var dl = isDownloaded(r); var title = Ui.Stack(Orientation.Horizontal, 8, children: [Ui.Strong(r.Version)]);
                if (r.Lts is { } lts) title.Children.Add(Ui.Badge($"LTS · {lts}", "SystemFillColorSuccessBackgroundBrush")); else if (!php && r.SemanticVersion.Major == newest) title.Children.Add(Ui.Badge("Current"));
                if (dl) title.Children.Add(Ui.Badge("已下載"));
                var details = string.Join(" · ", new[] { r.Date is { } d ? $"{d:yyyy-MM-dd} 發布" : null, r.Size, r.FileName }.OfType<string>());
                var item = new ListViewItem { Tag = r, IsEnabled = !dl, Padding = new(12, 6, 12, 6), Content = Ui.Stack(spacing: 2, children: [title, Ui.Text(details, 0.65, caption: true, trim: true)]) };
                AutomationProperties.SetName(item, dl ? $"{r.DisplayName}（已下載）" : r.DisplayName); list.Items.Add(item);
            }
            empty.Visibility = list.Items.Count == 0 && all.Count > 0 ? Visibility.Visible : Visibility.Collapsed; dialog.IsPrimaryButtonEnabled = false;
        }
        async Task LoadAsync()
        {
            (loading.Visibility, error.IsOpen, retry.IsEnabled) = (Visibility.Visible, false, false);
            try { all = await load(); Fill(); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { error.Message = e switch { TaskCanceledException => "連線逾時，請檢查網路後再試一次。", System.Text.Json.JsonException => $"官方的版本清單格式與預期不同：{e.Message}", _ => $"無法連線到官方網站：{e.Message}" }; error.IsOpen = true; }
            finally { (loading.Visibility, retry.IsEnabled) = (Visibility.Collapsed, true); }
        }
        builds.SelectionChanged += (_, _) => Fill(); filter.TextChanged += (_, _) => Fill();
        list.SelectionChanged += (_, _) => dialog.IsPrimaryButtonEnabled = list.SelectedItem is ListViewItem { Tag: RuntimeRelease };
        retry.Click += async (_, _) => await LoadAsync(); dialog.Opened += async (_, _) => await LoadAsync();
        return await Dialogs.ShowAsync(dialog) == ContentDialogResult.Primary && list.SelectedItem is ListViewItem { Tag: RuntimeRelease sel } ? sel : null;
    }
}

public sealed class CreateInstanceDialog : ContentDialog
{
    public InstanceViewModel? Created { get; private set; } public bool StartAfterCreate { get; private set; } public bool GoToVersionCenter { get; private set; }

    public CreateInstanceDialog(AppState state, DatabaseEngineType? engine)
    {
        Title = "新增資料庫實例"; PrimaryButtonText = "建立"; CloseButtonText = "取消"; DefaultButton = ContentDialogButton.Primary;
        var suggested = string.Empty;
        var engineCombo = new ComboBox { Header = "引擎", HorizontalAlignment = HorizontalAlignment.Stretch };
        var verCombo = new ComboBox { Header = "版本（執行檔來源）", PlaceholderText = "尚未安裝", HorizontalAlignment = HorizontalAlignment.Stretch };
        var noBin = new InfoBar { Severity = InfoBarSeverity.Warning, IsClosable = false, IsOpen = false, Title = "尚未安裝此引擎", Message = "可在「版本中心」以 Scoop 一鍵安裝。", ActionButton = Ui.Button("前往版本中心", (_, _) => { GoToVersionCenter = true; Hide(); }) };
        var nameBox = new TextBox { Header = "實例名稱" }; var portBox = new NumberBox { Header = "Port", Minimum = 1025, Maximum = 65535, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var userBox = new TextBox { Header = "超級使用者名稱", PlaceholderText = "postgres", Visibility = Visibility.Collapsed };
        var pwBox = new PasswordBox { Header = "密碼（requirepass，可留空）", Visibility = Visibility.Collapsed };
        var aof = new ToggleSwitch { Header = "AOF 持久化", IsOn = true, Visibility = Visibility.Collapsed };
        var rs = new ToggleSwitch { Header = "單節點 Replica Set（rs0，Prisma / Mongoose 交易需要）", Visibility = Visibility.Collapsed };
        var mem = new NumberBox { Header = "記憶體上限（MB）", Minimum = 16, Maximum = 65536, Value = 128, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Visibility = Visibility.Collapsed };
        var startNow = new CheckBox { Content = "建立後立即啟動", IsChecked = true }; var autoStart = new CheckBox { Content = "開啟 KuraTako 時自動啟動" };
        var err = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false, IsOpen = false }; InfoBars.CollapseWhenClosed(noBin, err);
        var panel = Ui.Stack(spacing: 14, children: [engineCombo, verCombo, noBin, nameBox, portBox, userBox, pwBox, aof, rs, mem, startNow, autoStart, err]);
        var scroller = new ScrollViewer { MaxHeight = 560, Width = 460, Content = panel };
        scroller.RegisterPropertyChangedCallback(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, (_, _) => panel.Padding = new(0, 0, scroller.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 12 : 0, 0));
        Content = scroller;

        DatabaseEngineType SelEngine() => engineCombo.SelectedItem is ComboBoxItem { Tag: DatabaseEngineType e } ? e : DatabaseEngineType.MySql;
        InstalledBinary? SelBin() => verCombo.SelectedItem is ComboBoxItem { Tag: InstalledBinary b } ? b : null;
        void Suggest() { var s = SelBin() is { } b ? $"{b.Engine.DisplayName()} {b.SemanticVersion.MajorMinor}" : SelEngine().DisplayName(); if (nameBox.Text.Length == 0 || nameBox.Text == suggested) nameBox.Text = s; suggested = s; }

        engineCombo.SelectionChanged += (_, _) =>
        {
            var eng = SelEngine(); verCombo.Items.Clear();
            foreach (var b in state.Binaries.Where(b => b.Engine == eng)) { var i = new ComboBoxItem { Content = $"{b.Version} · {b.Source.BadgeTitle()}", Tag = b }; ToolTipService.SetToolTip(i, b.RootDirectory); verCombo.Items.Add(i); }
            var has = verCombo.Items.Count > 0; if (has) verCombo.SelectedIndex = 0;
            verCombo.IsEnabled = IsPrimaryButtonEnabled = has; noBin.IsOpen = !has; portBox.Value = state.SuggestPort(eng);
            userBox.Visibility = eng == DatabaseEngineType.PostgreSql ? Visibility.Visible : Visibility.Collapsed;
            pwBox.Visibility = aof.Visibility = eng is DatabaseEngineType.Redis or DatabaseEngineType.Valkey ? Visibility.Visible : Visibility.Collapsed;
            rs.Visibility = eng == DatabaseEngineType.MongoDb ? Visibility.Visible : Visibility.Collapsed;
            mem.Visibility = eng == DatabaseEngineType.Memcached ? Visibility.Visible : Visibility.Collapsed; Suggest();
        };
        verCombo.SelectionChanged += (_, _) => Suggest();
        PrimaryButtonClick += (_, args) =>
        {
            err.IsOpen = false; if (SelBin() is not { } bin) { args.Cancel = true; return; }
            try { Created = state.CreateInstance(bin, nameBox.Text, double.IsNaN(portBox.Value) ? 0 : (int)portBox.Value, new() { Username = bin.Engine == DatabaseEngineType.PostgreSql && userBox.Text.Trim() is { Length: > 0 } u ? u : null, Password = bin.Engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey && pwBox.Password.Length > 0 ? pwBox.Password : null, EnableAof = aof.IsOn, EnableReplicaSet = bin.Engine == DatabaseEngineType.MongoDb && rs.IsOn, MemoryLimitMb = double.IsNaN(mem.Value) ? 128 : (int)mem.Value, AutoStart = autoStart.IsChecked == true }); StartAfterCreate = startNow.IsChecked == true; }
            catch (Exception e) when (e is ArgumentException or EngineException or IOException or UnauthorizedAccessException) { err.Message = e.Message; err.IsOpen = true; args.Cancel = true; }
        };
        var avail = state.Binaries.Select(b => b.Engine).ToHashSet(); var ordered = Enum.GetValues<DatabaseEngineType>().OrderBy(e => avail.Contains(e) ? 0 : 1).ThenBy(e => e).ToList();
        foreach (var e in ordered) { var c = state.Binaries.Count(b => b.Engine == e); engineCombo.Items.Add(new ComboBoxItem { Content = c > 0 ? $"{e.DisplayName()}（{c} 個版本）" : $"{e.DisplayName()}（尚未安裝）", Tag = e }); }
        var init = engine ?? ordered[0]; engineCombo.SelectedItem = engineCombo.Items.OfType<ComboBoxItem>().First(i => (DatabaseEngineType)i.Tag == init);
    }
}

public sealed class WelcomeView : UserControl
{
    private enum Step { InstallScoop, InstallDatabase, WatchInstall, CreateInstance, PickInstance }
    private readonly AppState _state; private readonly MainWindow _window;
    private readonly TextBlock _hint = new() { Margin = new(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, LineHeight = 24, Opacity = 0.85 };
    private readonly Button _primary = new() { Style = Ui.Resource<Style>("AccentButtonStyle"), MinWidth = 120 }, _secondary = new() { MinWidth = 120 };
    private readonly StackPanel _actions; private Step _step;

    public WelcomeView(AppState state, MainWindow window)
    {
        (_state, _window) = (state, window);
        _primary.Click += async (_, _) => { if (_step == Step.InstallScoop) await _window.InstallWithScoopAsync(null); else if (_step is Step.InstallDatabase or Step.WatchInstall) _window.ShowVersionCenter(); else await _window.ShowCreateInstanceDialogAsync(); };
        _secondary.Click += (_, _) => _window.ShowVersionCenter();
        _actions = Ui.Stack(Orientation.Horizontal, 8, children: [_primary, _secondary]); _actions.HorizontalAlignment = HorizontalAlignment.Center; _actions.Margin = new(0, 8, 0, 0);
        var root = Ui.Stack(spacing: 12, children: [new Image { Source = new BitmapImage(new("ms-appx:///Assets/AppIcon.png")), Width = 112, Height = 112 }, new TextBlock { Text = "KuraTako", Style = Ui.Resource<Style>("TitleTextBlockStyle"), HorizontalAlignment = HorizontalAlignment.Center }, new TextBlock { Text = "One dock, all DBs. · Eight arms, zero Docker.", HorizontalAlignment = HorizontalAlignment.Center, Opacity = 0.6 }, _hint, _actions]);
        root.HorizontalAlignment = HorizontalAlignment.Center; root.VerticalAlignment = VerticalAlignment.Center; root.MaxWidth = 560; root.Padding = new(32); Content = root;
        PropertyChangedEventHandler onProp = (_, e) => { if (e.PropertyName is nameof(AppState.HasScannedBinaries) or nameof(AppState.IsJobRunning) or nameof(AppState.IsScoopInstalled)) Render(); };
        NotifyCollectionChangedEventHandler onCol = (_, _) => Render();
        Loaded += (_, _) => { _state.PropertyChanged += onProp; _state.Binaries.CollectionChanged += onCol; _state.Instances.CollectionChanged += onCol; Render(); };
        Unloaded += (_, _) => { _state.PropertyChanged -= onProp; _state.Binaries.CollectionChanged -= onCol; _state.Instances.CollectionChanged -= onCol; };
        Render();
    }

    private void Render()
    {
        _actions.Visibility = _hint.Visibility = _state.HasScannedBinaries ? Visibility.Visible : Visibility.Collapsed; if (!_state.HasScannedBinaries) return;
        _step = _state.Instances.Count > 0 ? Step.PickInstance : _state.Binaries.Count > 0 ? Step.CreateInstance : _state.IsJobRunning ? Step.WatchInstall : _state.IsScoopInstalled ? Step.InstallDatabase : Step.InstallScoop;
        (_hint.Text, _primary.Content, var sec) = _step switch
        {
            Step.InstallScoop => ("先準備資料庫執行檔。KuraTako 可以透過 Scoop 幫你安裝，\n不需要系統管理員權限，也不需要 Docker。", "安裝 Scoop", "版本中心"),
            Step.InstallDatabase => ("Scoop 已就緒。到版本中心選擇要安裝的資料庫版本，\n安裝完成後就能建立實例。", "前往版本中心", (string?)null),
            Step.WatchInstall => ($"{_state.Job?.Title}，可以在版本中心查看進度。", "查看進度", (string?)null),
            Step.CreateInstance => ("建立第一個資料庫實例。每個實例的資料、設定與日誌都獨立存放，\n不需要 Docker，也不需要系統管理員權限。", "新增實例", "版本中心"),
            _ => ("從左側選擇一個實例，查看連線資訊與即時日誌。", "新增實例", "版本中心"),
        };
        _secondary.Content = sec; _secondary.Visibility = sec is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
