using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Models;

namespace KuraTako.App.Views;

/// <summary>The notification-area icon's menu and tooltip (the macOS MenuBarView), built from the current state.</summary>
internal static class TrayMenu
{
    public static string Tooltip(AppState state) => state.Instances.Count == 0
        ? "KuraTako"
        : $"KuraTako\n{state.RunningCount} / {state.Instances.Count} 個實例運行中";

    public static IReadOnlyList<TrayMenuItem> Build(AppState state, MainWindow window)
    {
        List<TrayMenuItem> items =
        [
            new(state.Instances.Count == 0 ? "尚未建立任何實例" : $"{state.RunningCount} / {state.Instances.Count} 個實例運行中", Enabled: false),
            TrayMenuItem.Separator,
        ];

        foreach (var vm in state.Instances)
        {
            var toggle = vm.CanStart
                ? new TrayMenuItem("啟動", () => _ = state.StartAsync(vm))
                : new TrayMenuItem("停止", () => _ = state.StopAsync(vm), Enabled: vm.CanStop);
            items.Add(new TrayMenuItem($"{vm.Name}  ·  :{vm.Instance.Port}\t{vm.StatusLabel}", Checked: vm.Status == InstanceStatus.Running, Children:
            [
                toggle,
                new("重新啟動", () => _ = state.RestartAsync(vm), Enabled: vm.CanStop),
                TrayMenuItem.Separator,
                new("複製連線網址", () => Shell.CopyToClipboard(vm.ConnectionUrl)),
                new("在 KuraTako 中開啟", () => { window.ShowAndActivate(); window.SelectInstance(vm); }),
            ]));
        }
        if (state.Instances.Count > 0) items.Add(TrayMenuItem.Separator);

        // Like Laragon's menu: which PHP / Node.js new terminals use, and switching it.
        var runtimes = Enum.GetValues<RuntimeType>().Where(r => state.Runtimes.Any(x => x.Runtime == r)).ToList();
        foreach (var runtime in runtimes) items.Add(RuntimeMenu(state, window, runtime));
        if (state.Settings.RecentProjectFolders is { Count: > 0 } projects)
        {
            items.Add(new TrayMenuItem("專案終端機", Children:
            [
                .. projects.Select(folder => new TrayMenuItem($"{RecentProjects.Name(folder)}\t{folder}", () => _ = state.OpenProjectTerminalAsync(folder))),
                TrayMenuItem.Separator,
                new("選擇其他資料夾…", () => { window.ShowAndActivate(); window.ShowRuntimeVersions(); }),
            ]));
        }
        if (runtimes.Count > 0 || state.Settings.RecentProjectFolders.Count > 0) items.Add(TrayMenuItem.Separator);

        items.AddRange(
        [
            new("全部啟動", () => _ = state.StartAllAsync(), Enabled: state.Instances.Any(i => i.CanStart)),
            new("全部停止", () => _ = state.StopAllAsync(), Enabled: state.AnyActive),
            TrayMenuItem.Separator,
            new("開啟 KuraTako", window.ShowAndActivate, IsDefault: true),
            new("版本中心", () => { window.ShowAndActivate(); window.ShowVersionCenter(); }),
            new("設定", () => { window.ShowAndActivate(); window.ShowSettings(); }),
            TrayMenuItem.Separator,
        ]);
        if (state.Settings.QuitBehavior == QuitBehavior.KeepRunning)
            items.Add(new("結束 KuraTako（資料庫繼續執行）", () => _ = window.ExitAsync(stopDatabases: false)));
        items.Add(new("關店（停止所有資料庫並結束）", () => _ = window.ExitAsync(stopDatabases: true)));
        return items;
    }

    private static TrayMenuItem RuntimeMenu(AppState state, MainWindow window, RuntimeType runtime)
    {
        var status = state.DefaultStatus(runtime);
        var current = state.DefaultRuntime(runtime);
        var managed = status is { IsManaged: true };
        var label = managed ? current?.Version ?? "預設版本已不存在" : "未設定預設版本";
        void OpenVersions() { window.ShowAndActivate(); window.ShowRuntimeVersions(); }

        // The first default changes the user's PATH, which the Version Center explains before doing it.
        List<TrayMenuItem> children = [.. state.Runtimes.Where(r => r.Runtime == runtime).Select(r => new TrayMenuItem(
            r.PackageName is { } package ? $"{r.Version}\t{package}" : r.Version,
            managed ? () => _ = state.SetDefaultRuntimeAsync(r) : OpenVersions,
            Enabled: !state.IsChangingDefault, Checked: r == current))];
        children.Add(TrayMenuItem.Separator);
        children.Add(new(managed ? "在版本中心管理…" : "在版本中心設定預設版本…", OpenVersions));
        return new TrayMenuItem($"{runtime.DisplayName()}：{label}", Children: children);
    }
}
