using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View.SubView;

public sealed partial class KugouSourcesControl : UserControl
{
    public KugouSourceViewModel ViewModel { get; }

    public KugouSourcesControl()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<KugouSourceViewModel>();
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new KugouLoginDialog { XamlRoot = XamlRoot };
        await dialog.ShowAsync();
        if (!dialog.SignedIn) return;
        ViewModel.OnSignedIn();
        // 同步刷新来源筛选器与歌单库
        await App.Services.GetRequiredService<MusicBrowseViewModel>().SourceFilter.LoadAsync();
    }
}
