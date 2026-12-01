using System;
using System.ComponentModel;
using AnimatedWin2dControls.Messages;
using Microsoft.UI.Dispatching;
using Microsoft.Extensions.Logging;
using Windows.UI;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.State;
namespace WinUIMusicPlayer.Services;

/// <summary>歌词渲染设置的广播与合并；不持有页面或兼容 ViewModel。</summary>
public sealed partial class LyricsPresentationService(AppState state, ILogger<LyricsPresentationService> logger,
    LyricsColorFeedbackStore feedbackStore) : IDisposable
{
    private readonly LyricsColorFeedbackStore _feedbackStore = feedbackStore;
    private bool _disposed, _started;
    private ulong _trackColorSeed = (ulong)Random.Shared.NextInt64();
    private LyricsColorMatch? _previousTrackMatch;
    private LyricsColorMatch? _trackMatch;
    private bool NeedsAutomaticColor => state.Preferences.IsLyricsAutoColorEnabled ||
        state.Preferences.Lyrics.DesktopLyricsAppearance.AutoColor;
    private void PlaybackChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed || e.PropertyName != nameof(state.Playback.CurrentPlayingMusic)) return;
        ResetFeedbackContext();
        _previousTrackMatch = _trackMatch;
        _trackMatch = null;
        _trackColorSeed = (ulong)Random.Shared.NextInt64();
        if (NeedsAutomaticColor) SendLyricsSettings();
    }
    public async System.Threading.Tasks.Task StartAsync(System.Threading.CancellationToken cancellationToken)
    {
        if (_started || _disposed) return;
        await _feedbackStore.InitializeAsync(cancellationToken);
        if (_disposed || cancellationToken.IsCancellationRequested) return;
        _started = true;
        _desktopAutoColor = state.Preferences.Lyrics.DesktopLyricsAppearance.AutoColor;
        state.Presentation.PropertyChanged += PresentationChanged;
        state.Preferences.PropertyChanged += BackgroundChanged;
        state.Playback.PropertyChanged += PlaybackChanged;
        LyricsSyncRequestBus.Requested += SendFullLyricsSync;
        if (NeedsAutomaticColor) SendLyricsSettings();
    }
    private void PresentationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName == nameof(state.Presentation.UILyrics)) UILyricsBus.Publish(state.Presentation.UILyrics);
        else if (e.PropertyName == nameof(state.Presentation.LyricPagePalette) && NeedsAutomaticColor) SendLyricsSettings();
    }
    private bool _desktopAutoColor;

    private void BackgroundChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricsPreferencesState.DesktopLyricsAppearance))
        {
            bool enabled = state.Preferences.Lyrics.DesktopLyricsAppearance.AutoColor;
            if (enabled == _desktopAutoColor) return;
            _desktopAutoColor = enabled;
            if (enabled && !state.Preferences.IsLyricsAutoColorEnabled) SendLyricsSettings();
            return;
        }
        if (e.PropertyName == nameof(state.Preferences.IsLyricsAutoColorEnabled))
        {
            ResetFeedbackContext();
            SendLyricsSettings();
            return;
        }
        if (NeedsAutomaticColor && e.PropertyName is
            nameof(state.Preferences.IsFluidBackgroundEnabled) or nameof(state.Preferences.BackgroundShader) or
            nameof(state.Preferences.UseImageDominantTheme) or nameof(state.Preferences.WindowBackgroundImagePath))
            SendLyricsSettings();
    }
    private void SendFullLyricsSync()
    {
        if (_disposed) return;
        CancelPending();
        SendLyricsSettings();
        SendLyricsFontSize();
        IsPlayingBus.Publish(state.Playback.IsPlaying);
        TimeProgressBus.Publish((long)state.Playback.CurrentPlayingTime.TotalMilliseconds);
        OffsetMsBus.Publish(state.Playback.CurrentPlayingMusic?.LyricsOffsetMs ?? 0);
        // Replay the empty snapshot as well. New lyric controls must clear their
        // renderer and empty-state UI even when the current track has no lyrics.
        UILyricsBus.Publish(state.Presentation.UILyrics);
    }
    private DispatcherQueueTimer? _settingsDebounceTimer;

    public void ScheduleSettingsBroadcast()
    {
        if (_disposed || !state.Lifecycle.IsReady) return;
        if (_settingsDebounceTimer is null)
        {
            _settingsDebounceTimer = App.MainWindow.DispatcherQueue.CreateTimer();
            _settingsDebounceTimer.Interval = TimeSpan.FromMilliseconds(1000);
            _settingsDebounceTimer.IsRepeating = false;
            _settingsDebounceTimer.Tick += Tick;
        }
        _settingsDebounceTimer.Start();
    }

    private void Tick(DispatcherQueueTimer sender, object args) => SendLyricsSettings();
    public void SendLyricsSettings()
    {
        if (_disposed) return;

        string fontFamilyName = state.Preferences.EffectiveLyricsFontFamilyName;
        var color = state.Preferences.LyricsCustomColor;
        if (NeedsAutomaticColor)
        {
            var backgrounds = LyricsColorMatcher.GetBackgrounds(state.Presentation.LyricPagePalette, state.Preferences);
            UpdateFeedbackContext(LyricsColorMatcher.GetBackgroundMode(state.Preferences), LyricsColorPalette.CaptureBackground(backgrounds));
            var votes = _feedbackStore.GetVotes(_feedbackMode, _feedbackBackground);
            var match = LyricsColorMatcher.Match(state.Presentation.LyricPagePalette,
                state.Preferences, _trackColorSeed, _previousTrackMatch, votes, backgrounds);
            if (_pinnedFeedbackColor is uint pinned && LyricsColorPalette.IsApprovedColor(pinned) &&
                (votes is null || !votes.TryGetValue(pinned, out int vote) || vote >= 0))
                match = LyricsColorPalette.WithFeedbackColor(match, pinned, backgrounds);
            if (match.CandidatesExhausted && _trackMatch is { } displayed)
                match = match with { Rgb = displayed.Rgb, SelectedRgb = displayed.SelectedRgb };
            if (_trackMatch != match)
                logger.LogInformation("Automatic lyric color: Palette={Palette}; Selected=#{SelectedRgb:X6}; Applied=#{Rgb:X6}; Contrast={Contrast:F2}; Pools={PoolCount}; Unmatched={Unmatched}; Distance={Distance:F3}; ContrastReference={ContrastReference}; PersonalPool={PersonalPool}; Exhausted={Exhausted}",
                    match.PaletteName, match.SelectedRgb, match.Rgb, match.MinimumContrast,
                    match.PoolCount, match.UnmatchedBackground, match.NearestDistance,
                    match.UsesAverageBackground ? "linear-average" : "palette-minimum", match.FromLikedPool, match.CandidatesExhausted);
            _trackMatch = match;
            if (!match.CandidatesExhausted)
                state.Presentation.LyricsAutomaticColor = Color.FromArgb(255, (byte)(match.Rgb >> 16), (byte)(match.Rgb >> 8), (byte)match.Rgb);
            if (state.Preferences.IsLyricsAutoColorEnabled)
                color = state.Presentation.LyricsAutomaticColor;
        }
        PublishFeedbackState();
        AnimatedWin2dControls.Messages.LyricsSettingsBus.Publish(new AnimatedWin2dControls.Messages.LyricsSettingsBus.Settings(
            fontFamilyName: fontFamilyName,
            lyricsTextAlignment: state.Preferences.LyricsAlignment,
            isDark: state.Preferences.IsDarkMode,
            scrollSensitivity: 1.0,
            // 固定字号模式不随竖屏放大；保留用户设置，只缩放渲染值。
            lyricsBlurAmount: state.Preferences.LyricsBlurAmount * (state.Preferences.IsPortraitLayout && !state.Preferences.IsGlobalFontSizeEnabled ? 1.6 : 1.0),
            glowAmount: state.Preferences.GlowAmount,
            charFloatAmount: state.Preferences.CharFloatAmount,
            charScaleAmount: state.Preferences.CharScaleAmount,
            longSyllableThreshold: state.Preferences.LongSyllableThreshold,
            isFadeOutEnabled: true,
            isOutOfSightEnabled: true,
            unplayedOpacity: state.Preferences.UnplayedOpacityPercent / 100.0,
            translatedOpacity: state.Preferences.TranslatedOpacityPercent / 100.0,
            strokeWidth: 0.0,
            scrollEasingType: state.Preferences.ScrollEasingType,
            scrollEasingMode: state.Preferences.ScrollEasingMode,
            playingLineTopOffset: state.Preferences.PlayingLineTopOffsetPercent / 100.0,
            targetFrameRate: state.Preferences.TargetFrameRate,
            isCustomColorEnabled: true,
            lyricsCustomColor: color,
            fontWeight: state.Preferences.LyricsFontWeight,
            showTranslation: state.Preferences.IsLyricsTranslationEnabled,
            showPronunciation: state.Preferences.IsLyricsPronunciationEnabled));
    }

    public void SendLyricsFontSize()
    {
        double fontSize = state.Preferences.IsGlobalFontSizeEnabled ? state.Preferences.GlobalFontSize : state.Preferences.LyricsFontSize;
        AnimatedWin2dControls.Messages.LyricsFontSizeBus.Publish(fontSize);
    }

    public void CancelPending() => _settingsDebounceTimer?.Stop();
    public void Dispose()
    {
        _disposed = true;
        state.Presentation.PropertyChanged -= PresentationChanged;
        state.Preferences.PropertyChanged -= BackgroundChanged;
        state.Playback.PropertyChanged -= PlaybackChanged;
        LyricsSyncRequestBus.Requested -= SendFullLyricsSync;
        CancelPending();
        if (_settingsDebounceTimer is not null) _settingsDebounceTimer.Tick -= Tick;
        StopFeedbackPulse();
        if (_feedbackPulseTimer is not null) _feedbackPulseTimer.Tick -= FeedbackPulseExpired;
    }
}
