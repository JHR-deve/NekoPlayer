using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Helper.Animations;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.ViewModel;
using WinUIMusicPlayer.Utils;
using ZLinq;

namespace WinUIMusicPlayer.View;

/// <summary>主外壳拥有的详情展示、返回状态与跨链导航，集中管理导航交接及迟到请求。</summary>
public sealed partial class MainPage
{
    private MusicDetailsRequest? _pendingMusicDetails;
    private bool _returnPlayingAfterDetails;
    private bool _backBeforeMusicDetails;
    private string? _searchReturnSidebarTag;
    private int _trackLocationRevision;
    private readonly MusicDetailsPresenter _detailsPresenter;

    private void DismissMusicDetailsForNavigation()
    {
        _pendingMusicDetails = null;
        _returnPlayingAfterDetails = false;
        if (!_detailsPresenter.IsOpen) return;
        _detailsPresenter.Dismiss();
        // 先还原来源状态，随后目标页的导航负责发布自己的返回可用性。
        ViewModel.AppViewModel.IsBackBtnEnable = _backBeforeMusicDetails;
    }

    private void NavigateTo(Type pageType, bool keepBackEntry = false)
    {
        DismissMusicDetailsForNavigation();
        WinUIMusicPlayer.Services.UiLayoutDiagnostics.SetContext(pageType.FullName ?? pageType.Name);
        long start = Stopwatch.GetTimestamp();
        MainFrame.Navigate(pageType, null, new SuppressNavigationTransitionInfo());
        PageEntrance.Play(MainFrame);
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (elapsed >= 50)
            App.GetLogger<MainPage>().LogInformation("Page navigation to {Page} took {ElapsedMs:F1} ms on the UI thread", pageType.Name, elapsed);
        if (MainFrame.Content is PlayListPage playlist)
            ViewModel.AppViewModel.IsBackBtnEnable = playlist.ViewModel.IsInDetailMode;
        if (!keepBackEntry) MainFrame.BackStack.Clear();
    }

    internal Task SearchMusicAsync(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || !ViewModel.AppViewModel.CanPublishState) return Task.CompletedTask;
        if (MainFrame.Content is not GlobalMusicSearchPage)
        {
            _searchReturnSidebarTag = (SidebarNavList.SelectedItem as ListViewItem)?.Tag as string;
            SidebarNavList.SelectedItem = null;
            NavigateTo(typeof(GlobalMusicSearchPage), keepBackEntry: true);
        }
        return ViewModel.GlobalSearch.SearchAsync(query);
    }

    private void BackFromSearch()
    {
        if (!MainFrame.CanGoBack)
        {
            NavigateToMusicBrowsePage();
            return;
        }
        var tag = _searchReturnSidebarTag;
        _searchReturnSidebarTag = null;
        MainFrame.GoBack(new SuppressNavigationTransitionInfo());
        PageEntrance.Play(MainFrame);
        if (tag is not null) SelectSidebarNavByTag(tag);
    }

    internal void ShowSourcesPage()
    {
        SelectSidebarNavByTag("AddFolder");
        NavigateBySidebarTag("AddFolder");
    }

    public void NavigateToFoldersPage()
    {
        DismissMusicDetailsForNavigation();
        SelectSidebarNavByTag("Folders");
        if (MainFrame.Content is not FolderBrowsePage)
            NavigateTo(typeof(FolderBrowsePage));
    }

    internal async Task ShowFolderLocationAsync(FolderLocation location)
    {
        NavigateToFoldersPage();
        if (MainFrame.Content is FolderBrowsePage page) await page.LocateFolderAsync(location);
    }

    internal async Task LocateCurrentTrackAsync()
    {
        var app = ViewModel.AppViewModel;
        if (!app.CanPublishState || app.SelectedPlaybackMusic is not { IsDetached: false } music) return;
        int revision = ++_trackLocationRevision;
        var page = MainFrame.Content;
        var playlist = FindPlayingPlaylist(app);
        var folders = App.Services.GetRequiredService<FolderViewModel>();
        var folder = playlist is null ? await folders.FindTrackLocationAsync(music, app.State.Queue.FolderPath(app.SelectedQueueEntryId)) : null;
        if (revision != _trackLocationRevision || MainFrame.Content != page ||
            !app.CanPublishState || !ReferenceEquals(app.SelectedPlaybackMusic, music)) return;
        if (playlist is null && folder is null)
        {
            app.InfoBarTitle = ToolUtils.GetString("FolderBrowserTitle");
            app.InfoBarMessage = ToolUtils.GetString("LocateTrackOutsideLibrary");
            app.InfoBarIsOpen = true;
            return;
        }

        if (!string.IsNullOrEmpty(app.SearchText) && !LibraryProjectionService.MusicMatchesSearch(music, app.SearchText))
            app.SearchText = "";
        if (!LibraryQueries.MatchesSource(music, app.State.Browse.SourceFilterId))
            app.State.Browse.SourceFilterId = -1;

        if (playlist is not null)
        {
            SelectSidebarNavByTag("PlayLists");
            if (MainFrame.Content is not PlayListPage)
                NavigateTo(typeof(PlayListPage));
            if (MainFrame.Content is PlayListPage lists) await lists.LocateTrackAsync(playlist, music);
            return;
        }

        NavigateToFoldersPage();
        if (MainFrame.Content is FolderBrowsePage browse) await browse.LocateTrackAsync(folder!, music);
    }

    private static PlayList? FindPlayingPlaylist(AppViewModel app)
    {
        int playlistEntry = app.State.Queue.PlaylistEntry(app.SelectedQueueEntryId);
        if (playlistEntry <= 0) return null;
        int playlistId = AppData.AllPlayListMusics.Find(item => item.Id == playlistEntry)?.PlayListId ?? 0;
        return playlistId > 0 ? app.AllPlayList.AsValueEnumerable().FirstOrDefault(list => list.Id == playlistId) : null;
    }

    internal void NavigateToNeteaseCacheFolder()
    {
        var folders = App.Services.GetRequiredService<WinUIMusicPlayer.ViewModel.FolderViewModel>();
        ViewModel.AppViewModel.SearchText = "";
        folders.SelectCacheLocation();
        NavigateToFoldersPage();
    }

    public void NavigateToMusicBrowsePage()
    {
        // 即便主 Frame 已在曲库，底栏仍可能要切换内层 Frame；先释放临时详情及旧返回回调。
        DismissMusicDetailsForNavigation();
        if (MainFrame.Content is not MusicBrowsePage)
        {
            SelectSidebarNavByTag("MusicBrowse");
            NavigateTo(typeof(MusicBrowsePage));
        }
    }

    public void ShowMusicDetails(MusicDetailsRequest request, FrameworkElement? sourceCover = null, FrameworkElement? sourceTitle = null)
    {
        if (!ViewModel.AppViewModel.CanPublishState) return;
        CurrentPlayListTeachingTip.IsOpen = false;
        if (PlayingFrame.Content is PlayingDetailPage playing) playing.CloseQueuePopup();
        if (_isPageTransitioning)
        {
            _pendingMusicDetails = request;
            return;
        }
        if (PlayingFrame.Visibility == Visibility.Visible)
        {
            _returnPlayingAfterDetails = true;
            _pendingMusicDetails = request;
            NavigatebackToMusicBrowsePage();
            return;
        }
        if (!_detailsPresenter.IsOpen) _backBeforeMusicDetails = ViewModel.AppViewModel.IsBackBtnEnable;
        if (!_detailsPresenter.Show(request, sourceCover, sourceTitle))
        {
            ViewModel.AppViewModel.IsBackBtnEnable = _backBeforeMusicDetails;
            if (_returnPlayingAfterDetails)
            {
                _returnPlayingAfterDetails = false;
                NavigateToPlayingDetailPage();
            }
            return;
        }
        ViewModel.AppViewModel.IsBackBtnEnable = true;
    }

    private void OpenPendingDetails()
    {
        if (_pendingMusicDetails is not { } request) return;
        _pendingMusicDetails = null;
        ShowMusicDetails(request);
    }

    public void CloseMusicDetails()
    {
        if (!_detailsPresenter.IsOpen) return;
        bool showPlaying = _returnPlayingAfterDetails;
        _returnPlayingAfterDetails = false;
        _detailsPresenter.Back(() =>
        {
            ViewModel.AppViewModel.IsBackBtnEnable = _backBeforeMusicDetails;
            if (showPlaying) NavigateToPlayingDetailPage();
        });
    }
}
