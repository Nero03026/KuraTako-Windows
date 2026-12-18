using Microsoft.UI.Xaml.Controls;

namespace KuraTako.App.Views;

/// <summary>
/// WinUI allows one open ContentDialog per thread and throws from ShowAsync otherwise, which crashes the
/// async void handler that called it. A double click, or UI Automation selecting a footer item (which raises
/// ItemInvoked twice), is enough to trigger that, so every dialog goes through here.
/// </summary>
public static class Dialogs
{
    private static bool s_open;

    /// <summary>Shows the dialog, or returns null without showing it while another one is open.</summary>
    public static async Task<ContentDialogResult?> ShowAsync(ContentDialog dialog)
    {
        if (s_open) return null;
        s_open = true;
        try
        {
            return await dialog.ShowAsync();
        }
        finally
        {
            s_open = false;
        }
    }
}
