using CommunityToolkit.Mvvm.ComponentModel;
using System;
using Windows.UI;
using AnimatedWin2dControls.Controls.AnimatedLyricsLineControl.Advance;
using Microsoft.UI.Xaml;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Utils;
using AnimatedWin2dControls.Controls.AnimatedTextBlock.Enums;

namespace WinUIMusicPlayer.State;

/// <summary>General 领域偏好的可观察状态；不执行 I/O 或启动后台任务。</summary>
public sealed class GeneralPreferencesState : ObservableObject
{
    public string DefaultEntryComboBoxTag { get; set => SetProperty(ref field, value); } = "Home";
    public string DefaultPlayListComboBoxTag { get; set => SetProperty(ref field, value); } = "song";
    public bool IsFolderWatchEnabled { get; set => SetProperty(ref field, value); } = true;
    public string ArtistSplitSymbols { get; set => SetProperty(ref field, value); } = AppSettings.ArtistSplitSymbols;
    public bool IsAutoCoverEnabled { get; set => SetProperty(ref field, value); } = true;
    public bool IsRunningBackend { get; set => SetProperty(ref field, value); } = true;
    public string MusicCoverCache { get; set => SetProperty(ref field, value); }
    public string NeteaseCacheFolder
    {
        get;
        set => SetProperty(ref field, Helper.AppPaths.NormalizeCacheDirectory(value));
    } = Helper.AppPaths.DefaultNeteaseCache;
    public string[] NeteaseCacheLocations { get; set => SetProperty(ref field, value ?? []); } = [];
    public string NeteaseCacheFormat
    {
        get;
        set => SetProperty(ref field, NeteaseCacheFormats.IsSupported(value) ? value : "mp4");
    } = "mp4";
    public string NeteaseCacheQuality
    {
        get;
        set => SetProperty(ref field, value is "hires" or "lossless" or "exhigh" or "standard" ? value : "highest");
    } = "highest";
    public string OnlinePlaybackQuality
    {
        get;
        set => SetProperty(ref field, value is "hires" or "lossless" or "exhigh" or "standard" ? value : "highest");
    } = "highest";
    public string HomeActivePlatform
    {
        get;
        set => SetProperty(ref field, string.Equals(value, "Kugou", System.StringComparison.OrdinalIgnoreCase) ? "Kugou" : "Netease");
    } = "Netease";
    public bool EnableInAppHotKey { get; set => SetProperty(ref field, value); } = true;
    public bool EnableGlobalHotKey { get; set => SetProperty(ref field, value); } = false;
    public bool AutoCheckUpdates { get; set => SetProperty(ref field, value); } = true;
    public string SkippedUpdateVersion { get; set => SetProperty(ref field, value ?? string.Empty); } = string.Empty;
}
