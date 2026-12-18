using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

internal static class InfoBars
{
    /// <summary>
    /// Collapses each bar while it is closed. A closed InfoBar is still a zero-height child, so a StackPanel
    /// puts its Spacing on both sides of it, and a margin keeps its space: either leaves a visible double gap.
    /// </summary>
    public static void CollapseWhenClosed(params InfoBar[] bars)
    {
        foreach (var bar in bars)
        {
            Sync(bar);
            bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (d, _) => Sync((InfoBar)d));
        }
    }

    private static void Sync(InfoBar bar) => bar.Visibility = bar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
}
