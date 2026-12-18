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
}
