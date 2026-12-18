using System.ComponentModel;
using KuraTako.App.ViewModels;
using KuraTako.App.Views;
using KuraTako.Core.Models;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KuraTako.App;

public sealed partial class MainWindow : Window
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private readonly AppState _state;
    private bool _closeConfirmed;

    public MainWindow(AppState state)
    {
        _state = state;
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        // AppWindow sizes are in physical pixels: scale the design size by DPI, then fit and center it
        // on the work area (the DPI seen before the first show can belong to another monitor).
        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var width = Math.Min((int)(1180 * scale), (int)(work.Width * 0.92));
        var height = Math.Min((int)(760 * scale), (int)(work.Height * 0.92));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2, width, height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Math.Min((int)(900 * scale), width);
            presenter.PreferredMinimumHeight = Math.Min((int)(560 * scale), height);
        }
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);

        _state.Instances.CollectionChanged += (_, _) =>
        {
            RebuildInstanceItems();
            UpdateSummary();
        };
        RebuildInstanceItems();
        _state.PropertyChanged += OnStateChanged;
        _state.Notified += ShowBanner;
        AppWindow.Closing += OnClosing;
        UpdateSummary();
        ShowContent(null);
    }

    public void SelectInstance(InstanceViewModel vm) =>
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => ReferenceEquals(i.Tag, vm));

    /// <summary>One NavigationViewItem per instance, keeping the current selection when it still exists.</summary>
    private void RebuildInstanceItems()
    {
        var selected = (Nav.SelectedItem as NavigationViewItem)?.Tag as InstanceViewModel;
        Nav.MenuItems.Clear();
        foreach (var vm in _state.Instances)
        {
            var item = new NavigationViewItem
            {
                Tag = vm,
                Height = 52,
                Content = new InstanceNavItem(vm),
                Icon = new FontIcon { Glyph = "\uE1D3", Foreground = vm.AccentBrush },
            };
            ToolTipService.SetToolTip(item, vm.Details);
            Nav.MenuItems.Add(item);
        }
        if (selected is not null && _state.Instances.Contains(selected)) SelectInstance(selected);
    }

    public void ShowVersionCenter() => Nav.SelectedItem = VersionCenterItem;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppState.RunningCount)) UpdateSummary();
    }

    private void UpdateSummary() =>
        RunningSummary.Text = _state.Instances.Count == 0
            ? "尚未建立任何實例"
            : $"{_state.RunningCount} / {_state.Instances.Count} 個實例運行中";

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected) ShowContent(new SettingsView(_state));
        else if (args.SelectedItem is NavigationViewItem { Tag: InstanceViewModel vm }) ShowContent(new InstanceDetailView(_state, vm));
        else if (ReferenceEquals(args.SelectedItem, VersionCenterItem)) ShowContent(new VersionCenterView(_state, this));
        else ShowContent(null);
    }

    private async void OnItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer == NewInstanceItem) await ShowCreateInstanceDialogAsync();
    }

    public async Task ShowCreateInstanceDialogAsync(DatabaseEngineType? engine = null)
    {
        var dialog = new CreateInstanceDialog(_state, engine) { XamlRoot = Content.XamlRoot };
        if (await Dialogs.ShowAsync(dialog) is null) return;
        if (dialog.Created is { } vm)
        {
            SelectInstance(vm);
            if (dialog.StartAfterCreate) await _state.StartAsync(vm);
        }
    }

    private void ShowContent(UIElement? view)
    {
        ContentHost.Content = view ?? new WelcomeView(_state, this);
        Banner.IsOpen = false;
    }

    private void ShowBanner(string message, bool isError)
    {
        Banner.Severity = isError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        Banner.Message = message;
        Banner.IsOpen = true;
    }

    private async void OnStartAll(object sender, RoutedEventArgs e) => await _state.StartAllAsync();

    private async void OnStopAll(object sender, RoutedEventArgs e) => await _state.StopAllAsync();

    private async void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closeConfirmed || _state.Settings.QuitBehavior != QuitBehavior.StopAll || !_state.AnyActive) return;
        args.Cancel = true;
        ClosingOverlay.Visibility = Visibility.Visible;
        await _state.StopAllAsync();
        _closeConfirmed = true;
        Close();
    }
}
