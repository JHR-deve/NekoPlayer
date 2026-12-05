using Microsoft.UI.Xaml;
using Microsoft.Extensions.DependencyInjection;
using System.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Threading.Tasks;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.View;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services;

/// <summary>浏览交互的视图边界；不缓存页面。延迟取得应用级外壳，避免其构造链与浏览 VM 循环依赖。</summary>
public sealed class LibraryNavigationService(Func<MainPage> getShell, ILogger<LibraryNavigationService> logger)
{
    public void ShowSongDetails(Music music, FrameworkElement? sourceCover = null, FrameworkElement? sourceTitle = null, int playlistEntryId = 0)
        => getShell().ShowMusicDetails(new MusicDetailsRequest(music, AppData.CurrentPage, PlaylistEntryId: playlistEntryId), sourceCover, sourceTitle);
    public void CloseSongDetails() => getShell().CloseMusicDetails();

    public void ShowPlayingDetail() => getShell().NavigateToPlayingDetailPage();

    public async Task ShowEqualizerAsync()
    {
        var shell = getShell();
        await shell.EqualizerDialog.ShowThemedAsync(shell.XamlRoot);
    }

    internal bool IsMusicBrowseActive => getShell().CurrentLibraryPage is not null;

    public void NavigatePage(Type pageType, object? parameter = null, NavigationTransitionInfo? transition = null)
        => getShell().CurrentLibraryPage?.NavigatePage(pageType, parameter, transition);

    public void ShowSources() => getShell().ShowSourcesPage();

    public async Task ShowNeteasePlaylistAsync(int sourceId, long playlistId)
    {
        var folders = await App.Services.GetRequiredService<Netease.NeteaseLibraryService>().GetPlaylistFoldersAsync();
        var location = folders.FirstOrDefault(folder => folder.SourceId == sourceId && folder.NeteasePlaylistId == playlistId);
        if (location is null) return;
        var app = App.Services.GetRequiredService<ViewModel.AppViewModel>();
        app.State.Browse.SourceFilterId = -1;
        await getShell().ShowFolderLocationAsync(location);
    }

    public async Task ShowKugouPlaylistAsync(int sourceId, string globalCollectionId)
    {
        var folders = await App.Services.GetRequiredService<Kugou.KugouLibraryService>().GetPlaylistFoldersAsync();
        var location = folders.FirstOrDefault(folder => folder.SourceId == sourceId
            && string.Equals(folder.CloudPlaylistId, globalCollectionId, StringComparison.Ordinal));
        if (location is null) return;
        var app = App.Services.GetRequiredService<ViewModel.AppViewModel>();
        app.State.Browse.SourceFilterId = -1;
        await getShell().ShowFolderLocationAsync(location);
    }

    public void ShowFolders() => getShell().NavigateToFoldersPage();

    internal async Task LocateCurrentTrackAsync()
    {
        try { await getShell().LocateCurrentTrackAsync(); }
        catch (Exception exception) { logger.LogWarning(exception, "定位当前播放曲目失败"); }
    }

    public void ShowNeteaseCacheFolder() => getShell().NavigateToNeteaseCacheFolder();

    public void Back() => getShell().CurrentLibraryPage?.BackButton();

    public void SelectAlbum(string album)
    {
        var shell = getShell();
        shell.NavigateToMusicBrowsePage();
        shell.CurrentLibraryPage?.SelectBarAlbum(album);
    }

    public async Task SelectArtistAsync(string artist)
    {
        if (string.IsNullOrWhiteSpace(artist)) return;
        try
        {
            var shell = getShell();
            var names = ArtistHelper.GetArtistNames(artist);
            if (names.Length > 1)
            {
                if (shell.XamlRoot is null) return;
                artist = await DialogHelper.ShowArtistPickerAsync(shell.XamlRoot, names) ?? string.Empty;
                if (artist.Length == 0) return;
            }
            shell.NavigateToMusicBrowsePage();
            shell.CurrentLibraryPage?.SelectBarArtist(artist);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "打开艺术家页面失败");
        }
    }

    public Task<bool> ConfirmDeleteFromDiskAsync()
        => DialogHelper.ShowConfirmAsync(getShell().XamlRoot, "AreUSureDeleteFromDisk");
}
