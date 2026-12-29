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
    private static readonly Uri VcRuntimePage = new("https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist");
    private readonly AppState _state; private readonly MainWindow _window;
    private readonly DispatcherTimer _jobClock = new() { Interval = TimeSpan.FromSeconds(1) }, _programsClock = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Dictionary<RuntimeType, StackPanel> _programHosts = [];
    private InstallJob? _job; private bool _renderPending;

    public VersionCenterView(AppState state, MainWindow window)
    {
        (_state, _window) = (state, window); InitializeComponent();
        _jobClock.Tick += (_, _) => UpdateJobElapsed();
        _programsClock.Tick += async (_, _) => { if (ShowsRuntimes) await _state.RefreshRuntimeProgramsAsync(); };
        Loaded += (_, _) => { _state.PropertyChanged += OnStateChanged; _state.Binaries.CollectionChanged += OnBinariesChanged; _state.Runtimes.CollectionChanged += OnBinariesChanged; AttachJob(); _ = _state.RefreshDefaultsAsync(); if (ShowsRuntimes) _ = _state.RefreshRuntimeProgramsAsync(); _programsClock.Start(); };
        Unloaded += (_, _) => { _state.PropertyChanged -= OnStateChanged; _state.Binaries.CollectionChanged -= OnBinariesChanged; _state.Runtimes.CollectionChanged -= OnBinariesChanged; DetachJob(); _jobClock.Stop(); _programsClock.Stop(); };
        KindBar.SelectedItem = _state.VersionCenterShowsRuntimes ? RuntimesTab : DatabasesTab; AttachJob();
    }

    private bool ShowsRuntimes => KindBar.SelectedItem == RuntimesTab;
    private void OnBinariesChanged(object? s, NotifyCollectionChangedEventArgs e) => ScheduleRender();
    private void OnKindChanged(SelectorBar s, SelectorBarSelectionChangedEventArgs a) { _state.VersionCenterShowsRuntimes = ShowsRuntimes; Render(); if (ShowsRuntimes) _ = _state.RefreshRuntimeProgramsAsync(); }
    private void ScheduleRender() { if (_renderPending) return; _renderPending = true; DispatcherQueue.TryEnqueue(() => { _renderPending = false; if (IsLoaded) Render(); }); }

    private void OnStateChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.IsScanning) or nameof(AppState.ScoopRoots) or nameof(AppState.IsJobRunning) or nameof(AppState.IsScoopInstalled) or nameof(AppState.IsVcRuntimeMissing) or nameof(AppState.DefaultStatuses) or nameof(AppState.IsChangingDefault) or nameof(AppState.Settings) or nameof(AppState.PhpMissingExtensions)) ScheduleRender();
        if (e.PropertyName == nameof(AppState.Job)) AttachJob();
        if (e.PropertyName == nameof(AppState.RuntimePrograms)) foreach (var (rt, host) in _programHosts) FillPrograms(rt, host);
    }

    private void Render()
    {
        ScanRing.IsActive = _state.IsScanning; ScoopInfo.ActionButton = null;
        if (!_state.Settings.AutoScanScoop) (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Informational, "Scoop 掃描已關閉", "可在「設定」中重新開啟；用下方按鈕安裝時也會自動開啟。");
        else if (_state.IsScoopInstalled || _state.ScoopRoots.Count > 0)
        {
            (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Success, "已安裝 Scoop", $"掃描位置：{string.Join("、", _state.ScoopRoots.DefaultIfEmpty(_state.ScoopInstallRoot))}");
            if (_state.IsScoopInstalled) ScoopInfo.ActionButton = Ui.Button("移除 Scoop…", async (_, _) => await ConfirmRemoveScoopAsync(), _state.IsJobRunning ? "另一項安裝或移除作業正在進行" : $"移除 {_state.ScoopInstallRoot} 的 Scoop 與它安裝的所有套件", enabled: !_state.IsJobRunning);
        }
        else { (ScoopInfo.Severity, ScoopInfo.Title, ScoopInfo.Message) = (InfoBarSeverity.Informational, "尚未安裝 Scoop", "Scoop 是不需要系統管理員權限的套件管理工具，安裝後即可在下方一鍵安裝資料庫、PHP 與 Node.js 的各個版本。"); ScoopInfo.ActionButton = Ui.Button("安裝 Scoop", async (_, _) => await _window.InstallWithScoopAsync(null), enabled: !_state.IsJobRunning, accent: true); }
        Description.Text = ShowsRuntimes ? "本機的 PHP 與 Node.js 版本。「開啟終端機」只讓那個終端機使用選定的版本，不會變更 PATH 等環境變數。" : "本機的資料庫執行檔，可供多個實例共用；仍有實例使用的版本無法移除。";
        EngineList.Children.Clear(); _programHosts.Clear();
        if (ShowsRuntimes) foreach (var rt in Enum.GetValues<RuntimeType>()) EngineList.Children.Add(BuildRuntimeCard(rt));
        else foreach (var eng in Enum.GetValues<DatabaseEngineType>()) EngineList.Children.Add(BuildEngineCard(eng));
    }

    private Border BuildEngineCard(DatabaseEngineType eng)
    {
        var bins = _state.Binaries.Where(b => b.Engine == eng).ToList();
        var stack = Ui.Stack(spacing: 10, children: [CardHeader(AppBrushes.Accent(eng), eng.DisplayName(), bins.Count)]);
        foreach (var b in bins) stack.Children.Add(BuildBinaryRow(b));
        var pkgs = ScoopCatalog.For(eng).ToList();
        if (PackagesExpander(pkgs, bins.Count > 0) is { } exp) stack.Children.Add(exp);
        else if (pkgs.Count == 0 && bins.Count == 0) stack.Children.Add(Ui.Text("Scoop 目前沒有提供此引擎的 Windows 版本；如有可用的建置，請用「新增資料夾」加入。", 0.65));
        return Ui.Card(stack);
    }

    private Border BuildRuntimeCard(RuntimeType rt)
    {
        var rts = _state.Runtimes.Where(r => r.Runtime == rt).ToList();
        var dl = Ui.Button("從官方網站下載…", async (_, _) => { if (!_state.IsJobRunning && await RuntimeDownloadDialog.ShowAsync(XamlRoot, rt, _state.DownloadFolder(rt), () => _state.LoadReleasesAsync(rt), _state.IsDownloaded) is { } rel) await _state.DownloadRuntimeAsync(rel); }, _state.IsJobRunning ? "另一項安裝或移除作業正在進行" : $"從 {(rt == RuntimeType.Php ? "windows.php.net" : "nodejs.org")} 下載官方版本，放在 KuraTako 的資料夾", $"從官方網站下載 {rt.DisplayName()}", !_state.IsJobRunning);
        var stack = Ui.Stack(spacing: 10, children: [Ui.TwoCol(CardHeader(AppBrushes.Accent(rt), rt.DisplayName(), rts.Count), dl, new(1, GridUnitType.Star), GridLength.Auto)]);
        if (rt == RuntimeType.Php && _state.IsVcRuntimeMissing) { var link = new HyperlinkButton { Content = "前往下載頁面" }; link.Click += (_, _) => Shell.OpenUrl(VcRuntimePage); stack.Children.Add(Ui.Info(InfoBarSeverity.Warning, "找不到 Visual C++ 可轉散發套件", "PHP 需要它才能執行。它的安裝程式需要系統管理員權限，KuraTako 無法代為安裝，請到 Microsoft 的下載頁面取得後自行安裝。", link)); }
        if (_state.DefaultStatus(rt) is { } st) { foreach (var el in DefaultStatusElements(st)) stack.Children.Add(el); if (rt == RuntimeType.Node) stack.Children.Add(BuildProjectSwitch(st)); }
        foreach (var r in rts) stack.Children.Add(BuildRuntimeRow(r));
        var progs = new StackPanel { Spacing = 8 }; _programHosts[rt] = progs; FillPrograms(rt, progs); stack.Children.Add(progs);
        if (PackagesExpander(ScoopCatalog.For(rt).ToList(), rts.Count > 0) is { } exp) stack.Children.Add(exp);
        return Ui.Card(stack);
    }

    private IEnumerable<UIElement> DefaultStatusElements(RuntimeDefaultStatus st)
    {
        var (rt, name) = (st.Runtime, st.Runtime.DisplayName());
        string Desc(PathCommand c) => RuntimeDefaults.Find(_state.Runtimes, c.Program) is { } r ? $"{r.DisplayName}（{c.Program}）" : c.Program;
        InfoBar Warn(string t, string m, string? act = null, Func<Task>? fn = null) => Ui.Info(InfoBarSeverity.Warning, t, m, act is not null && fn is not null ? Ui.Button(act, async (_, _) => await fn(), enabled: !_state.IsChangingDefault) : null);

        if (!st.IsManaged) yield return Ui.Text(st.Effective is { } eff ? $"新開的終端機使用 {Desc(eff)}。把一個版本「設為預設」後，就能在這裡切換新開的終端機使用的版本。" : $"新開的終端機找不到 {rt.Metadata().Executable}。把一個版本「設為預設」，新開的終端機就會使用它。", 0.75);
        else if (st.TargetMissing) yield return Warn("預設版本已不存在", $"預設的 {name} 指向的資料夾已不存在（{st.Target ?? "未知"}），可能已在 KuraTako 以外移除。請把其他版本設為預設，或取消預設。", "取消預設", () => ConfirmClearDefaultAsync(rt));
        else { var clr = new HyperlinkButton { Content = "取消預設", IsEnabled = !_state.IsChangingDefault, Padding = new(4, 0, 4, 0) }; clr.Click += async (_, _) => await ConfirmClearDefaultAsync(rt); yield return Ui.TwoCol(Ui.Text($"預設版本：{_state.DefaultRuntime(rt)?.DisplayName ?? st.Target}。切換版本後，已開啟的終端機也會立即使用新的版本。", 0.75), clr, new(1, GridUnitType.Star), GridLength.Auto, 8); }
        if (st.IsManaged && st.MachineAhead.ToList() is { Count: > 0 } mac) yield return Warn($"系統 PATH 中的 {name} 優先", $"新開的終端機會使用 {Desc(mac[0])}，而不是預設版本。系統 PATH 要有系統管理員權限才能修改，KuraTako 不會變更它。請從系統環境變數的 Path 移除下列資料夾，或關閉加入它們的程式（例如 Laragon）的「加入 PATH」設定：" + string.Concat(mac.Select(c => $"\n•  {c.Directory}")));
        if (st.NeedsRepair) { List<string> ch = [.. st.Ahead.Where(a => a.Scope == PathScope.User).Select(a => $"使用者 PATH 中的 {a.Directory} 排到了 KuraTako 的資料夾前面")]; if (st.ShimsBehindDefault) ch.Add("預設版本的資料夾排到了「依專案自動切換」的前面，專案指定的版本不會生效"); if (st.ChangedIniScanDirectory is { } ini) ch.Add(ini.Length == 0 ? "PHP_INI_SCAN_DIR 被刪除了" : $"PHP_INI_SCAN_DIR 被改成 {ini}"); yield return Warn("其他程式變更了環境變數", $"{string.Join("；", ch)}。通常是在 KuraTako 以外用 Scoop 安裝、更新或移除了 {name}。", "恢復", () => _state.RepairDefaultRuntimeAsync(rt)); }
        if (st.Phprc is { } phprc) yield return Ui.Info(InfoBarSeverity.Informational, "已設定 PHPRC", $"PHPRC={phprc}：每個 PHP 都會先讀那裡的 php.ini，而不是各版本自己的設定。KuraTako 的「開啟終端機」會略過它。");
    }

    private Grid BuildProjectSwitch(RuntimeDefaultStatus st)
    {
        var toggle = new ToggleSwitch { IsOn = st.SwitchesByProject, IsEnabled = st.IsManaged && !_state.IsChangingDefault, OnContent = "開啟", OffContent = "關閉", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(toggle, "依專案自動切換 Node.js 版本");
        toggle.Toggled += async (_, _) =>
        {
            if (toggle.IsOn == st.SwitchesByProject) return;
            if (toggle.IsOn && !await Ui.ConfirmAsync(XamlRoot, "依專案自動切換 Node.js 版本？", Ui.Text($"KuraTako 會把這個資料夾加到目前使用者 PATH 的最前面：\n{_state.Paths.NodeShimDirectory}\n\n執行 node、npm 或 npx 時，會從目前的資料夾往上找 .nvmrc、.node-version 或 package.json 的 engines.node，使用符合的版本；都沒有時使用預設版本。專案指定的版本沒有安裝時會顯示錯誤，不會自動下載。\n\n已開啟的終端機與編輯器要重新開啟一次才會生效。", selectable: true), "開啟", primaryDefault: true)) { toggle.IsOn = false; return; }
            await _state.SetNodeProjectSwitchingAsync(toggle.IsOn);
        };
        var text = Ui.Stack(spacing: 2, children: [Ui.Strong("依專案自動切換"), Ui.Text(st.IsManaged ? "依 .nvmrc、.node-version 或 package.json 的 engines.node 選擇版本；沒有指定的專案使用預設版本。" : "把一個版本設為預設後就能開啟。", 0.65, caption: true)]);
        return Ui.TwoCol(text, toggle, new(1, GridUnitType.Star), GridLength.Auto);
    }

    private async Task ConfirmClearDefaultAsync(RuntimeType rt)
    {
        var text = $"KuraTako 會從目前使用者的 PATH 移除：\n{string.Join("\n", _state.RuntimeDefaults.PathEntries(rt))}\n\n" + (rt == RuntimeType.Php ? "PHP_INI_SCAN_DIR 會改回 Scoop 的 PHP 使用的設定資料夾，沒有的話就刪除。\n\n" : string.Empty) + $"之後新開的終端機會使用 PATH 中的其他 {rt.DisplayName()}（如果有）。各個版本的檔案都不會刪除。";
        if (await Ui.ConfirmAsync(XamlRoot, $"取消預設的 {rt.DisplayName()}？", Ui.Text(text, selectable: true), "取消預設", "保留")) await _state.ClearDefaultRuntimeAsync(rt);
    }

    private static StackPanel CardHeader(Brush accent, string title, int ver) => Ui.Stack(Orientation.Horizontal, 10, children: [new Ellipse { Width = 10, Height = 10, Fill = accent, VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = title, Style = Ui.Resource<Style>("SubtitleTextBlockStyle") }, new TextBlock { Text = ver == 0 ? "尚未安裝" : $"{ver} 個版本", Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center }]);

    private Expander? PackagesExpander(IReadOnlyList<ScoopPackage> pkgs, bool hasVer)
    {
        if (pkgs.Count == 0 || pkgs.All(_state.IsScoopPackageInstalled)) return null;
        var list = Ui.Stack(spacing: 4); foreach (var p in pkgs) list.Children.Add(BuildPackageRow(p));
        return new() { Header = hasVer ? "以 Scoop 安裝其他版本" : "以 Scoop 安裝", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, IsExpanded = !hasVer || pkgs.Any(_state.IsScoopPackageUnfinished), Content = list };
    }

    private Grid BuildPackageRow(ScoopPackage p)
    {
        var installed = _state.IsScoopPackageInstalled(p); var unfin = !installed && _state.IsScoopPackageUnfinished(p);
        var title = Ui.Stack(Orientation.Horizontal, 8, children: [Ui.Strong(p.Label)]);
        if (p.Recommended) title.Children.Add(Ui.Badge("推薦"));
        if (installed) title.Children.Add(Ui.Badge("已安裝")); else if (unfin) title.Children.Add(Ui.Badge("上次安裝未完成", "SystemFillColorCautionBackgroundBrush"));
        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center);
        if (!installed)
        {
            var verb = unfin ? "重新安裝" : "安裝"; var btn = Ui.Button(verb, async (_, _) => await _window.InstallWithScoopAsync(p), _state.IsJobRunning ? "另一項安裝或移除作業正在進行" : $"以 Scoop {verb} {p.DisplayName}", $"{verb} {p.DisplayName}", !_state.IsJobRunning); btn.MinWidth = 72;
            actions.Children.Add(btn); actions.Children.Add(Ui.IconButton("\uE8C8", "複製 Scoop 安裝指令", (_, _) => { Shell.CopyToClipboard(p.InstallCommand); _state.Notify($"已複製「{p.InstallCommand}」，可貼到 PowerShell 自行執行。"); }));
        }
        if (_state.RemovalFor(p) is { } rem) { var rm = Ui.IconButton("\uE74D", unfin ? $"以 Scoop 移除未完成的 {p.Name}" : $"以 Scoop 移除 {p.Name}", async (_, _) => await ConfirmRemoveAsync(p.DisplayName, rem, () => _state.RemoveScoopPackageAsync(p), unfin, p.Runtime is not null)); rm.IsEnabled = !_state.IsJobRunning; actions.Children.Add(rm); }
        return Ui.TwoCol(Ui.Stack(spacing: 2, valign: VerticalAlignment.Center, children: [title, Ui.Text(unfin ? "Scoop 沒有完成上次的安裝。重新安裝時會先清掉留下的檔案，也可以直接移除。" : p.Subtitle, 0.7, caption: true)]), actions.Children.Count > 0 ? actions : null, new(1, GridUnitType.Star), GridLength.Auto, padding: new(0, 4, 0, 4));
    }

    private Grid BuildBinaryRow(InstalledBinary b)
    {
        var refs = _state.ReferenceCount(b); var title = Ui.Stack(Orientation.Horizontal, 8, children: [Ui.Strong(b.Version), Ui.Badge(b.PackageName is { } pkg ? $"Scoop · {pkg}" : b.Source.BadgeTitle())]);
        if (refs > 0) title.Children.Add(Ui.Badge($"{refs} 個實例使用中"));
        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center, Ui.Button("建立實例", async (_, _) => await _window.ShowCreateInstanceDialogAsync(b.Engine)), Ui.IconButton("\uE838", "開啟資料夾", (_, _) => Shell.OpenFolder(b.RootDirectory)));
        if (_state.RemovalFor(b) is { } rem) actions.Children.Add(RemoveButton(rem, $"{b.Engine.DisplayName()} {b.Version}", () => _state.RemoveBinaryAsync(b), false));
        return Ui.TwoCol(Ui.Stack(spacing: 2, children: [title, Ui.Text(b.RootDirectory, 0.65, caption: true, selectable: true, trim: true)]), actions, new(1, GridUnitType.Star), GridLength.Auto, 8, new(20, 4, 0, 4));
    }

    private Grid BuildRuntimeRow(InstalledRuntime r)
    {
        var title = Ui.Stack(Orientation.Horizontal, 8, children: [Ui.Strong(r.Version), Ui.Badge(r.PackageName is { } pkg ? $"Scoop · {pkg}" : r.Source.BadgeTitle())]);
        var isDef = _state.DefaultRuntime(r.Runtime) == r;
        if (isDef) { title.Children.Insert(1, Ui.Badge("預設", "SystemFillColorSuccessBackgroundBrush")); var crown = new TextBlock { Text = "👑", FontSize = 13, VerticalAlignment = VerticalAlignment.Center }; ToolTipService.SetToolTip(crown, $"預設版本：新開的終端機使用 {r.DisplayName}"); AutomationProperties.SetName(crown, "預設版本"); title.Children.Insert(0, crown); }
        if (r.Build is { } build) title.Children.Add(Ui.Badge(build));
        if (r.Architecture is { } arch && arch != RuntimeInformation.OSArchitecture) title.Children.Add(Ui.Badge(arch.ToString().ToLowerInvariant()));
        var info = Ui.Stack(spacing: 2, children: [title, Ui.Text(r.RootDirectory, 0.65, caption: true, selectable: true, trim: true)]);
        if (r.Runtime == RuntimeType.Php && _state.PhpMissingExtensions.TryGetValue(r.RootDirectory, out var missing))
        {
            var text = $"未啟用 {string.Join("、", missing)}，Composer 與 Laravel 等專案無法執行";
            var enable = new HyperlinkButton { Content = "啟用建議的擴充", Padding = new(4, 0, 4, 0) }; AutomationProperties.SetName(enable, $"為 {r.DisplayName} 啟用建議的擴充");
            enable.Click += async (_, _) => { enable.IsEnabled = false; await _state.EnableRecommendedPhpExtensionsAsync(r); };
            var row = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center, new FontIcon { Glyph = "\uE7BA", FontSize = 12, Foreground = Ui.Resource<Brush>("SystemFillColorCautionBrush") }, Ui.Text(text, caption: true), enable);
            AutomationProperties.SetName(row, text); info.Children.Add(row);
        }
        var inDir = new MenuFlyoutItem { Text = "在資料夾中開啟…", Icon = new FontIcon { Glyph = "\uE838" } };
        inDir.Click += async (_, _) => { if (await new Microsoft.Windows.Storage.Pickers.FolderPicker(_window.AppWindow.Id).PickSingleFolderAsync() is { } res) _state.OpenRuntimeTerminal(r, res.Path); };
        var term = new SplitButton { Content = "開啟終端機", Flyout = new MenuFlyout { Items = { inDir }, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight } };
        ToolTipService.SetToolTip(term, $"開啟使用 {r.DisplayName} 的終端機，只影響這個終端機"); AutomationProperties.SetName(term, $"以 {r.DisplayName} 開啟終端機"); term.Click += (_, _) => _state.OpenRuntimeTerminal(r);
        var actions = Ui.Stack(Orientation.Horizontal, 6, VerticalAlignment.Center, term);
        if (!isDef) actions.Children.Add(Ui.Button("設為預設", async (_, _) => { if (_state.DefaultStatus(r.Runtime) is { IsManaged: true } || await RuntimeDefaultDialog.ShowAsync(XamlRoot, r, _state.RuntimeDefaults.PathEntries(r.Runtime))) await _state.SetDefaultRuntimeAsync(r); }, $"讓新開的終端機使用 {r.DisplayName}", $"把 {r.DisplayName} 設為預設", !_state.IsChangingDefault));
        if (r.Runtime == RuntimeType.Php) { var ext = Ui.IconButton("\uEA86", "PHP 擴充", async (_, _) => { if (await _state.ReadPhpExtensionsAsync(r) is { } s && await PhpExtensionsDialog.ShowAsync(XamlRoot, r, s) is { } ch) await _state.SavePhpExtensionsAsync(r, s, ch); }); ToolTipService.SetToolTip(ext, "啟用 pdo_mysql 等 PHP 附帶的擴充"); AutomationProperties.SetName(ext, $"{r.DisplayName} 的擴充"); actions.Children.Add(ext); }
        actions.Children.Add(Ui.IconButton("\uE838", "開啟資料夾", (_, _) => Shell.OpenFolder(r.RootDirectory)));
        if (_state.RemovalFor(r) is { } rem) actions.Children.Add(RemoveButton(rem, r.DisplayName, () => _state.RemoveRuntimeAsync(r), true));
        return Ui.TwoCol(info, actions, new(1, GridUnitType.Star), GridLength.Auto, 8, new(20, 4, 0, 4));
    }

    private Button RemoveButton(BinaryRemoval rem, string label, Func<Task> remove, bool runtime)
    {
        var (g, t) = rem.Kind switch { BinaryRemovalKind.ForgetFolder => ("\uE711", "從清單移除（不會刪除檔案）"), BinaryRemovalKind.ScoopUninstall => ("\uE74D", $"以 Scoop 移除 {rem.Package}"), _ => ("\uE74D", "刪除這個版本") };
        var b = Ui.IconButton(g, t, async (_, _) => await ConfirmRemoveAsync(label, rem, remove, runtime: runtime)); b.IsEnabled = rem.Kind != BinaryRemovalKind.ScoopUninstall || !_state.IsJobRunning; return b;
    }

    private async Task ConfirmRemoveAsync(string label, BinaryRemoval rem, Func<Task> remove, bool unfin = false, bool runtime = false)
    {
        if (_state.InstancesUsing(rem) is { Count: > 0 } users) { await Ui.AlertAsync(XamlRoot, $"無法移除 {label}", $"下列實例仍在使用{(rem.Kind == BinaryRemovalKind.ScoopUninstall ? $" Scoop 套件「{rem.Package}」" : "這個版本")}：\n" + string.Concat(users.Select(u => $"\n•  {u.Name}（{u.Subtitle}）")) + "\n\n請先刪除這些實例，再移除這個版本。"); return; }
        if (_state.DefaultUsing(rem) is { } inUse) { await Ui.AlertAsync(XamlRoot, $"無法移除 {label}", $"這是目前預設的 {inUse.DisplayName()} 版本，移除後新開的終端機會找不到它。請先把其他版本設為預設，或取消預設，再移除這個版本。"); return; }
        if (rem.Kind == BinaryRemovalKind.ForgetFolder) { await remove(); return; }
        var msg = (rem.Kind == BinaryRemovalKind.ScoopUninstall ? (unfin ? $"Scoop 上次沒有完成安裝 {label}（{rem.Package}），會以 Scoop 移除留下的檔案" : $"會以 Scoop 移除套件「{rem.Package}」") + (rem.ScoopVersions() is { Count: > 1 } vs ? $"，包括已安裝的 {vs.Count} 個版本（{string.Join("、", vs)}）" : string.Empty) + $"。\n\n位置：{rem.Directory}" : $"會刪除這個資料夾：\n{rem.Directory}")
            + (!runtime ? "\n\n實例的資料存放在 KuraTako 的資料目錄，不受影響。" : rem.Kind == BinaryRemovalKind.ScoopUninstall ? "\n\nScoop 會保留這個套件存在 persist 資料夾的設定與資料（例如 php.ini、npm 全域套件），重新安裝時沿用。" : string.Empty);
        var progs = await _state.ProgramsUsingAsync(rem.Directory);
        if (progs.Count > 0) msg += "\n\n" + ProgramsToEnd(progs, "這個版本");
        if (!await Ui.ConfirmAsync(XamlRoot, unfin ? "移除未完成的安裝？" : $"移除 {label}？", Ui.Scrolling(Ui.Text(msg, selectable: true)), progs.Count > 0 ? "結束程式並移除" : "移除")) return;
        if (progs.Count > 0 && !await _state.EndProgramsAsync(progs)) return;
        await remove();
    }

    private static string ProgramsToEnd(IReadOnlyList<RunningProgram> ps, string from) => $"下列程式從{from}執行，會先結束（例如 php artisan serve、npm run dev 等開發伺服器會停止）：\n" + string.Join("\n", ps.Select(p => $"•  {p.Describe()}　{p.Title}"));

    private async Task ConfirmRemoveScoopAsync()
    {
        var plan = await _state.PlanScoopRemovalAsync();
        if (plan.Instances.Count > 0) { await Ui.AlertAsync(XamlRoot, "無法移除 Scoop", "下列實例使用 Scoop 安裝的資料庫：\n" + string.Concat(plan.Instances.Select(u => $"\n•  {u.Name}（{u.Subtitle}）")) + "\n\n請先刪除這些實例，再移除 Scoop。"); return; }
        var msg = "會以 Scoop 自己的移除程式，移除 Scoop 與它安裝的所有套件" + (plan.Apps.Count > 0 ? $"（{plan.Apps.Count} 個：{string.Join("、", plan.Apps)}）" : string.Empty) + $"，以及它加到 PATH 的資料夾。\n\n位置：{plan.Root}"
            + (plan.Defaults.Count > 0 ? $"\n\n預設的 {string.Join(" 與 ", plan.Defaults.Select(r => r.DisplayName()))} 是 Scoop 安裝的版本，會一併取消預設。" : string.Empty)
            + (plan.Programs.Count > 0 ? "\n\n" + ProgramsToEnd(plan.Programs, " Scoop ") : string.Empty) + "\n\n實例的資料存放在 KuraTako 的資料目錄，不受影響。";
        var purge = new CheckBox { Content = "一併刪除 Scoop 保存的資料（persist 資料夾，例如 php.ini、npm 全域套件）" };
        if (await Ui.ConfirmAsync(XamlRoot, "移除 Scoop？", Ui.Stack(spacing: 12, children: [Ui.Scrolling(Ui.Text(msg, selectable: true)), purge]), plan.Programs.Count > 0 ? "結束程式並移除" : "移除"))
            await _state.RemoveScoopAsync(plan, purge.IsChecked == true);
    }

    private void FillPrograms(RuntimeType rt, StackPanel host)
    {
        host.Children.Clear(); var progs = _state.RuntimePrograms.Where(p => RunningPrograms.RuntimeOf(p.ImagePath) == rt).ToList();
        host.Visibility = progs.Count > 0 ? Visibility.Visible : Visibility.Collapsed; if (progs.Count == 0) return;
        var endAll = Ui.Button("全部結束", async (_, _) => { if (await Ui.ConfirmAsync(XamlRoot, $"結束所有執行中的 {rt.DisplayName()} 程式？", Ui.Scrolling(Ui.Text("下列程式與它們啟動的程式會立即結束，如同在工作管理員結束工作；未儲存的資料會遺失：\n" + string.Concat(progs.Select(p => $"\n•  {p.Describe()}　{p.Title}")), selectable: true)), "全部結束")) await _state.EndProgramsAsync(progs); }, a11y: $"結束所有執行中的 {rt.DisplayName()} 程式");
        var hd = Ui.Strong($"執行中的 {rt.DisplayName()} 程式（{progs.Count}）"); hd.VerticalAlignment = VerticalAlignment.Center;
        host.Children.Add(Ui.TwoCol(hd, endAll, new(1, GridUnitType.Star), GridLength.Auto));
        foreach (var p in progs)
        {
            var title = Ui.Text(p.Title, selectable: true, trim: true); ToolTipService.SetToolTip(title, p.CommandLine ?? p.ImagePath);
            var detail = Ui.Text($"PID {p.Id}" + (p.Ports.Count > 0 ? $" · Port {string.Join("、", p.Ports)}" : string.Empty) + $" · {p.ImagePath}", 0.7, caption: true, selectable: true, trim: true);
            Button end = null!; end = Ui.Button("結束", async (_, _) => { end.IsEnabled = false; await _state.EndProgramsAsync([p]); end.IsEnabled = true; }, "結束這個程式與它啟動的程式，如同在工作管理員結束工作", $"結束 {p.Describe()}");
            host.Children.Add(Ui.TwoCol(Ui.Stack(spacing: 2, children: [title, detail]), end, new(1, GridUnitType.Star), GridLength.Auto));
        }
    }

    private void AttachJob() { if (!ReferenceEquals(_job, _state.Job)) { DetachJob(); _job = _state.Job; if (_job is not null) { _job.PropertyChanged += OnJobChanged; _job.Output.CollectionChanged += OnJobOutput; JobLog.ItemsSource = _job.Output; JobLogExpander.IsExpanded = false; } } UpdateJobCard(); }
    private void DetachJob() { if (_job is null) return; _job.PropertyChanged -= OnJobChanged; _job.Output.CollectionChanged -= OnJobOutput; _job = null; }
    private void OnJobChanged(object? s, PropertyChangedEventArgs e) => UpdateJobCard();
    private void OnJobOutput(object? s, NotifyCollectionChangedEventArgs e) { if (JobLogExpander.IsExpanded) ScrollLogToEnd(); }
    private void OnJobLogExpanding(Expander s, ExpanderExpandingEventArgs a) => DispatcherQueue.TryEnqueue(ScrollLogToEnd);
    private void ScrollLogToEnd() { if (_job is { Output.Count: > 0 } j) JobLog.ScrollIntoView(j.Output[^1]); }

    private void UpdateJobCard()
    {
        var job = _job; JobCard.Visibility = job is null || job.IsDismissed ? Visibility.Collapsed : Visibility.Visible; if (job is null) return;
        (JobTitle.Text, JobLogExpander.Header, JobStatus.Text, JobStatus.MaxLines) = (job.Title, $"{job.Verb}過程", job.Status, job.IsRunning ? 1 : 3);
        UpdateJobElapsed(); if (job.IsRunning && IsLoaded) _jobClock.Start(); else _jobClock.Stop();
        JobRing.IsActive = job.IsRunning; JobRing.Visibility = JobProgress.Visibility = job.IsRunning ? Visibility.Visible : Visibility.Collapsed;
        JobProgress.IsIndeterminate = job.Percent is null; if (job.Percent is { } pct) JobProgress.Value = pct;
        JobButton.Content = job.IsRunning ? "取消" : "關閉"; JobIcon.Visibility = job.IsRunning ? Visibility.Collapsed : Visibility.Visible;
        (JobIcon.Glyph, var brush) = job.State switch { InstallJobState.Succeeded => ("\uEC61", "SystemFillColorSuccessBrush"), InstallJobState.Failed => ("\uEB90", "SystemFillColorCriticalBrush"), _ => ("\uE946", "SystemFillColorNeutralBrush") };
        JobIcon.Foreground = Ui.Resource<Brush>(brush); if (job.State == InstallJobState.Failed) JobLogExpander.IsExpanded = true;
    }

    private void UpdateJobElapsed() { if (_job is not { } j) { _jobClock.Stop(); return; } JobElapsed.Text = j.IsRunning ? $"已經過 {Format.Duration(j.Elapsed)}" : $"共 {Format.Duration(j.Elapsed)}"; }
    private void OnJobButton(object s, RoutedEventArgs e) { if (_job is not { } j) return; if (j.IsRunning) j.Cancel(); else { j.Dismiss(); UpdateJobCard(); } }
    private async void OnRescan(object s, RoutedEventArgs e) => await _state.RescanBinariesAsync();
    private async void OnAddFolder(object s, RoutedEventArgs e) { if (await new Microsoft.Windows.Storage.Pickers.FolderPicker(_window.AppWindow.Id).PickSingleFolderAsync() is not { } res) return; var found = await _state.AddCustomDirectoryAsync(res.Path); _state.Notify(found.Count == 0 ? $"在「{res.Path}」中找不到支援的執行檔（例如 bin\\mysqld.exe、bin\\postgres.exe、redis-server.exe、php.exe、node.exe）。" : $"已加入：{string.Join("、", found)}", found.Count == 0); }
}
