using System.Reflection;
using KuraTako.App.Platform;
using KuraTako.App.ViewModels;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

public sealed partial class SettingsView : UserControl
{
    private readonly AppState _state;

    public SettingsView(AppState state)
    {
        _state = state;
        InitializeComponent();

        var s = state.Settings;
        QuitBehaviorRadios.SelectedIndex = s.QuitBehavior == QuitBehavior.StopAll ? 0 : 1;
        TerminalCombo.SelectedItem = TerminalCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, s.PreferredTerminal, StringComparison.OrdinalIgnoreCase)) ?? TerminalCombo.Items[0];
        CloseToTraySwitch.IsOn = s.CloseToTray;
        ScoopSwitch.IsOn = s.AutoScanScoop;
        ScoopPromptSwitch.IsOn = s.PromptInstallScoop;
        DataDirText.Text = state.Paths.BaseDirectory;
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        VersionText.Text = $"KuraTako for Windows {version.Split('+')[0]}";

        QuitBehaviorRadios.SelectionChanged += (_, _) =>
        {
            var b = QuitBehaviorRadios.SelectedIndex == 1 ? QuitBehavior.KeepRunning : QuitBehavior.StopAll;
            if (b != _state.Settings.QuitBehavior) _state.SaveSettings(_state.Settings with { QuitBehavior = b });
        };
        CloseToTraySwitch.Toggled += (_, _) =>
        {
            if (CloseToTraySwitch.IsOn != _state.Settings.CloseToTray) _state.SaveSettings(_state.Settings with { CloseToTray = CloseToTraySwitch.IsOn });
        };
        TerminalCombo.SelectionChanged += (_, _) =>
        {
            if (TerminalCombo.SelectedItem is ComboBoxItem { Tag: string t } && !string.Equals(t, _state.Settings.PreferredTerminal, StringComparison.OrdinalIgnoreCase))
                _state.SaveSettings(_state.Settings with { PreferredTerminal = t });
        };
        ScoopSwitch.Toggled += async (_, _) =>
        {
            if (ScoopSwitch.IsOn == _state.Settings.AutoScanScoop) return;
            _state.SaveSettings(_state.Settings with { AutoScanScoop = ScoopSwitch.IsOn });
            await _state.RescanBinariesAsync();
        };
        ScoopPromptSwitch.Toggled += (_, _) =>
        {
            if (ScoopPromptSwitch.IsOn != _state.Settings.PromptInstallScoop)
                _state.SaveSettings(_state.Settings with { PromptInstallScoop = ScoopPromptSwitch.IsOn });
        };
    }

    private void OnOpenDataDir(object sender, RoutedEventArgs e) => Shell.OpenFolder(_state.Paths.BaseDirectory);
}
