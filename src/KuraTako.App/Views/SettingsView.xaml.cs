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
    private readonly bool _loading;

    public SettingsView(AppState state)
    {
        _state = state;
        _loading = true;
        InitializeComponent();

        var settings = state.Settings;
        QuitBehaviorRadios.SelectedIndex = settings.QuitBehavior == QuitBehavior.StopAll ? 0 : 1;
        TerminalCombo.SelectedItem = TerminalCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, settings.PreferredTerminal, StringComparison.OrdinalIgnoreCase))
            ?? TerminalCombo.Items[0];
        ScoopSwitch.IsOn = settings.AutoScanScoop;
        DataDirText.Text = state.Paths.BaseDirectory;
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        VersionText.Text = $"KuraTako for Windows {version.Split('+')[0]}";
        _loading = false;
    }

    private void OnQuitBehaviorChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _state.SaveSettings(_state.Settings with { QuitBehavior = QuitBehaviorRadios.SelectedIndex == 1 ? QuitBehavior.KeepRunning : QuitBehavior.StopAll });
    }

    private void OnTerminalChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || TerminalCombo.SelectedItem is not ComboBoxItem { Tag: string terminal }) return;
        _state.SaveSettings(_state.Settings with { PreferredTerminal = terminal });
    }

    private async void OnScoopToggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _state.SaveSettings(_state.Settings with { AutoScanScoop = ScoopSwitch.IsOn });
        await _state.RescanBinariesAsync();
    }

    private void OnOpenDataDir(object sender, RoutedEventArgs e) => Shell.OpenFolder(_state.Paths.BaseDirectory);
}
