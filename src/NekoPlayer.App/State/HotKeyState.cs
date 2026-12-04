using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using WinUIMusicPlayer.Helper;

namespace WinUIMusicPlayer.State;

/// <summary>快捷键配置与冲突展示的唯一状态源；不持有原生注册或回调。</summary>
public sealed class HotKeyState : ObservableObject
{
    public List<string> PlayOrPauseShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.PlayOrPauseSong);
    public List<string> NextSongShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.NextSong);
    public List<string> PreviousSongShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.PreviousSong);
    public List<string> VolumeUpShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.VolumeUp);
    public List<string> VolumeDownShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.VolumeDown);
    public List<string> TogglePlayingDetailShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.TogglePlayingDetail);
    public List<string> BackShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.Back);
    public List<string> ShowWindowShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ShowWindow);
    public List<string> ToggleFullScreenShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ToggleFullScreen);
    public List<string> ZoomInShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ZoomIn);
    public List<string> ZoomOutShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ZoomOut);
    public List<string> ResetZoomShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ResetZoom);
    public List<string> ToggleDesktopLyricsShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ToggleDesktopLyrics);
    public List<string> ToggleDesktopLyricsLockShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ToggleDesktopLyricsLock);
    public List<string> ToggleDesktopLyricsKaraokeShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ToggleDesktopLyricsKaraoke);
    public List<string> ResetDesktopLyricsShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultGlobal(ShortcutId.ResetDesktopLyrics);

    public List<string> InAppPlayOrPauseShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.PlayOrPauseSong);
    public List<string> InAppNextSongShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.NextSong);
    public List<string> InAppPreviousSongShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.PreviousSong);
    public List<string> InAppVolumeUpShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.VolumeUp);
    public List<string> InAppVolumeDownShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.VolumeDown);
    public List<string> InAppTogglePlayingDetailShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.TogglePlayingDetail);
    public List<string> InAppBackShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.Back);
    public List<string> InAppShowWindowShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ShowWindow);
    public List<string> InAppToggleFullScreenShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ToggleFullScreen);
    public List<string> InAppZoomInShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ZoomIn);
    public List<string> InAppZoomOutShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ZoomOut);
    public List<string> InAppResetZoomShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ResetZoom);
    public List<string> InAppToggleDesktopLyricsShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ToggleDesktopLyrics);
    public List<string> InAppToggleDesktopLyricsLockShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ToggleDesktopLyricsLock);
    public List<string> InAppToggleDesktopLyricsKaraokeShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ToggleDesktopLyricsKaraoke);
    public List<string> InAppResetDesktopLyricsShortcut { get; set => SetProperty(ref field, value ?? []); } = CreateDefaultInApp(ShortcutId.ResetDesktopLyrics);

    public bool HasGlobalHotKeyConflict { get; internal set => SetProperty(ref field, value); }
    public string GlobalHotKeyConflictTitle { get; internal set => SetProperty(ref field, value); } = string.Empty;
    public bool HasInAppHotKeyConflict { get; internal set => SetProperty(ref field, value); }
    public string InAppHotKeyConflictTitle { get; internal set => SetProperty(ref field, value); } = string.Empty;

    public List<string> GetGlobalShortcut(ShortcutId id) => id switch
    {
        ShortcutId.PlayOrPauseSong => PlayOrPauseShortcut,
        ShortcutId.NextSong => NextSongShortcut,
        ShortcutId.PreviousSong => PreviousSongShortcut,
        ShortcutId.VolumeUp => VolumeUpShortcut,
        ShortcutId.VolumeDown => VolumeDownShortcut,
        ShortcutId.TogglePlayingDetail => TogglePlayingDetailShortcut,
        ShortcutId.Back => BackShortcut,
        ShortcutId.ShowWindow => ShowWindowShortcut,
        ShortcutId.ToggleFullScreen => ToggleFullScreenShortcut,
        ShortcutId.ZoomIn => ZoomInShortcut,
        ShortcutId.ZoomOut => ZoomOutShortcut,
        ShortcutId.ResetZoom => ResetZoomShortcut,
        ShortcutId.ToggleDesktopLyrics => ToggleDesktopLyricsShortcut,
        ShortcutId.ToggleDesktopLyricsLock => ToggleDesktopLyricsLockShortcut,
        ShortcutId.ToggleDesktopLyricsKaraoke => ToggleDesktopLyricsKaraokeShortcut,
        ShortcutId.ResetDesktopLyrics => ResetDesktopLyricsShortcut,
        _ => [],
    };

    public List<string> GetInAppShortcut(ShortcutId id) => id switch
    {
        ShortcutId.PlayOrPauseSong => InAppPlayOrPauseShortcut,
        ShortcutId.NextSong => InAppNextSongShortcut,
        ShortcutId.PreviousSong => InAppPreviousSongShortcut,
        ShortcutId.VolumeUp => InAppVolumeUpShortcut,
        ShortcutId.VolumeDown => InAppVolumeDownShortcut,
        ShortcutId.TogglePlayingDetail => InAppTogglePlayingDetailShortcut,
        ShortcutId.Back => InAppBackShortcut,
        ShortcutId.ShowWindow => InAppShowWindowShortcut,
        ShortcutId.ToggleFullScreen => InAppToggleFullScreenShortcut,
        ShortcutId.ZoomIn => InAppZoomInShortcut,
        ShortcutId.ZoomOut => InAppZoomOutShortcut,
        ShortcutId.ResetZoom => InAppResetZoomShortcut,
        ShortcutId.ToggleDesktopLyrics => InAppToggleDesktopLyricsShortcut,
        ShortcutId.ToggleDesktopLyricsLock => InAppToggleDesktopLyricsLockShortcut,
        ShortcutId.ToggleDesktopLyricsKaraoke => InAppToggleDesktopLyricsKaraokeShortcut,
        ShortcutId.ResetDesktopLyrics => InAppResetDesktopLyricsShortcut,
        _ => [],
    };

    public static List<string> CreateDefaultGlobal(ShortcutId id) => id switch
    {
        ShortcutId.PlayOrPauseSong => ["Ctrl", "Alt", "P"],
        ShortcutId.NextSong => ["Ctrl", "Alt", "Right"],
        ShortcutId.PreviousSong => ["Ctrl", "Alt", "Left"],
        ShortcutId.VolumeUp => ["Ctrl", "Alt", "Up"],
        ShortcutId.VolumeDown => ["Ctrl", "Alt", "Down"],
        ShortcutId.TogglePlayingDetail => ["Ctrl", "Alt", "Q"],
        ShortcutId.Back => ["Ctrl", "Alt", "B"],
        ShortcutId.ShowWindow => ["Ctrl", "Alt", "W"],
        ShortcutId.ToggleFullScreen => ["Ctrl", "Alt", "F"],
        ShortcutId.ZoomIn => ["Alt", "+"],
        ShortcutId.ZoomOut => ["Alt", "-"],
        ShortcutId.ResetZoom => ["Alt", "0"],
        ShortcutId.ToggleDesktopLyrics => ["Ctrl", "Alt", "D"],
        ShortcutId.ToggleDesktopLyricsLock => ["Ctrl", "Alt", "L"],
        ShortcutId.ToggleDesktopLyricsKaraoke => ["Ctrl", "Alt", "K"],
        ShortcutId.ResetDesktopLyrics => ["Ctrl", "Alt", "R"],
        _ => [],
    };

    public static List<string> CreateDefaultInApp(ShortcutId id) => id switch
    {
        ShortcutId.PlayOrPauseSong => ["Space"],
        ShortcutId.NextSong => ["Ctrl", "Right"],
        ShortcutId.PreviousSong => ["Ctrl", "Left"],
        ShortcutId.VolumeUp => ["Ctrl", "Up"],
        ShortcutId.VolumeDown => ["Ctrl", "Down"],
        ShortcutId.TogglePlayingDetail => ["Ctrl", "Q"],
        ShortcutId.Back => ["Ctrl", "B"],
        ShortcutId.ShowWindow => ["Ctrl", "W"],
        ShortcutId.ToggleFullScreen => ["F11"],
        ShortcutId.ZoomIn => ["Ctrl", "+"],
        ShortcutId.ZoomOut => ["Ctrl", "-"],
        ShortcutId.ResetZoom => ["Ctrl", "0"],
        ShortcutId.ToggleDesktopLyrics => ["Ctrl", "D"],
        ShortcutId.ToggleDesktopLyricsLock => ["Ctrl", "L"],
        ShortcutId.ToggleDesktopLyricsKaraoke => ["Ctrl", "K"],
        ShortcutId.ResetDesktopLyrics => ["Ctrl", "R"],
        _ => [],
    };
}
