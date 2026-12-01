using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Threading.Tasks;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView;

public sealed partial class NeteaseSourcesControl : UserControl
{
    public NeteaseSourceViewModel ViewModel { get; }

    public NeteaseSourcesControl()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<NeteaseSourceViewModel>();
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new NeteaseLoginDialog { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (!dialog.SignedIn) return;
        ViewModel.OnSignedIn();
        await ViewModel.RefreshCommand.ExecuteAsync(null);
    }
}
