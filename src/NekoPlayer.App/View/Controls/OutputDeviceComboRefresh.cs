using System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Microsoft.Extensions.Logging;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.Controls;

internal static class OutputDeviceComboRefresh
{
    internal static void Attach(ComboBox combo, AppViewModel model)
    {
        bool refreshing = false;
        combo.DropDownOpened += async (_, _) =>
        {
            if (refreshing) return;
            refreshing = true;
            try
            {
                await model.GetWasapiDeviceAsync();
                // Replacing ItemsSource closes the popup and can move focus to the page's
                // first control. Restore this open request unless the user left the page.
                if (combo.IsLoaded)
                {
                    combo.Focus(FocusState.Programmatic);
                    combo.IsDropDownOpen = true;
                }
            }
            catch (Exception ex)
            {
                App.GetLogger<AppViewModel>().LogWarning(ex, "Refreshing output devices failed");
            }
            finally { refreshing = false; }
        };
    }
}
