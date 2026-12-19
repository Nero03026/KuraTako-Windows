using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Binaries;
using KuraTako.Core.Models;
using KuraTako.Core.Processes;
using KuraTako.Core.Runtimes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace KuraTako.App.Views;

public sealed partial class VersionCenterView : UserControl
{
    private static readonly Uri VcRuntimeDownloadPage = new("https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist");

    private readonly AppState _state;
    private readonly MainWindow _window;
    private InstallJob? _job;
    /// <summary>Ticks the elapsed time while a job runs.</summary>
    private readonly DispatcherTimer _jobClock = new() { Interval = TimeSpan.FromSeconds(1) };
    /// <summary>Lists the running PHP and Node.js programs again while their tab is shown.</summary>
    private readonly DispatcherTimer _programsClock = new() { Interval = TimeSpan.FromSeconds(5) };
    /// <summary>Where each runtime card lists its running programs, filled again without rebuilding the page.</summary>
    private readonly Dictionary<RuntimeType, StackPanel> _programHosts = [];

    public VersionCenterView(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
        InitializeComponent();
        _jobClock.Tick += (_, _) => UpdateJobElapsed();
        _programsClock.Tick += async (_, _) => { if (ShowsRuntimes) await _state.RefreshRuntimeProgramsAsync(); };
        Loaded += (_, _) =>
        {
            _state.PropertyChanged += OnStateChanged;
            _state.Binaries.CollectionChanged += OnBinariesChanged;
            _state.Runtimes.CollectionChanged += OnBinariesChanged;
            AttachJob();
            // PATH may have changed while the page was not shown (Scoop in a terminal, an installer).
            _ = _state.RefreshDefaultsAsync();
            if (ShowsRuntimes) _ = _state.RefreshRuntimeProgramsAsync();
            _programsClock.Start();
        };
        Unloaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStateChanged;
            _state.Binaries.CollectionChanged -= OnBinariesChanged;
            _state.Runtimes.CollectionChanged -= OnBinariesChanged;
            DetachJob();
            _jobClock.Stop();
            _programsClock.Stop();
        };
        // Selecting the tab renders the page (OnKindChanged).
        KindBar.SelectedItem = _state.VersionCenterShowsRuntimes ? RuntimesTab : DatabasesTab;
        AttachJob();
    }

    private bool ShowsRuntimes => KindBar.SelectedItem == RuntimesTab;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.IsScanning) or nameof(AppState.ScoopRoots) or nameof(AppState.IsJobRunning) or nameof(AppState.IsScoopInstalled) or nameof(AppState.IsVcRuntimeMissing)
            or nameof(AppState.DefaultStatuses) or nameof(AppState.IsChangingDefault) or nameof(AppState.Settings) or nameof(AppState.PhpMissingExtensions)) Render();
        if (e.PropertyName == nameof(AppState.Job)) AttachJob();
        if (e.PropertyName == nameof(AppState.RuntimePrograms)) FillProgramHosts();
    }

    private void OnBinariesChanged(object? sender, NotifyCollectionChangedEventArgs e) => Render();

    private void OnKindChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        _state.VersionCenterShowsRuntimes = ShowsRuntimes;
        Render();
        if (ShowsRuntimes) _ = _state.RefreshRuntimeProgramsAsync();
    }

    private void Render()
    {
        ScanRing.IsActive = _state.IsScanning;
        RenderScoopInfo();
        Description.Text = ShowsRuntimes
            ? "本機的 PHP 與 Node.js 版本。「開啟終端機」只讓那個終端機使用選定的版本，不會變更 PATH 等環境變數。"
            : "本機的資料庫執行檔，可供多個實例共用；仍有實例使用的版本無法移除。";
        EngineList.Children.Clear();
        _programHosts.Clear();
        if (ShowsRuntimes) foreach (var runtime in Enum.GetValues<RuntimeType>()) EngineList.Children.Add(BuildRuntimeCard(runtime));
        else foreach (var engine in Enum.GetValues<DatabaseEngineType>()) EngineList.Children.Add(BuildEngineCard(engine));
    }

    private void RenderScoopInfo()
    {
        ScoopInfo.ActionButton = null;
        if (!_state.Settings.AutoScanScoop)
            (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Informational, "Scoop 掃描已關閉", "可在「設定」中重新開啟；用下方按鈕安裝時也會自動開啟。");
        else if (_state.IsScoopInstalled || _state.ScoopRoots.Count > 0)
        {
            (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Success, "已安裝 Scoop", $"掃描位置：{string.Join("、", _state.ScoopRoots.DefaultIfEmpty(_state.ScoopInstallRoot))}");
            // Only the user's own Scoop: removing the global one needs administrator rights.
            if (_state.IsScoopInstalled)
            {
                var remove = new Button { Content = "移除 Scoop…", IsEnabled = !_state.IsJobRunning };
                ToolTipService.SetToolTip(remove, _state.IsJobRunning ? "另一項安裝或移除作業正在進行" : $"移除 {_state.ScoopInstallRoot} 的 Scoop 與它安裝的所有套件");
                remove.Click += async (_, _) => await ConfirmRemoveScoopAsync();
                ScoopInfo.ActionButton = remove;
            }
        }
        else
        {
            (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Informational, "尚未安裝 Scoop", "Scoop 是不需要系統管理員權限的套件管理工具，安裝後即可在下方一鍵安裝資料庫、PHP 與 Node.js 的各個版本。");
            var install = new Button { Content = "安裝 Scoop", Style = Ui.Resource<Style>("AccentButtonStyle"), IsEnabled = !_state.IsJobRunning };
            install.Click += async (_, _) => await _window.InstallWithScoopAsync(null);
            ScoopInfo.ActionButton = install;
        }
    }

    private Border BuildEngineCard(DatabaseEngineType engine)
    {
        var binaries = _state.Binaries.Where(b => b.Engine == engine).ToList();
        var stack = Ui.Stack(spacing: 10, children: [CardHeader(AppBrushes.Accent(engine), engine.DisplayName(), binaries.Count)]);

        foreach (var b in binaries) stack.Children.Add(BuildBinaryRow(b));

        var packages = ScoopCatalog.For(engine).ToList();
        if (PackagesExpander(packages, binaries.Count > 0) is { } expander) stack.Children.Add(expander);
        else if (packages.Count == 0 && binaries.Count == 0)
            stack.Children.Add(new TextBlock { Text = "Scoop 目前沒有提供此引擎的 Windows 版本；如有可用的建置，請用「新增資料夾」加入。", Opacity = 0.65, TextWrapping = TextWrapping.Wrap });

        return Ui.Card(stack);
    }

    private Border BuildRuntimeCard(RuntimeType runtime)
    {
        var runtimes = _state.Runtimes.Where(r => r.Runtime == runtime).ToList();
        var download = new Button { Content = "從官方網站下載…", IsEnabled = !_state.IsJobRunning };
        ToolTipService.SetToolTip(download, _state.IsJobRunning ? "另一項安裝或移除作業正在進行"
            : $"從 {(runtime == RuntimeType.Php ? "windows.php.net" : "nodejs.org")} 下載官方版本，放在 KuraTako 的資料夾");
        AutomationProperties.SetName(download, $"從官方網站下載 {runtime.DisplayName()}");
        download.Click += async (_, _) => await DownloadAsync(runtime);
        var header = Ui.TwoCol(CardHeader(AppBrushes.Accent(runtime), runtime.DisplayName(), runtimes.Count), download, new GridLength(1, GridUnitType.Star), GridLength.Auto);
        var stack = Ui.Stack(spacing: 10, children: [header]);
        if (runtime == RuntimeType.Php && _state.IsVcRuntimeMissing) stack.Children.Add(VcRuntimeInfo());
        if (_state.DefaultStatus(runtime) is { } status) foreach (var element in DefaultStatusElements(status)) stack.Children.Add(element);

        foreach (var r in runtimes) stack.Children.Add(BuildRuntimeRow(r));
        var programs = new StackPanel { Spacing = 8 };
        _programHosts[runtime] = programs;
        FillPrograms(runtime, programs);
        stack.Children.Add(programs);
        if (PackagesExpander(ScoopCatalog.For(runtime).ToList(), runtimes.Count > 0) is { } expander) stack.Children.Add(expander);
        return Ui.Card(stack);
    }

    private async Task DownloadAsync(RuntimeType runtime)
    {
        if (_state.IsJobRunning) return;
        var release = await RuntimeDownloadDialog.ShowAsync(XamlRoot, runtime, _state.DownloadFolder(runtime), () => _state.LoadReleasesAsync(runtime), _state.IsDownloaded);
        if (release is not null) await _state.DownloadRuntimeAsync(release);
    }

    /// <summary>What new terminals use, and what keeps them from using the default.</summary>
    private IEnumerable<UIElement> DefaultStatusElements(RuntimeDefaultStatus status)
    {
        var runtime = status.Runtime;
        var name = runtime.DisplayName();
        string Describe(PathCommand command) => RuntimeDefaults.Find(_state.Runtimes, command.Program) is { } r ? $"{r.DisplayName}（{command.Program}）" : command.Program;
        TextBlock Line(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };

        if (!status.IsManaged)
        {
            yield return Line(status.Effective is { } effective
                ? $"新開的終端機使用 {Describe(effective)}。把一個版本「設為預設」後，就能在這裡切換新開的終端機使用的版本。"
                : $"新開的終端機找不到 {runtime.Metadata().Executable}。把一個版本「設為預設」，新開的終端機就會使用它。");
        }
        else if (status.TargetMissing)
        {
            yield return WarningBar("預設版本已不存在",
                $"預設的 {name} 指向的資料夾已不存在（{status.Target ?? "未知"}），可能已在 KuraTako 以外移除。請把其他版本設為預設，或取消預設。",
                "取消預設", () => ConfirmClearDefaultAsync(runtime));
        }
        else
        {
            var current = _state.DefaultRuntime(runtime)?.DisplayName ?? status.Target;
            var clear = new HyperlinkButton { Content = "取消預設", IsEnabled = !_state.IsChangingDefault, Padding = new Thickness(4, 0, 4, 0) };
            clear.Click += async (_, _) => await ConfirmClearDefaultAsync(runtime);
            yield return Ui.TwoCol(Line($"預設版本：{current}。切換版本後，已開啟的終端機也會立即使用新的版本。"), clear,
                new GridLength(1, GridUnitType.Star), GridLength.Auto, spacing: 8);
        }

        if (status.IsManaged && status.MachineAhead.ToList() is { Count: > 0 } machine)
        {
            yield return WarningBar($"系統 PATH 中的 {name} 優先",
                $"新開的終端機會使用 {Describe(machine[0])}，而不是預設版本。系統 PATH 要有系統管理員權限才能修改，KuraTako 不會變更它。" +
                $"請從系統環境變數的 Path 移除下列資料夾，或關閉加入它們的程式（例如 Laragon）的「加入 PATH」設定：" +
                string.Concat(machine.Select(c => $"\n•  {c.Directory}")), null, null);
        }
        if (status.NeedsRepair)
        {
            List<string> changes = [.. status.Ahead.Where(a => a.Scope == PathScope.User).Select(a => $"使用者 PATH 中的 {a.Directory} 排到了 KuraTako 的資料夾前面")];
            if (status.ChangedIniScanDirectory is { } ini) changes.Add(ini.Length == 0 ? "PHP_INI_SCAN_DIR 被刪除了" : $"PHP_INI_SCAN_DIR 被改成 {ini}");
            yield return WarningBar("其他程式變更了環境變數",
                $"{string.Join("；", changes)}。通常是在 KuraTako 以外用 Scoop 安裝、更新或移除了 {name}。",
                "恢復", () => _state.RepairDefaultRuntimeAsync(runtime));
        }
        if (status.Phprc is { } phprc)
        {
            yield return new InfoBar
            {
                IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Title = "已設定 PHPRC",
                Message = $"PHPRC={phprc}：每個 PHP 都會先讀那裡的 php.ini，而不是各版本自己的設定。KuraTako 的「開啟終端機」會略過它。",
            };
        }
    }

    private InfoBar WarningBar(string title, string message, string? action, Func<Task>? onAction)
    {
        var bar = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, Title = title, Message = message };
        if (action is not null && onAction is not null)
        {
            var button = new Button { Content = action, IsEnabled = !_state.IsChangingDefault };
            button.Click += async (_, _) => await onAction();
            bar.ActionButton = button;
        }
        return bar;
    }

    private async Task SetDefaultAsync(InstalledRuntime runtime)
    {
        // The first time changes the user's PATH, which needs saying; switching later only re-points a folder.
        if (_state.DefaultStatus(runtime.Runtime) is not { IsManaged: true } &&
            !await RuntimeDefaultDialog.ShowAsync(XamlRoot, runtime, _state.RuntimeDefaults.PathEntries(runtime.Runtime)))
            return;
        await _state.SetDefaultRuntimeAsync(runtime);
    }

    private async Task ConfirmClearDefaultAsync(RuntimeType runtime)
    {
        var entries = _state.RuntimeDefaults.PathEntries(runtime);
        var answer = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"取消預設的 {runtime.DisplayName()}？", PrimaryButtonText = "取消預設", CloseButtonText = "保留", DefaultButton = ContentDialogButton.Close,
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Text = $"KuraTako 會從目前使用者的 PATH 移除：\n{string.Join("\n", entries)}\n\n" +
                       (runtime == RuntimeType.Php ? "PHP_INI_SCAN_DIR 會改回 Scoop 的 PHP 使用的設定資料夾，沒有的話就刪除。\n\n" : string.Empty) +
                       $"之後新開的終端機會使用 PATH 中的其他 {runtime.DisplayName()}（如果有）。各個版本的檔案都不會刪除。",
            },
        });
        if (answer == ContentDialogResult.Primary) await _state.ClearDefaultRuntimeAsync(runtime);
    }

    private static StackPanel CardHeader(Brush accent, string title, int versions) => Ui.Stack(Orientation.Horizontal, 10, children: [
        new Ellipse { Width = 10, Height = 10, Fill = accent, VerticalAlignment = VerticalAlignment.Center },
        new TextBlock { Text = title, Style = Ui.Resource<Style>("SubtitleTextBlockStyle") },
        new TextBlock { Text = versions == 0 ? "尚未安裝" : $"{versions} 個版本", Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center },
    ]);

    /// <summary>The packages to install with Scoop, unless every one of them is installed already.</summary>
    private Expander? PackagesExpander(IReadOnlyList<ScoopPackage> packages, bool hasVersions)
    {
        if (packages.Count == 0 || packages.All(_state.IsScoopPackageInstalled)) return null;
        var list = Ui.Stack(spacing: 4);
        foreach (var p in packages) list.Children.Add(BuildPackageRow(p));
        return new Expander
        {
            Header = hasVersions ? "以 Scoop 安裝其他版本" : "以 Scoop 安裝",
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            // Open when there is nothing else to show, or when a failed install needs attention.
            IsExpanded = !hasVersions || packages.Any(_state.IsScoopPackageUnfinished), Content = list,
        };
    }

    private static InfoBar VcRuntimeInfo()
    {
        var link = new HyperlinkButton { Content = "前往下載頁面" };
        link.Click += (_, _) => Shell.OpenUrl(VcRuntimeDownloadPage);
        return new InfoBar
        {
            IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Warning, ActionButton = link,
            Title = "找不到 Visual C++ 可轉散發套件",
            Message = "PHP 需要它才能執行。它的安裝程式需要系統管理員權限，KuraTako 無法代為安裝，請到 Microsoft 的下載頁面取得後自行安裝。",
        };
    }

    private Grid BuildPackageRow(ScoopPackage package)
    {
        var installed = _state.IsScoopPackageInstalled(package);
        var unfinished = !installed && _state.IsScoopPackageUnfinished(package);
        var title = Ui.Stack(Orientation.Horizontal, 8, children: [new TextBlock { Text = package.Label, Style = Ui.Resource<Style>("BodyStrongTextBlockStyle") }]);
        if (package.Recommended) title.Children.Add(Ui.Badge("推薦"));
        if (installed) title.Children.Add(Ui.Badge("已安裝"));
        else if (unfinished) title.Children.Add(Ui.Badge("上次安裝未完成", "SystemFillColorCautionBackgroundBrush"));

        var text = Ui.Stack(spacing: 2, valign: VerticalAlignment.Center, children: [
            title,
            new TextBlock
            {
                Text = unfinished ? "Scoop 沒有完成上次的安裝。重新安裝時會先清掉留下的檔案，也可以直接移除。" : package.Subtitle,
                Style = Ui.Resource<Style>("CaptionTextBlockStyle"), Opacity = 0.7, TextWrapping = TextWrapping.Wrap,
            },
        ]);

        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center);
        if (!installed)
        {
            var verb = unfinished ? "重新安裝" : "安裝";
            var install = new Button { Content = verb, IsEnabled = !_state.IsJobRunning, MinWidth = 72 };
            ToolTipService.SetToolTip(install, _state.IsJobRunning ? "另一項安裝或移除作業正在進行" : $"以 Scoop {verb} {package.DisplayName}");
            AutomationProperties.SetName(install, $"{verb} {package.DisplayName}");
            install.Click += async (_, _) => await _window.InstallWithScoopAsync(package);
            actions.Children.Add(install);
            actions.Children.Add(Ui.IconButton("\uE8C8", "複製 Scoop 安裝指令", (_, _) => { Shell.CopyToClipboard(package.InstallCommand); _state.Notify($"已複製「{package.InstallCommand}」，可貼到 PowerShell 自行執行。"); }));
        }
        // Installed in the user's own Scoop, or left there by a failed install (a global Scoop needs administrator rights).
        if (_state.RemovalFor(package) is { } removal)
        {
            var remove = Ui.IconButton("\uE74D", unfinished ? $"以 Scoop 移除未完成的 {package.Name}" : $"以 Scoop 移除 {package.Name}",
                async (_, _) => await ConfirmRemoveAsync(package.DisplayName, removal, () => _state.RemoveScoopPackageAsync(package), unfinished, runtime: package.Runtime is not null));
            remove.IsEnabled = !_state.IsJobRunning;
            actions.Children.Add(remove);
        }
        return Ui.TwoCol(text, actions.Children.Count > 0 ? actions : null, new GridLength(1, GridUnitType.Star), GridLength.Auto, padding: new Thickness(0, 4, 0, 4));
    }

    private Grid BuildBinaryRow(InstalledBinary binary)
    {
        var refs = _state.ReferenceCount(binary);
        var title = Ui.Stack(Orientation.Horizontal, 8, children: [
            new TextBlock { Text = binary.Version, Style = Ui.Resource<Style>("BodyStrongTextBlockStyle") },
            Ui.Badge(binary.PackageName is { } pkg ? $"Scoop · {pkg}" : binary.Source.BadgeTitle()),
        ]);
        if (refs > 0) title.Children.Add(Ui.Badge($"{refs} 個實例使用中"));

        var info = Ui.Stack(spacing: 2, children: [
            title,
            new TextBlock { Text = binary.RootDirectory, Style = Ui.Resource<Style>("CaptionTextBlockStyle"), Opacity = 0.65, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis },
        ]);

        var create = new Button { Content = "建立實例" };
        create.Click += async (_, _) => await _window.ShowCreateInstanceDialogAsync(binary.Engine);
        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center, create, Ui.IconButton("\uE838", "開啟資料夾", (_, _) => Shell.OpenFolder(binary.RootDirectory)));
        if (_state.RemovalFor(binary) is { } removal)
            actions.Children.Add(RemoveButton(removal, $"{binary.Engine.DisplayName()} {binary.Version}", () => _state.RemoveBinaryAsync(binary), runtime: false));
        return Ui.TwoCol(info, actions, new GridLength(1, GridUnitType.Star), GridLength.Auto, spacing: 8, padding: new Thickness(20, 4, 0, 4));
    }

    private Grid BuildRuntimeRow(InstalledRuntime runtime)
    {
        var title = Ui.Stack(Orientation.Horizontal, 8, children: [
            new TextBlock { Text = runtime.Version, Style = Ui.Resource<Style>("BodyStrongTextBlockStyle") },
            Ui.Badge(runtime.PackageName is { } pkg ? $"Scoop · {pkg}" : runtime.Source.BadgeTitle()),
        ]);
        var isDefault = _state.DefaultRuntime(runtime.Runtime) == runtime;
        if (isDefault)
        {
            title.Children.Insert(1, Ui.Badge("預設", "SystemFillColorSuccessBackgroundBrush"));
            // A small crown before the version marks the default at a glance.
            var crown = new TextBlock { Text = "👑", FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetToolTip(crown, $"預設版本：新開的終端機使用 {runtime.DisplayName}");
            AutomationProperties.SetName(crown, "預設版本");
            title.Children.Insert(0, crown);
        }
        if (runtime.Build is { } build) title.Children.Add(Ui.Badge(build));
        // Only when it differs from Windows itself: an x86 build, or x64 emulated on ARM64.
        if (runtime.Architecture is { } arch && arch != RuntimeInformation.OSArchitecture) title.Children.Add(Ui.Badge(arch.ToString().ToLowerInvariant()));

        var info = Ui.Stack(spacing: 2, children: [
            title,
            new TextBlock { Text = runtime.RootDirectory, Style = Ui.Resource<Style>("CaptionTextBlockStyle"), Opacity = 0.65, IsTextSelectionEnabled = true, TextTrimming = TextTrimming.CharacterEllipsis },
        ]);
        if (runtime.Runtime == RuntimeType.Php && _state.PhpMissingExtensions.TryGetValue(runtime.RootDirectory, out var missing))
            info.Children.Add(MissingExtensionsRow(runtime, missing));

        var inFolder = new MenuFlyoutItem { Text = "在資料夾中開啟…", Icon = new FontIcon { Glyph = "\uE838" } };
        inFolder.Click += async (_, _) => await OpenTerminalInFolderAsync(runtime);
        var terminal = new SplitButton
        {
            Content = "開啟終端機",
            Flyout = new MenuFlyout { Items = { inFolder }, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight },
        };
        ToolTipService.SetToolTip(terminal, $"開啟使用 {runtime.DisplayName} 的終端機，只影響這個終端機");
        AutomationProperties.SetName(terminal, $"以 {runtime.DisplayName} 開啟終端機");
        terminal.Click += (_, _) => _state.OpenRuntimeTerminal(runtime);

        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center, terminal);
        if (!isDefault)
        {
            var makeDefault = new Button { Content = "設為預設", IsEnabled = !_state.IsChangingDefault };
            ToolTipService.SetToolTip(makeDefault, $"讓新開的終端機使用 {runtime.DisplayName}");
            AutomationProperties.SetName(makeDefault, $"把 {runtime.DisplayName} 設為預設");
            makeDefault.Click += async (_, _) => await SetDefaultAsync(runtime);
            actions.Children.Add(makeDefault);
        }
        if (runtime.Runtime == RuntimeType.Php)
        {
            var extensions = Ui.IconButton("\uEA86", "PHP 擴充", async (_, _) => await EditPhpExtensionsAsync(runtime));
            ToolTipService.SetToolTip(extensions, "啟用 pdo_mysql 等 PHP 附帶的擴充");
            AutomationProperties.SetName(extensions, $"{runtime.DisplayName} 的擴充");
            actions.Children.Add(extensions);
        }
        actions.Children.Add(Ui.IconButton("\uE838", "開啟資料夾", (_, _) => Shell.OpenFolder(runtime.RootDirectory)));
        if (_state.RemovalFor(runtime) is { } removal)
            actions.Children.Add(RemoveButton(removal, runtime.DisplayName, () => _state.RemoveRuntimeAsync(runtime), runtime: true));
        return Ui.TwoCol(info, actions, new GridLength(1, GridUnitType.Star), GridLength.Auto, spacing: 8, padding: new Thickness(20, 4, 0, 4));
    }

    /// <summary>
    /// Warns that a PHP lacks what Composer and Laravel need (a fresh Scoop PHP enables no extension), with the fix one
    /// click away.
    /// </summary>
    private StackPanel MissingExtensionsRow(InstalledRuntime php, IReadOnlyList<string> missing)
    {
        var text = $"未啟用 {string.Join("、", missing)}，Composer 與 Laravel 等專案無法執行";
        var enable = new HyperlinkButton { Content = "啟用建議的擴充", Padding = new Thickness(4, 0, 4, 0) };
        AutomationProperties.SetName(enable, $"為 {php.DisplayName} 啟用建議的擴充");
        enable.Click += async (_, _) => { enable.IsEnabled = false; await _state.EnableRecommendedPhpExtensionsAsync(php); };
        var row = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center,
            new FontIcon { Glyph = "\uE7BA", FontSize = 12, Foreground = Ui.Resource<Brush>("SystemFillColorCautionBrush") },
            new TextBlock { Text = text, Style = Ui.Resource<Style>("CaptionTextBlockStyle"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
            enable);
        AutomationProperties.SetName(row, text);
        return row;
    }

    private async Task EditPhpExtensionsAsync(InstalledRuntime php)
    {
        if (await _state.ReadPhpExtensionsAsync(php) is not { } settings) return;
        if (await PhpExtensionsDialog.ShowAsync(XamlRoot, php, settings) is { } chosen)
            await _state.SavePhpExtensionsAsync(php, settings, chosen);
    }

    private Button RemoveButton(BinaryRemoval removal, string label, Func<Task> remove, bool runtime)
    {
        var (glyph, tooltip) = removal.Kind switch
        {
            BinaryRemovalKind.ForgetFolder => ("\uE711", "從清單移除（不會刪除檔案）"),
            BinaryRemovalKind.ScoopUninstall => ("\uE74D", $"以 Scoop 移除 {removal.Package}"),
            _ => ("\uE74D", "刪除這個版本"),
        };
        // Kept enabled while instances use it: a disabled button shows no tooltip, so the dialog says why instead.
        var button = Ui.IconButton(glyph, tooltip, async (_, _) => await ConfirmRemoveAsync(label, removal, remove, runtime: runtime));
        button.IsEnabled = removal.Kind != BinaryRemovalKind.ScoopUninstall || !_state.IsJobRunning;
        return button;
    }

    private async Task OpenTerminalInFolderAsync(InstalledRuntime runtime)
    {
        var result = await new Microsoft.Windows.Storage.Pickers.FolderPicker(_window.AppWindow.Id).PickSingleFolderAsync();
        if (result is not null) _state.OpenRuntimeTerminal(runtime, result.Path);
    }

    /// <param name="unfinished">Removing what a failed Scoop install left behind, rather than an installed version.</param>
    /// <param name="runtime">A PHP or Node.js version rather than a database server.</param>
    private async Task ConfirmRemoveAsync(string label, BinaryRemoval removal, Func<Task> remove, bool unfinished = false, bool runtime = false)
    {
        var users = _state.InstancesUsing(removal);
        if (users.Count > 0)
        {
            await Dialogs.ShowAsync(new ContentDialog
            {
                XamlRoot = XamlRoot, Title = $"無法移除 {label}", CloseButtonText = "確定", DefaultButton = ContentDialogButton.Close,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"下列實例仍在使用{(removal.Kind == BinaryRemovalKind.ScoopUninstall ? $" Scoop 套件「{removal.Package}」" : "這個版本")}：\n" +
                           string.Concat(users.Select(u => $"\n•  {u.Name}（{u.Subtitle}）")) +
                           "\n\n請先刪除這些實例，再移除這個版本。",
                },
            });
            return;
        }
        if (_state.DefaultUsing(removal) is { } inUse)
        {
            await Dialogs.ShowAsync(new ContentDialog
            {
                XamlRoot = XamlRoot, Title = $"無法移除 {label}", CloseButtonText = "確定", DefaultButton = ContentDialogButton.Close,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = $"這是目前預設的 {inUse.DisplayName()} 版本，移除後新開的終端機會找不到它。請先把其他版本設為預設，或取消預設，再移除這個版本。",
                },
            });
            return;
        }
        if (removal.Kind == BinaryRemovalKind.ForgetFolder) { await remove(); return; }

        string message;
        if (removal.Kind == BinaryRemovalKind.ScoopUninstall)
        {
            var versions = removal.ScoopVersions();
            message = (unfinished ? $"Scoop 上次沒有完成安裝 {label}（{removal.Package}），會以 Scoop 移除留下的檔案" : $"會以 Scoop 移除套件「{removal.Package}」") +
                      (versions.Count > 1 ? $"，包括已安裝的 {versions.Count} 個版本（{string.Join("、", versions)}）" : string.Empty) +
                      $"。\n\n位置：{removal.Directory}";
        }
        else message = $"會刪除這個資料夾：\n{removal.Directory}";
        if (!runtime) message += "\n\n實例的資料存放在 KuraTako 的資料目錄，不受影響。";
        else if (removal.Kind == BinaryRemovalKind.ScoopUninstall) message += "\n\nScoop 會保留這個套件存在 persist 資料夾的設定與資料（例如 php.ini、npm 全域套件），重新安裝時沿用。";
        // A running program can't be deleted: Scoop would stop half-way with "it may be in use".
        var programs = await _state.ProgramsUsingAsync(removal.Directory);
        if (programs.Count > 0) message += "\n\n" + ProgramsToEnd(programs, "這個版本");

        var answer = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = XamlRoot, Title = unfinished ? "移除未完成的安裝？" : $"移除 {label}？", PrimaryButtonText = programs.Count > 0 ? "結束程式並移除" : "移除",
            CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
            Content = Scrolling(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }),
        });
        if (answer != ContentDialogResult.Primary) return;
        if (programs.Count > 0 && !await _state.EndProgramsAsync(programs)) return;
        await remove();
    }

    /// <summary>The programs a removal ends first, for its confirmation.</summary>
    private static string ProgramsToEnd(IReadOnlyList<RunningProgram> programs, string from) =>
        $"下列程式從{from}執行，會先結束（例如 php artisan serve、npm run dev 等開發伺服器會停止）：\n" +
        string.Join("\n", programs.Select(p => $"•  {p.Describe()}　{p.Title}"));

    private static ScrollViewer Scrolling(UIElement content) => new() { Content = content, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };

    private async Task ConfirmRemoveScoopAsync()
    {
        var plan = await _state.PlanScoopRemovalAsync();
        if (plan.Instances.Count > 0)
        {
            await Dialogs.ShowAsync(new ContentDialog
            {
                XamlRoot = XamlRoot, Title = "無法移除 Scoop", CloseButtonText = "確定", DefaultButton = ContentDialogButton.Close,
                Content = new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = "下列實例使用 Scoop 安裝的資料庫：\n" + string.Concat(plan.Instances.Select(u => $"\n•  {u.Name}（{u.Subtitle}）")) +
                           "\n\n請先刪除這些實例，再移除 Scoop。",
                },
            });
            return;
        }
        var message = "會以 Scoop 自己的移除程式，移除 Scoop 與它安裝的所有套件" +
                      (plan.Apps.Count > 0 ? $"（{plan.Apps.Count} 個：{string.Join("、", plan.Apps)}）" : string.Empty) +
                      $"，以及它加到 PATH 的資料夾。\n\n位置：{plan.Root}";
        if (plan.Defaults.Count > 0)
            message += $"\n\n預設的 {string.Join(" 與 ", plan.Defaults.Select(r => r.DisplayName()))} 是 Scoop 安裝的版本，會一併取消預設。";
        if (plan.Programs.Count > 0) message += "\n\n" + ProgramsToEnd(plan.Programs, " Scoop ");
        message += "\n\n實例的資料存放在 KuraTako 的資料目錄，不受影響。";
        var purge = new CheckBox { Content = "一併刪除 Scoop 保存的資料（persist 資料夾，例如 php.ini、npm 全域套件）" };
        var answer = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = XamlRoot, Title = "移除 Scoop？", PrimaryButtonText = plan.Programs.Count > 0 ? "結束程式並移除" : "移除",
            CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
            Content = Ui.Stack(spacing: 12, children:
            [
                Scrolling(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true }),
                purge,
            ]),
        });
        if (answer == ContentDialogResult.Primary) await _state.RemoveScoopAsync(plan, purge.IsChecked == true);
    }

    private void FillProgramHosts()
    {
        foreach (var (runtime, host) in _programHosts) FillPrograms(runtime, host);
    }

    /// <summary>The PHP or Node.js programs running now (dev servers and the like), each with a button to end it, as Task Manager would.</summary>
    private void FillPrograms(RuntimeType runtime, StackPanel host)
    {
        host.Children.Clear();
        var programs = _state.RuntimePrograms.Where(p => RunningPrograms.RuntimeOf(p.ImagePath) == runtime).ToList();
        host.Visibility = programs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (programs.Count == 0) return;
        var endAll = new Button { Content = "全部結束" };
        AutomationProperties.SetName(endAll, $"結束所有執行中的 {runtime.DisplayName()} 程式");
        endAll.Click += async (_, _) => await ConfirmEndAllAsync(runtime, programs);
        var title = new TextBlock { Text = $"執行中的 {runtime.DisplayName()} 程式（{programs.Count}）", Style = Ui.Resource<Style>("BodyStrongTextBlockStyle"), VerticalAlignment = VerticalAlignment.Center };
        host.Children.Add(Ui.TwoCol(title, endAll, new GridLength(1, GridUnitType.Star), GridLength.Auto));
        foreach (var program in programs) host.Children.Add(BuildProgramRow(program));
    }

    private Grid BuildProgramRow(RunningProgram program)
    {
        var title = new TextBlock { Text = program.Title, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true };
        ToolTipService.SetToolTip(title, program.CommandLine ?? program.ImagePath);
        var detail = new TextBlock
        {
            Text = $"PID {program.Id}" + (program.Ports.Count > 0 ? $" · Port {string.Join("、", program.Ports)}" : string.Empty) + $" · {program.ImagePath}",
            Style = Ui.Resource<Style>("CaptionTextBlockStyle"), Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, IsTextSelectionEnabled = true,
        };
        var end = new Button { Content = "結束" };
        ToolTipService.SetToolTip(end, "結束這個程式與它啟動的程式，如同在工作管理員結束工作");
        AutomationProperties.SetName(end, $"結束 {program.Describe()}");
        end.Click += async (_, _) =>
        {
            end.IsEnabled = false;
            await _state.EndProgramsAsync([program]);
            end.IsEnabled = true;
        };
        return Ui.TwoCol(Ui.Stack(spacing: 2, children: [title, detail]), end, new GridLength(1, GridUnitType.Star), GridLength.Auto);
    }

    private async Task ConfirmEndAllAsync(RuntimeType runtime, IReadOnlyList<RunningProgram> programs)
    {
        var answer = await Dialogs.ShowAsync(new ContentDialog
        {
            XamlRoot = XamlRoot, Title = $"結束所有執行中的 {runtime.DisplayName()} 程式？", PrimaryButtonText = "全部結束", CloseButtonText = "取消", DefaultButton = ContentDialogButton.Close,
            Content = Scrolling(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true,
                Text = "下列程式與它們啟動的程式會立即結束，如同在工作管理員結束工作；未儲存的資料會遺失：\n" +
                       string.Concat(programs.Select(p => $"\n•  {p.Describe()}　{p.Title}")),
            }),
        });
        if (answer == ContentDialogResult.Primary) await _state.EndProgramsAsync(programs);
    }

    private void AttachJob()
    {
        if (!ReferenceEquals(_job, _state.Job))
        {
            DetachJob();
            _job = _state.Job;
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
    private void OnJobOutput(object? sender, NotifyCollectionChangedEventArgs e) { if (JobLogExpander.IsExpanded) ScrollLogToEnd(); }
    private void OnJobLogExpanding(Expander sender, ExpanderExpandingEventArgs args) => DispatcherQueue.TryEnqueue(ScrollLogToEnd);
    private void ScrollLogToEnd() { if (_job is { Output.Count: > 0 } job) JobLog.ScrollIntoView(job.Output[^1]); }

    private void UpdateJobCard()
    {
        var job = _job;
        JobCard.Visibility = job is null || job.IsDismissed ? Visibility.Collapsed : Visibility.Visible;
        if (job is null) return;

        JobTitle.Text = job.Title;
        JobLogExpander.Header = $"{job.Verb}過程";
        JobStatus.Text = job.Status;
        JobStatus.MaxLines = job.IsRunning ? 1 : 3;
        UpdateJobElapsed();
        if (job.IsRunning && IsLoaded) _jobClock.Start(); else _jobClock.Stop();
        JobRing.IsActive = job.IsRunning;
        JobRing.Visibility = JobProgress.Visibility = job.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        JobProgress.IsIndeterminate = job.Percent is null;
        if (job.Percent is { } percent) JobProgress.Value = percent;
        JobButton.Content = job.IsRunning ? "取消" : "關閉";
        JobIcon.Visibility = job.IsRunning ? Visibility.Collapsed : Visibility.Visible;
        (JobIcon.Glyph, var brush) = job.State switch
        {
            InstallJobState.Succeeded => ("\uEC61", "SystemFillColorSuccessBrush"),
            InstallJobState.Failed => ("\uEB90", "SystemFillColorCriticalBrush"),
            _ => ("\uE946", "SystemFillColorNeutralBrush"),
        };
        JobIcon.Foreground = Ui.Resource<Brush>(brush);
        if (job.State == InstallJobState.Failed) JobLogExpander.IsExpanded = true;
    }

    /// <summary>
    /// How long the job has run: extracting, and the antivirus scan of the new files after it, can take minutes with
    /// little else changing, so a clock that moves shows it hasn't stalled.
    /// </summary>
    private void UpdateJobElapsed()
    {
        if (_job is not { } job) { _jobClock.Stop(); return; }
        JobElapsed.Text = job.IsRunning ? $"已經過 {Format.Duration(job.Elapsed)}" : $"共 {Format.Duration(job.Elapsed)}";
    }

    private void OnJobButton(object sender, RoutedEventArgs e)
    {
        if (_job is not { } job) return;
        if (job.IsRunning) job.Cancel(); else { job.Dismiss(); UpdateJobCard(); }
    }

    private async void OnRescan(object sender, RoutedEventArgs e) => await _state.RescanBinariesAsync();

    private async void OnAddFolder(object sender, RoutedEventArgs e)
    {
        var result = await new Microsoft.Windows.Storage.Pickers.FolderPicker(_window.AppWindow.Id).PickSingleFolderAsync();
        if (result is null) return;
        var found = await _state.AddCustomDirectoryAsync(result.Path);
        _state.Notify(found.Count == 0
            ? $"在「{result.Path}」中找不到支援的執行檔（例如 bin\\mysqld.exe、bin\\postgres.exe、redis-server.exe、php.exe、node.exe）。"
            : $"已加入：{string.Join("、", found)}", isError: found.Count == 0);
    }
}
