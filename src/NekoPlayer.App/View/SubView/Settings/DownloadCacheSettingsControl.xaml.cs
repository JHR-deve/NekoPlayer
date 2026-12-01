using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView.Settings;

public sealed partial class DownloadCacheSettingsControl : UserControl
{
    public SettingsViewModel ViewModel { get; }
    public DownloadCacheSettingsControl()
    {
        ViewModel = App.Services.GetRequiredService<SettingsViewModel>();
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }
    private async void OnLoaded(object sender, RoutedEventArgs e)
        => await ViewModel.RefreshCacheStatsCommand.ExecuteAsync(null);
    private void OnUnloaded(object sender, RoutedEventArgs e) => ViewModel.RefreshCacheStatsCommand.Cancel();
}
