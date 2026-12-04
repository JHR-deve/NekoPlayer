using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.View;

public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; }
    private readonly DispatcherQueueTimer _carousel;
    private bool _pointerOverCarousel;
    public HomePage()
    {
        ViewModel = App.Services.GetRequiredService<HomeViewModel>();
        InitializeComponent();
        _carousel = DispatcherQueue.CreateTimer();
        _carousel.Interval = TimeSpan.FromSeconds(8);
        _carousel.Tick += Carousel_Tick;
        BannerCarousel.PointerEntered += (_, _) => _pointerOverCarousel = true;
        BannerCarousel.PointerExited += (_, _) => _pointerOverCarousel = false;
        SizeChanged += (_, _) => ApplyLayout();
        Loaded += Page_Loaded;
        Unloaded += Page_Unloaded;
    }
    private void Page_Loaded(object sender, RoutedEventArgs e) { ApplyLayout(); ViewModel.Activate(); _carousel.Start(); }
    private void Page_Unloaded(object sender, RoutedEventArgs e) { _carousel.Stop(); ViewModel.Deactivate(); }
    private const double BannerAspectHeightOverWidth = 420.0 / 1080.0;

    private void ApplyLayout()
    {
        bool wide = ActualWidth >= 1000;
        Grid.SetColumnSpan(Hero, wide ? 1 : 2);
        Grid.SetColumn(QuickCards, wide ? 1 : 0);
        Grid.SetRow(QuickCards, wide ? 0 : 1);
        Grid.SetColumnSpan(QuickCards, wide ? 1 : 2);

        double contentWidth = Math.Max(320, ActualWidth - 44);
        double heroWidth = wide ? (contentWidth - 14) * 3.0 / 7.0 : contentWidth;
        double heroHeight = Math.Clamp(
            Math.Round(heroWidth * BannerAspectHeightOverWidth),
            176,
            wide ? 280 : 320);
        Hero.Height = heroHeight;
        QuickCards.Height = wide ? heroHeight : 164;

        bool split = ActualWidth >= 820;
        Grid.SetColumnSpan(SongSection, split ? 1 : 2);
        Grid.SetColumn(SearchSection, split ? 1 : 0);
        Grid.SetRow(SearchSection, split ? 0 : 1);
        Grid.SetColumnSpan(SearchSection, split ? 1 : 2);
    }

    private void Carousel_Tick(DispatcherQueueTimer sender, object args)
    {
        if (ViewModel.Banners.Count > 1 && !_pointerOverCarousel)
            BannerCarousel.SelectedIndex = (BannerCarousel.SelectedIndex + 1) % ViewModel.Banners.Count;
    }
    private void PlaylistSearch_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
        => ViewModel.SearchCommand.Execute(null);
}
