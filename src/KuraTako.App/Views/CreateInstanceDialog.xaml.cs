using KuraTako.App.ViewModels;
using KuraTako.Core.Engines;
using KuraTako.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

public sealed partial class CreateInstanceDialog : ContentDialog
{
    private readonly AppState _state;
    private string _suggestedName = string.Empty;

    public CreateInstanceDialog(AppState state, DatabaseEngineType? engine)
    {
        _state = state;
        InitializeComponent();
        InfoBars.CollapseWhenClosed(NoBinaryInfo, ErrorInfo);
        FormScroller.RegisterPropertyChangedCallback(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, (_, _) =>
            FormPanel.Padding = new Thickness(0, 0, FormScroller.ComputedVerticalScrollBarVisibility == Visibility.Visible ? 12 : 0, 0));

        var available = state.Binaries.Select(b => b.Engine).ToHashSet();
        var ordered = Enum.GetValues<DatabaseEngineType>().OrderBy(e => available.Contains(e) ? 0 : 1).ThenBy(e => e).ToList();
        foreach (var e in ordered)
        {
            var count = state.Binaries.Count(b => b.Engine == e);
            EngineCombo.Items.Add(new ComboBoxItem { Content = count > 0 ? $"{e.DisplayName()}（{count} 個版本）" : $"{e.DisplayName()}（尚未安裝）", Tag = e });
        }
        var initial = engine ?? ordered[0];
        EngineCombo.SelectedItem = EngineCombo.Items.OfType<ComboBoxItem>().First(i => (DatabaseEngineType)i.Tag == initial);
    }

    public InstanceViewModel? Created { get; private set; }
    public bool StartAfterCreate { get; private set; }
    public bool GoToVersionCenter { get; private set; }

    private void OnGoToVersionCenter(object sender, RoutedEventArgs e) { GoToVersionCenter = true; Hide(); }
    private DatabaseEngineType SelectedEngine => EngineCombo.SelectedItem is ComboBoxItem { Tag: DatabaseEngineType e } ? e : DatabaseEngineType.MySql;
    private InstalledBinary? SelectedBinary => VersionCombo.SelectedItem is ComboBoxItem { Tag: InstalledBinary b } ? b : null;

    private void OnEngineChanged(object sender, SelectionChangedEventArgs e)
    {
        var engine = SelectedEngine;
        VersionCombo.Items.Clear();
        foreach (var b in _state.Binaries.Where(b => b.Engine == engine))
        {
            var item = new ComboBoxItem { Content = $"{b.Version} · {b.Source.BadgeTitle()}", Tag = b };
            ToolTipService.SetToolTip(item, b.RootDirectory);
            VersionCombo.Items.Add(item);
        }
        var has = VersionCombo.Items.Count > 0;
        if (has) VersionCombo.SelectedIndex = 0;
        VersionCombo.IsEnabled = IsPrimaryButtonEnabled = has;
        NoBinaryInfo.IsOpen = !has;

        PortBox.Value = _state.SuggestPort(engine);
        UsernameBox.Visibility = engine == DatabaseEngineType.PostgreSql ? Visibility.Visible : Visibility.Collapsed;
        PasswordBox.Visibility = AofSwitch.Visibility = engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey ? Visibility.Visible : Visibility.Collapsed;
        ReplicaSetSwitch.Visibility = engine == DatabaseEngineType.MongoDb ? Visibility.Visible : Visibility.Collapsed;
        MemoryBox.Visibility = engine == DatabaseEngineType.Memcached ? Visibility.Visible : Visibility.Collapsed;
        UpdateSuggestedName();
    }

    private void OnVersionChanged(object sender, SelectionChangedEventArgs e) => UpdateSuggestedName();

    private void UpdateSuggestedName()
    {
        var suggestion = SelectedBinary is { } b ? $"{b.Engine.DisplayName()} {b.SemanticVersion.MajorMinor}" : SelectedEngine.DisplayName();
        if (NameBox.Text.Length == 0 || NameBox.Text == _suggestedName) NameBox.Text = suggestion;
        _suggestedName = suggestion;
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        ErrorInfo.IsOpen = false;
        if (SelectedBinary is not { } binary) { args.Cancel = true; return; }
        var engine = binary.Engine;
        var options = new InstanceOptions
        {
            Username = engine == DatabaseEngineType.PostgreSql && UsernameBox.Text.Trim().Length > 0 ? UsernameBox.Text.Trim() : null,
            Password = engine is DatabaseEngineType.Redis or DatabaseEngineType.Valkey && PasswordBox.Password.Length > 0 ? PasswordBox.Password : null,
            EnableAof = AofSwitch.IsOn,
            EnableReplicaSet = engine == DatabaseEngineType.MongoDb && ReplicaSetSwitch.IsOn,
            MemoryLimitMb = double.IsNaN(MemoryBox.Value) ? 128 : (int)MemoryBox.Value,
            AutoStart = AutoStartCheck.IsChecked == true,
        };
        try
        {
            Created = _state.CreateInstance(binary, NameBox.Text, double.IsNaN(PortBox.Value) ? 0 : (int)PortBox.Value, options);
            StartAfterCreate = StartNowCheck.IsChecked == true;
        }
        catch (Exception e) when (e is ArgumentException or EngineException or IOException or UnauthorizedAccessException)
        {
            ErrorInfo.Message = e.Message; ErrorInfo.IsOpen = true; args.Cancel = true;
        }
    }
}
