using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView.Settings;

public sealed partial class CacheMaintenanceSettingsControl : UserControl
{
    public SettingsViewModel ViewModel { get; }

    public CacheMaintenanceSettingsControl()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
    }

    private async void ClearCoverCache_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || !await DialogHelper.ShowConfirmAsync(XamlRoot, "AreUSureClearCoverCache")) return;
        await ViewModel.AppViewModel.ClearCoverCacheCommand.ExecuteAsync(null);
        if (IsLoaded) await ViewModel.RefreshCacheStatsCommand.ExecuteAsync(null);
    }
}
