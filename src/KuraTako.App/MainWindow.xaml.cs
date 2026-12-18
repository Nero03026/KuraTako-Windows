using KuraTako.Core.Models;
using KuraTako.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace KuraTako.App;

public sealed partial class MainWindow : Window
{
    private readonly StoragePaths _paths = new();

    public MainWindow()
    {
        InitializeComponent();
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1100, 700));

        foreach (var engine in Enum.GetValues<DatabaseEngineType>())
        {
            Nav.MenuItems.Add(new NavigationViewItem
            {
                Content = engine.DisplayName(),
                Tag = engine,
                Icon = new SymbolIcon(Symbol.Library),
            });
        }
    }

    private void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            HeaderText.Text = "偏好設定";
            DetailText.Text = $"資料目錄：{_paths.BaseDirectory}";
            return;
        }

        if (args.SelectedItem is not NavigationViewItem { Tag: DatabaseEngineType engine }) return;
        var meta = engine.Metadata();
        HeaderText.Text = meta.DisplayName;
        DetailText.Text =
            $"{meta.Category}\n" +
            $"預設 Port：{meta.DefaultPort}\n" +
            $"設定檔：{meta.ConfigFileName}\n" +
            $"伺服器執行檔：{string.Join("、", meta.ServerExecutables)}";
    }
}
