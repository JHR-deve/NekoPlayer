using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View;

public sealed partial class NeteaseCacheQueuePage : Page
{
    public NeteaseCacheQueueViewModel ViewModel { get; }

    public NeteaseCacheQueuePage()
    {
        ViewModel = App.Services.GetRequiredService<NeteaseCacheQueueViewModel>();
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs args)
    {
        base.OnNavigatedTo(args);
        ViewModel.ActivateHistory();
        AppData.CurrentPage = typeof(NeteaseCacheQueuePage);
        App.Services.GetRequiredService<AppViewModel>().IsBackBtnEnable = false;
    }

    protected override void OnNavigatedFrom(NavigationEventArgs args)
    {
        ViewModel.DeactivateHistory();
        base.OnNavigatedFrom(args);
    }
}
