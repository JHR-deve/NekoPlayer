using System;
using System.Collections.Generic;
using System.ComponentModel;
using AnimatedWin2dControls.Controls.AnimatedLyricsLineControl;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using WinUIMusicPlayer.DesktopLyrics;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.View.SubView.Settings;

public sealed partial class DesktopLyricsPreview : UserControl
{
    private const double PreviewDurationMs = 6000.0;
    private const double PreviewTickMs = 40.0;

    private readonly DesktopLyricsViewModel _lyrics = App.Services.GetRequiredService<DesktopLyricsViewModel>();
    private readonly List<LyricLine> _sample;
    private readonly RectangleGeometry _clip = new();
    private IDesktopLyricsRenderer? _renderer;
    private DispatcherQueueTimer? _playbackTimer;
    private bool _isPlayingPreview;
    private bool _updatingProgressFromTimer;

    public DesktopLyricsPreview()
    {
        InitializeComponent();
        _sample =
        [
            SampleLine(0, "DesktopLyricsPreviewLine1", ToolUtils.GetString("DesktopLyricsPreviewTranslation"), "La la la"),
            SampleLine(3000, "DesktopLyricsPreviewLine2", "", ""),
        ];
        StageGrid.Clip = _clip;
    }

    private static LyricLine SampleLine(int start, string key, string translation, string pronunciation)
    {
        string[] words = ToolUtils.GetString(key).Split('|');
        double duration = 3000.0 / words.Length;
        var line = new LyricLine
        {
            StartMs = start,
            EndMs = start + 3000,
            TransLateText = translation,
            PronunciationText = pronunciation,
        };
        for (int index = 0; index < words.Length; index++)
            line.Words.Add(new LyricWord { Word = words[index], StartMs = start + index * duration, DurationMs = duration });
        return line;
    }

    private void Preview_Loaded(object sender, RoutedEventArgs e)
    {
        _lyrics.PropertyChanged += LyricsChanged;
        _lyrics.State.Preferences.PropertyChanged += PreferencesChanged;
        ApplyPreview();
    }

    private void Preview_Unloaded(object sender, RoutedEventArgs e)
    {
        StopPreviewPlayback();
        _lyrics.PropertyChanged -= LyricsChanged;
        _lyrics.State.Preferences.PropertyChanged -= PreferencesChanged;
        ReleaseRenderer();
    }

    private void LyricsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DesktopLyricsViewModel.Style) or nameof(DesktopLyricsViewModel.Mode))
            ApplyPreview();
    }

    private void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(_lyrics.State.Preferences.DesktopLyricsTaskbarLyricsWidth) && !_lyrics.IsFloatingMode)
            ApplyPreview();
    }

    private void ApplyPreview()
    {
        var mode = _lyrics.Mode;
        var style = _lyrics.GetStyle(mode);
        bool taskbar = mode == DesktopLyricsMode.Taskbar;
        Stage.Height = taskbar
            ? Math.Clamp(TaskbarDesktopLyricsHost.GetPrimaryTaskbarHeightDip(), 44, 96)
            : style.Vertical ? 300 : style.TwoLines ? 182 : 132;
        PreviewLayout.MaxWidth = taskbar
            ? Math.Max(360, 130 + _lyrics.State.Preferences.DesktopLyricsTaskbarLyricsWidth)
            : style.Vertical
                ? 420
                : double.PositiveInfinity;
        PreviewLayout.HorizontalAlignment = taskbar || style.Vertical
            ? HorizontalAlignment.Left
            : HorizontalAlignment.Stretch;
        TaskbarPreviewMedia.Visibility = taskbar ? Visibility.Visible : Visibility.Collapsed;
        bool canvas = style.UsesCanvas(mode);
        if (_renderer is null || (_renderer is CanvasLyricsRenderer) != canvas)
        {
            ReleaseRenderer();
            _renderer = canvas ? new CanvasLyricsRenderer(frameRate: 30) : new TextBlockLyricsRenderer();
            _renderer.SetStyle(style);
            _renderer.SetLyrics(_sample);
            _renderer.SetIsPlaying(_isPlayingPreview);
            RenderHost.Content = _renderer.Content;
        }
        else
        {
            _renderer.SetStyle(style);
        }
        _renderer.SetPlaybackTime((long)PreviewProgress.Value);
    }

    private void ReleaseRenderer()
    {
        RenderHost.Content = null;
        _renderer?.Dispose();
        _renderer = null;
    }

    private void PreviewPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPlayingPreview) StopPreviewPlayback();
        else StartPreviewPlayback();
    }

    private void StartPreviewPlayback()
    {
        _isPlayingPreview = true;
        PreviewPlayIcon.Glyph = BindUtils.PreviewPlayPauseGlyph(true);
        _renderer?.SetIsPlaying(true);
        if (_playbackTimer is null)
        {
            _playbackTimer = DispatcherQueue.CreateTimer();
            _playbackTimer.Interval = TimeSpan.FromMilliseconds(PreviewTickMs);
            _playbackTimer.Tick += OnPreviewTimerTick;
        }
        _playbackTimer.Start();
    }

    private void StopPreviewPlayback()
    {
        _isPlayingPreview = false;
        _playbackTimer?.Stop();
        PreviewPlayIcon.Glyph = BindUtils.PreviewPlayPauseGlyph(false);
        _renderer?.SetIsPlaying(false);
    }

    private void OnPreviewTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (!_isPlayingPreview)
        {
            sender.Stop();
            return;
        }
        double next = PreviewProgress.Value + PreviewTickMs;
        if (next > PreviewDurationMs) next = 0;
        _updatingProgressFromTimer = true;
        try
        {
            PreviewProgress.Value = next;
        }
        finally
        {
            _updatingProgressFromTimer = false;
        }
        _renderer?.SetPlaybackTime((long)next);
    }

    private void PreviewProgress_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_updatingProgressFromTimer) return;
        _renderer?.SetPlaybackTime((long)e.NewValue);
    }

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e)
        => _clip.Rect = new Rect(0, 0, StageGrid.ActualWidth, StageGrid.ActualHeight);
}
