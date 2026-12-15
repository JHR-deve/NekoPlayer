using AnimatedWin2dControls.Controls;

namespace WinUIMusicPlayer.ViewModel.Pages;

public partial class PlayingDetailViewModel
{
    private bool HasWeatherEffects => AppViewModel.IsFogEffectEnabled
        || AppViewModel.IsSnowEffectEnabled || AppViewModel.IsRaindropEffectEnabled;

    public NowPlayingBackgroundMode BackgroundMode
    {
        get
        {
            if (AppViewModel.IsFluidBackgroundEnabled)
                return NowPlayingBackgroundMode.Shader;

            return !string.IsNullOrWhiteSpace(AppViewModel.WindowBackgroundImagePath)
                && (AppViewModel.EnableAdvancedLyricsEffect || HasWeatherEffects)
                ? NowPlayingBackgroundMode.Image
                : NowPlayingBackgroundMode.Transparent;
        }
    }

    public bool IsBackgroundActive => BackgroundMode != NowPlayingBackgroundMode.Transparent || HasWeatherEffects;

    public bool IsLyricsActive => !AppViewModel.EnableAdvancedLyricsEffect || !IsBackgroundActive;

    public bool IsAnimatedTextActive => AppViewModel.IsWin2dAnimatedText;

    // Creation is monotonic for this page's lifetime. Turning a feature off only
    // deactivates its control; x:Load must never tear down a reusable Win2D host.
    public bool IsBackgroundCreated { get; private set => SetProperty(ref field, value); }
    public bool IsLyricsCreated { get; private set => SetProperty(ref field, value); }
    public bool IsAnimatedTextCreated { get; private set => SetProperty(ref field, value); }

    public void RefreshPresentation()
    {
        IsBackgroundCreated |= IsBackgroundActive;
        IsLyricsCreated |= IsLyricsActive;
        IsAnimatedTextCreated |= IsAnimatedTextActive;
        OnPropertyChanged(nameof(BackgroundMode));
        OnPropertyChanged(nameof(IsBackgroundActive));
        OnPropertyChanged(nameof(IsLyricsActive));
        OnPropertyChanged(nameof(IsAnimatedTextActive));
    }
}
