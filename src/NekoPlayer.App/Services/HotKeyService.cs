using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Windows.System;
using WinUIMusicPlayer.State;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.View;
using WinUIMusicPlayer.DesktopLyrics;

namespace WinUIMusicPlayer.Services;

/// <summary>拥有全局热键的原生注册与应用内快捷键分发；动作触发时才解析页面/播放命令，避免启动依赖环。</summary>
public sealed class HotKeyService(AppState state, MusicDatabaseService database, ILogger<HotKeyService> logger) : IDisposable
{
    private static readonly ShortcutId[] AllShortcutIds = Enum.GetValues<ShortcutId>();
    private bool _started, _disposed, _suppressChanged;

    public void Start()
    {
        if (_started || _disposed) return;
        _started = true;
        state.HotKeys.PropertyChanged += Changed;
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (_suppressChanged || !state.Lifecycle.IsReady) return;
        if (e.PropertyName is nameof(HotKeyState.HasGlobalHotKeyConflict)
            or nameof(HotKeyState.GlobalHotKeyConflictTitle)
            or nameof(HotKeyState.HasInAppHotKeyConflict)
            or nameof(HotKeyState.InAppHotKeyConflictTitle))
            return;

        _ = database.SaveSettingAsync();
        if (e.PropertyName is not null && e.PropertyName.StartsWith("InApp", StringComparison.Ordinal))
        {
            UpdateInAppConflicts();
        }
        else
        {
            Refresh();
        }
    }

    private void AdjustVolume(bool increase)
    {
        if (!state.Lifecycle.IsReady) return;

        var volume = state.Playback.Volume;
        var step = volume <= 20 ? 3 : 5;
        var delta = increase ? step : -step;
        state.Playback.Volume = Math.Clamp(volume + delta, 0, 100);
    }

    private void OnGlobalHotKeyConflictsChanged(object? sender, EventArgs e)
    {
        bool any = GlobalHotKeyHook.Conflicts.Count > 0;
        if (state.HotKeys.HasGlobalHotKeyConflict != any)
        {
            state.HotKeys.HasGlobalHotKeyConflict = any;
        }
        if (any)
        {
            string format = ToolUtils.GetString("GlobalHotKeyConflictTitleFormat");
            string list = string.Join(", ", GlobalHotKeyHook.Conflicts.Select(GlobalHotKeyHook.GetDisplayName));
            state.HotKeys.GlobalHotKeyConflictTitle = string.Format(format, list);
        }
        else
        {
            state.HotKeys.GlobalHotKeyConflictTitle = string.Empty;
        }
    }

    public void UpdateInAppConflicts()
    {
        if (_disposed || !state.Preferences.EnableInAppHotKey)
        {
            state.HotKeys.HasInAppHotKeyConflict = false;
            state.HotKeys.InAppHotKeyConflictTitle = string.Empty;
            return;
        }

        var seen = new Dictionary<NormalizedShortcut, ShortcutId>();
        var conflicted = new List<ShortcutId>();
        var conflictedSet = new HashSet<ShortcutId>();

        foreach (var id in AllShortcutIds)
        {
            if (!GlobalHotKeyHook.TryNormalize(state.HotKeys.GetInAppShortcut(id), out var normalized))
                continue;

            if (seen.TryGetValue(normalized, out var existing))
            {
                if (conflictedSet.Add(existing)) conflicted.Add(existing);
                if (conflictedSet.Add(id)) conflicted.Add(id);
            }
            else
            {
                seen[normalized] = id;
            }
        }

        bool any = conflicted.Count > 0;
        state.HotKeys.HasInAppHotKeyConflict = any;
        if (any)
        {
            string format = ToolUtils.GetString("InAppHotKeyConflictTitleFormat");
            string list = string.Join(", ", conflicted.Select(GlobalHotKeyHook.GetDisplayName));
            state.HotKeys.InAppHotKeyConflictTitle = string.Format(format, list);
        }
        else
        {
            state.HotKeys.InAppHotKeyConflictTitle = string.Empty;
        }
    }

    public bool TryHandleInAppKeyDown(bool ctrl, bool shift, bool alt, bool win, VirtualKey key)
    {
        if (_disposed || !state.Lifecycle.IsReady || !state.Preferences.EnableInAppHotKey)
            return false;

        foreach (var id in AllShortcutIds)
        {
            var shortcut = state.HotKeys.GetInAppShortcut(id);
            if (!GlobalHotKeyHook.MatchesKeyDown(shortcut, ctrl, shift, alt, win, key))
                continue;

            // 若全局快捷键已注册同一组合键，交由 WM_HOTKEY 触发以避免重复执行。
            if (state.Preferences.EnableGlobalHotKey && GlobalHotKeyHook.IsRegisteredKeyDown(ctrl, shift, alt, win, key))
                return true;

            ExecuteAction(id);
            return true;
        }

        return false;
    }

    private void ExecuteAction(ShortcutId id)
    {
        if (_disposed || !state.Lifecycle.IsReady) return;
        var window = App.MainWindow;

        switch (id)
        {
            case ShortcutId.PlayOrPauseSong:
                App.Services.GetRequiredService<PlaybackCommands>().ToggleCommand.Execute(null);
                break;
            case ShortcutId.NextSong:
                App.Services.GetRequiredService<PlaybackCommands>().NextCommand.Execute(null);
                break;
            case ShortcutId.PreviousSong:
                App.Services.GetRequiredService<PlaybackCommands>().PreviousCommand.Execute(null);
                break;
            case ShortcutId.VolumeUp:
                AdjustVolume(increase: true);
                break;
            case ShortcutId.VolumeDown:
                AdjustVolume(increase: false);
                break;
            case ShortcutId.TogglePlayingDetail:
                if (window is not { Visible: true }) return;
                var mainPage = App.Services.GetRequiredService<MainPage>();
                if (mainPage.IsPlayingDetailVisible)
                    mainPage.NavigatebackToMusicBrowsePage();
                else
                    mainPage.NavigateToPlayingDetailPage();
                break;
            case ShortcutId.Back:
                if (window is not { Visible: true }) return;
                App.Services.GetRequiredService<MainPage>().HandleBackNavigation();
                break;
            case ShortcutId.ShowWindow:
                window?.ToggleShowHide();
                break;
            case ShortcutId.ToggleFullScreen:
                if (window is not { Visible: true }) return;
                state.Shell.IsFullScreen = !state.Shell.IsFullScreen;
                break;
            case ShortcutId.ZoomIn:
                if (window is not { Visible: true }) return;
                App.Services.GetRequiredService<ViewModel.AppViewModel>().AdjustUiZoom(0.10);
                break;
            case ShortcutId.ZoomOut:
                if (window is not { Visible: true }) return;
                App.Services.GetRequiredService<ViewModel.AppViewModel>().AdjustUiZoom(-0.10);
                break;
            case ShortcutId.ResetZoom:
                if (window is not { Visible: true }) return;
                App.Services.GetRequiredService<ViewModel.AppViewModel>().ResetUiZoom();
                break;
            case ShortcutId.ToggleDesktopLyrics:
                var toggleLyrics = App.Services.GetRequiredService<DesktopLyricsViewModel>();
                toggleLyrics.IsEnabled = !toggleLyrics.IsEnabled;
                break;
            case ShortcutId.ToggleDesktopLyricsLock:
                var lockLyrics = App.Services.GetRequiredService<DesktopLyricsViewModel>();
                lockLyrics.IsLocked = !lockLyrics.IsLocked;
                break;
            case ShortcutId.ToggleDesktopLyricsKaraoke:
                var karaokeLyrics = App.Services.GetRequiredService<DesktopLyricsViewModel>();
                karaokeLyrics.IsKaraokeEnabled = !karaokeLyrics.IsKaraokeEnabled;
                break;
            case ShortcutId.ResetDesktopLyrics:
                DesktopLyricsManager.ResetWindowBounds();
                break;
        }
    }

    public void Refresh()
    {
        if (_disposed || state.Lifecycle.Phase == AppPhase.Stopping) return;
        Start();
        UpdateInAppConflicts();

        var window = App.MainWindow;
        if (window is null) return;

        GlobalHotKeyHook.ConflictsChanged -= OnGlobalHotKeyConflictsChanged;
        GlobalHotKeyHook.ConflictsChanged += OnGlobalHotKeyConflictsChanged;
        GlobalHotKeyHook.ClearAll(window);

        if (!state.Preferences.EnableGlobalHotKey) return;

        foreach (var id in AllShortcutIds)
        {
            var capturedId = id;
            GlobalHotKeyHook.UpdateHotKey(window, capturedId, state.HotKeys.GetGlobalShortcut(capturedId), () => ExecuteAction(capturedId));
        }
    }

    public void ResetInAppShortcuts()
    {
        if (_disposed) return;
        try
        {
            _suppressChanged = true;
            state.HotKeys.InAppPlayOrPauseShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.PlayOrPauseSong);
            state.HotKeys.InAppNextSongShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.NextSong);
            state.HotKeys.InAppPreviousSongShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.PreviousSong);
            state.HotKeys.InAppVolumeUpShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.VolumeUp);
            state.HotKeys.InAppVolumeDownShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.VolumeDown);
            state.HotKeys.InAppTogglePlayingDetailShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.TogglePlayingDetail);
            state.HotKeys.InAppBackShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.Back);
            state.HotKeys.InAppShowWindowShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ShowWindow);
            state.HotKeys.InAppToggleFullScreenShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ToggleFullScreen);
            state.HotKeys.InAppZoomInShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ZoomIn);
            state.HotKeys.InAppZoomOutShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ZoomOut);
            state.HotKeys.InAppResetZoomShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ResetZoom);
            state.HotKeys.InAppToggleDesktopLyricsShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ToggleDesktopLyrics);
            state.HotKeys.InAppToggleDesktopLyricsLockShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ToggleDesktopLyricsLock);
            state.HotKeys.InAppToggleDesktopLyricsKaraokeShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ToggleDesktopLyricsKaraoke);
            state.HotKeys.InAppResetDesktopLyricsShortcut = HotKeyState.CreateDefaultInApp(ShortcutId.ResetDesktopLyrics);
        }
        finally
        {
            _suppressChanged = false;
        }

        UpdateInAppConflicts();
        if (state.Lifecycle.IsReady) _ = database.SaveSettingAsync();
    }

    public void ResetGlobalShortcuts()
    {
        if (_disposed) return;
        try
        {
            _suppressChanged = true;
            state.HotKeys.PlayOrPauseShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.PlayOrPauseSong);
            state.HotKeys.NextSongShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.NextSong);
            state.HotKeys.PreviousSongShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.PreviousSong);
            state.HotKeys.VolumeUpShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.VolumeUp);
            state.HotKeys.VolumeDownShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.VolumeDown);
            state.HotKeys.TogglePlayingDetailShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.TogglePlayingDetail);
            state.HotKeys.BackShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.Back);
            state.HotKeys.ShowWindowShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ShowWindow);
            state.HotKeys.ToggleFullScreenShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ToggleFullScreen);
            state.HotKeys.ZoomInShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ZoomIn);
            state.HotKeys.ZoomOutShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ZoomOut);
            state.HotKeys.ResetZoomShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ResetZoom);
            state.HotKeys.ToggleDesktopLyricsShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ToggleDesktopLyrics);
            state.HotKeys.ToggleDesktopLyricsLockShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ToggleDesktopLyricsLock);
            state.HotKeys.ToggleDesktopLyricsKaraokeShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ToggleDesktopLyricsKaraoke);
            state.HotKeys.ResetDesktopLyricsShortcut = HotKeyState.CreateDefaultGlobal(ShortcutId.ResetDesktopLyrics);
        }
        finally
        {
            _suppressChanged = false;
        }

        Refresh();
        if (state.Lifecycle.IsReady) _ = database.SaveSettingAsync();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        state.HotKeys.PropertyChanged -= Changed;
        GlobalHotKeyHook.ConflictsChanged -= OnGlobalHotKeyConflictsChanged;
        try { if (App.MainWindow is { } window) GlobalHotKeyHook.ClearAll(window); }
        catch (Exception ex) { logger.LogError(ex, "注销全局快捷键失败"); }
    }
}
