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

        var settings = state.Settings;
        QuitBehaviorRadios.SelectedIndex = settings.QuitBehavior == QuitBehavior.StopAll ? 0 : 1;
        TerminalCombo.SelectedItem = TerminalCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, settings.PreferredTerminal, StringComparison.OrdinalIgnoreCase))
            ?? TerminalCombo.Items[0];
        ScoopSwitch.IsOn = settings.AutoScanScoop;
        ScoopPromptSwitch.IsOn = settings.PromptInstallScoop;
        DataDirText.Text = state.Paths.BaseDirectory;
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        VersionText.Text = $"KuraTako for Windows {version.Split('+')[0]}";

        // Attached only now, and each handler ignores a value equal to the saved one: WinUI may raise these
        // events for the initial values above, and merely opening this page must not save settings or rescan.
        QuitBehaviorRadios.SelectionChanged += OnQuitBehaviorChanged;
        TerminalCombo.SelectionChanged += OnTerminalChanged;
        ScoopSwitch.Toggled += OnScoopToggled;
        ScoopPromptSwitch.Toggled += OnScoopPromptToggled;
    }

    private void OnQuitBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        var behavior = QuitBehaviorRadios.SelectedIndex == 1 ? QuitBehavior.KeepRunning : QuitBehavior.StopAll;
        if (behavior != _state.Settings.QuitBehavior) _state.SaveSettings(_state.Settings with { QuitBehavior = behavior });
    }

    private void OnTerminalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TerminalCombo.SelectedItem is not ComboBoxItem { Tag: string terminal } ||
            string.Equals(terminal, _state.Settings.PreferredTerminal, StringComparison.OrdinalIgnoreCase))
            return;
        _state.SaveSettings(_state.Settings with { PreferredTerminal = terminal });
    }

    private async void OnScoopToggled(object sender, RoutedEventArgs e)
    {
        if (ScoopSwitch.IsOn == _state.Settings.AutoScanScoop) return;
        _state.SaveSettings(_state.Settings with { AutoScanScoop = ScoopSwitch.IsOn });
        await _state.RescanBinariesAsync();
    }

    private void OnScoopPromptToggled(object sender, RoutedEventArgs e)
    {
        if (ScoopPromptSwitch.IsOn == _state.Settings.PromptInstallScoop) return;
        _state.SaveSettings(_state.Settings with { PromptInstallScoop = ScoopPromptSwitch.IsOn });
    }

    private void OnOpenDataDir(object sender, RoutedEventArgs e) => Shell.OpenFolder(_state.Paths.BaseDirectory);
}
