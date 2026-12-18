using KuraTako.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

public sealed partial class WelcomeView : UserControl
{
    private readonly MainWindow _window;

    public WelcomeView(AppState state, MainWindow window)
    {
        _window = window;
        InitializeComponent();
        Hint.Text = state.Instances.Count == 0
            ? "建立第一個資料庫實例：每個實例的資料、設定與日誌都獨立存放，不需要 Docker，也不需要系統管理員權限。"
            : "從左側選擇一個實例，查看連線資訊與即時日誌。";
    }

    private async void OnCreate(object sender, RoutedEventArgs e) => await _window.ShowCreateInstanceDialogAsync();

    private void OnVersions(object sender, RoutedEventArgs e) => _window.ShowVersionCenter();
}
