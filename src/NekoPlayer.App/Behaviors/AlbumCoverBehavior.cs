using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.Xaml.Interactivity;
using System;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Behaviors;

public class AlbumCoverBehavior : Behavior<Image>
{
    private static readonly ILogger<AlbumCoverBehavior> _logger =
        WinUIMusicPlayer.App.GetLogger<AlbumCoverBehavior>();

    public static readonly DependencyProperty MusicProperty =
        DependencyProperty.Register(nameof(Music), typeof(Music), typeof(AlbumCoverBehavior),
            new PropertyMetadata(null, OnMusicChanged));

    public Music Music
    {
        get => (Music)GetValue(MusicProperty);
        set => SetValue(MusicProperty, value);
    }

    private static void OnMusicChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AlbumCoverBehavior b)
            b.Load(e.NewValue as Music);
    }

    private CancellationTokenSource? _cts;

    private Storyboard? _fadeInStoryboard;
    private DoubleAnimation? _fadeInAnimation;
    private CubicEase? _fadeInEase;

    protected override void OnAttached()
    {
        base.OnAttached();
        var image = AssociatedObject;
        image.Loaded += Image_Loaded;
        image.Unloaded += Image_Unloaded;
        if (image.IsLoaded) Load(Music);
    }

    protected override void OnDetaching()
    {
        if (AssociatedObject is { } image)
        {
            image.Loaded -= Image_Loaded;
            image.Unloaded -= Image_Unloaded;
            ResetImage(image);
        }
        base.OnDetaching();
    }

    private void Image_Loaded(object sender, RoutedEventArgs e) => Load(Music);

    private void Image_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is Image image) ResetImage(image);
    }

    private void ResetImage(Image image)
    {
        CancelLoad();
        try
        {
            _fadeInStoryboard?.Stop();
            image.Source = null;
            image.Opacity = 0;
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80000013))
        {
            _logger.LogDebug(ex, "封面所在的界面已关闭");
        }
    }

    public void CancelLoad()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
    }

    private void Load(Music? music)
    {
        CancelLoad();

        if (AssociatedObject == null) return;

        if (music == null)
        {
            AssociatedObject.Source = null;
            AssociatedObject.Opacity = 0;
            return;
        }

        AssociatedObject.Opacity = 0;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _ = WaitAndApplyAsync(music, token);
    }

    private async Task WaitAndApplyAsync(Music music, CancellationToken token)
    {
        const int maxAttempts = 3;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (token.IsCancellationRequested || AssociatedObject == null) return;

            try
            {
                var source = await CoverLoadQueue.EnqueueAsync(music, token);
                if (token.IsCancellationRequested || AssociatedObject is not { IsLoaded: true } image ||
                    source is null || !ReferenceEquals(Music, music)) return;

                image.Source = source;
                FadeIn();
                return;
            }
            catch (OperationCanceledException)
            {
                if (token.IsCancellationRequested) return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "加载曲库封面失败");
                return;
            }
        }
    }

    private void EnsureFadeInCache()
    {
        if (_fadeInStoryboard != null) return;
        _fadeInEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        _fadeInAnimation = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = TimeSpan.FromMilliseconds(180),
            EasingFunction = _fadeInEase
        };
        _fadeInStoryboard = new Storyboard();
        _fadeInStoryboard.Children.Add(_fadeInAnimation);
        Storyboard.SetTargetProperty(_fadeInAnimation, "Opacity");
    }

    private void FadeIn()
    {
        if (AssociatedObject == null) return;
        EnsureFadeInCache();
        _fadeInStoryboard!.Stop();
        Storyboard.SetTarget(_fadeInAnimation!, AssociatedObject);
        _fadeInStoryboard.Begin();
    }

    public static void ClearImagesInContainer(DependencyObject parent) { }
}
