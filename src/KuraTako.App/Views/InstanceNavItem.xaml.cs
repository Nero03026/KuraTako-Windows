using KuraTako.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

/// <summary>
/// Content of an instance's NavigationViewItem. Items are built in code rather than with MenuItemTemplate,
/// because NavigationView applies that template to FooterMenuItems too.
/// </summary>
public sealed partial class InstanceNavItem : UserControl
{
    public InstanceNavItem(InstanceViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
    }

    public InstanceViewModel ViewModel { get; }
}
