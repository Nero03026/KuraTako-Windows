using System.Collections.Specialized;
using System.ComponentModel;
using KuraTako.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

/// <summary>
/// Shown when nothing is selected. Points at the one next step: get database executables (through Scoop),
/// create the first instance, or pick one.
/// </summary>
public sealed partial class WelcomeView : UserControl
{
    private enum Step
    {
        InstallScoop,
        InstallDatabase,
        WatchInstall,
        CreateInstance,
        PickInstance,
    }

    private readonly AppState _state;
    private readonly MainWindow _window;
    private Step _step;

    public WelcomeView(AppState state, MainWindow window)
    {
        _state = state;
        _window = window;
        InitializeComponent();
        Loaded += (_, _) =>
        {
            _state.PropertyChanged += OnStateChanged;
            _state.Binaries.CollectionChanged += OnCollectionChanged;
            _state.Instances.CollectionChanged += OnCollectionChanged;
            Render();
        };
        Unloaded += (_, _) =>
        {
            _state.PropertyChanged -= OnStateChanged;
            _state.Binaries.CollectionChanged -= OnCollectionChanged;
            _state.Instances.CollectionChanged -= OnCollectionChanged;
        };
        Render();
    }

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppState.HasScannedBinaries) or nameof(AppState.IsScoopBusy) or nameof(AppState.IsScoopInstalled))
            Render();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Render();

    private void Render()
    {
        // Until the first scan finishes the right step is unknown; showing a guess would flash at launch.
        Actions.Visibility = _state.HasScannedBinaries ? Visibility.Visible : Visibility.Collapsed;
        Hint.Visibility = Actions.Visibility;
        if (!_state.HasScannedBinaries) return;

        _step = _state.Instances.Count > 0 ? Step.PickInstance
            : _state.Binaries.Count > 0 ? Step.CreateInstance
            : _state.IsScoopBusy ? Step.WatchInstall
            : _state.IsScoopInstalled ? Step.InstallDatabase
            : Step.InstallScoop;

        (string Hint, string Primary, string? Secondary) text = _step switch
        {
            Step.InstallScoop => ("先準備資料庫執行檔。KuraTako 可以透過 Scoop 幫你安裝，\n不需要系統管理員權限，也不需要 Docker。", "安裝 Scoop", "版本中心"),
            Step.InstallDatabase => ("Scoop 已就緒。到版本中心選擇要安裝的資料庫版本，\n安裝完成後就能建立實例。", "前往版本中心", null),
            Step.WatchInstall => ("正在透過 Scoop 安裝，完成後就能建立第一個實例。", "查看安裝進度", null),
            Step.CreateInstance => ("建立第一個資料庫實例。每個實例的資料、設定與日誌都獨立存放，\n不需要 Docker，也不需要系統管理員權限。", "新增實例", "版本中心"),
            _ => ("從左側選擇一個實例，查看連線資訊與即時日誌。", "新增實例", "版本中心"),
        };
        Hint.Text = text.Hint;
        PrimaryAction.Content = text.Primary;
        SecondaryAction.Content = text.Secondary;
        SecondaryAction.Visibility = text.Secondary is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnPrimary(object sender, RoutedEventArgs e)
    {
        switch (_step)
        {
            case Step.InstallScoop:
                await _window.InstallWithScoopAsync(null);
                break;
            case Step.InstallDatabase or Step.WatchInstall:
                _window.ShowVersionCenter();
                break;
            default:
                await _window.ShowCreateInstanceDialogAsync();
                break;
        }
    }

    private void OnSecondary(object sender, RoutedEventArgs e) => _window.ShowVersionCenter();
}
