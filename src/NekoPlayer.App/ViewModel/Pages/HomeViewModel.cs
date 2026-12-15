using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Imaging;
using NekoPlayer.Sources.Kugou.Api;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using NeteaseCatalogApi = NekoPlayer.Sources.Netease.Api.CatalogApi;
using NeteaseDiscoveryApi = NekoPlayer.Sources.Netease.Api.DiscoveryApi;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public sealed class HomePlaylistItem
{
    internal DiscoveryPlaylist? NeteaseData { get; }
    internal KugouPlaylist? KugouData { get; }
    internal bool IsKugou => KugouData is not null;
    internal bool IsSearchResult { get; }
    public string UniqueId { get; }
    public string Title { get; }
    public string Count { get; }
    public BitmapImage? Cover { get; }
    public ICommand CollectCommand { get; }
    public ICommand PlayCommand { get; }

    public HomePlaylistItem(DiscoveryPlaylist data, ICommand collect, ICommand play, bool isSearchResult = false)
    {
        NeteaseData = data;
        IsSearchResult = isSearchResult;
        UniqueId = "netease:" + data.Playlist.Id;
        Title = data.Playlist.Name;
        Count = data.PlayCount >= 100_000_000
            ? string.Format(ToolUtils.GetString("HomeCountLarge"), data.PlayCount / 100_000_000d)
            : data.PlayCount >= 10_000 ? string.Format(ToolUtils.GetString("HomeCountMedium"), data.PlayCount / 10_000d)
            : data.PlayCount.ToString("N0");
        Cover = HomeViewModel.Cover(data.Playlist.CoverUrl);
        CollectCommand = collect;
        PlayCommand = play;
    }

    public HomePlaylistItem(KugouPlaylist data, ICommand collect, ICommand play, bool isSearchResult = false)
    {
        KugouData = data;
        IsSearchResult = isSearchResult;
        UniqueId = "kugou:" + data.GlobalCollectionId;
        Title = data.Name;
        Count = data.TrackCount > 0 ? data.TrackCount.ToString("N0") : "—";
        Cover = HomeViewModel.KugouCover(data.CoverUrl);
        CollectCommand = collect;
        PlayCommand = play;
    }
}

public sealed class HomeBannerItem
{
    internal DiscoveryBanner? NeteaseData { get; }
    internal KugouBanner? KugouData { get; }
    internal bool IsKugou => KugouData is not null;
    public string Title { get; }
    public BitmapImage? Cover { get; }
    public ICommand PlayCommand { get; }

    public HomeBannerItem(DiscoveryBanner data, ICommand play)
    {
        NeteaseData = data;
        Title = data.Title;
        Cover = HomeViewModel.BannerCover(data.ImageUrl);
        PlayCommand = play;
    }

    public HomeBannerItem(KugouBanner data, ICommand play)
    {
        KugouData = data;
        Title = data.Title;
        Cover = HomeViewModel.KugouCover(data.ImageUrl);
        PlayCommand = play;
    }
}

public sealed record HomeTagItem(string Title, ICommand SearchCommand);

public sealed class HomeSongItem(Music music, ICommand play)
{
    internal Music Music => music;
    public string Title => music.Title;
    public string Author => music.Author;
    public string Duration => music.Duration.ToString(@"mm\:ss");
    public ICommand PlayCommand => play;
}

/// <summary>首页多平台会话（方案 A）：支持网易云/酷狗平台切换，右上角账号带平台角标，最近播放聚合全平台+本地。</summary>
public sealed class HomeViewModel : ObservableObject, IDisposable
{
    private static readonly string[] KugouDefaultTags =
    [
        "华语流行", "抖音热歌", "经典老歌", "治愈轻音乐", "欧美流行",
        "说唱电音", "ACG动漫", "民谣吉他", "影视金曲", "运动健身"
    ];

    private sealed record NoticeTarget(int SourceId, long NeteasePlaylistId, string? KugouPlaylistId);

    private readonly AppViewModel _app;
    private readonly MusicDatabaseService _database;
    private readonly NeteaseSourceService _source;
    private readonly NeteaseLibraryService _library;
    private readonly KugouSourceService _kugou;
    private readonly KugouLibraryService _kugouLibrary;
    private readonly RecentPlaybackStore _recentPlayback;
    private readonly PlaybackCoordinator _playback;
    private readonly LibraryNavigationService _navigation;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<HomeViewModel> _logger;
    private readonly NeteaseClient _guest = new(new());
    private CancellationTokenSource? _page, _search, _notice;
    private readonly List<Music> _daily = [], _recent = [];
    private string _loadedContextKey = "";
    private int _searchOffset, _kugouSearchPage = 1, _requestVersion;
    private DateTime _loadedAt;
    private HashSet<string> _previousRecommendationIds = [];
    private int _recommendationTagCursor;
    private const int RecommendationCount = 12;
    private bool _openedDailyThisSession;
    private int _songSectionRevision;
    private NoticeTarget? _noticeTarget;
    private readonly IAsyncRelayCommand<HomePlaylistItem> _collect, _playPlaylist;
    private readonly IAsyncRelayCommand<HomeSongItem> _playSong;
    private readonly IAsyncRelayCommand<HomeBannerItem> _playBanner;
    private readonly IRelayCommand<string> _searchTag;

    public AppViewModel AppViewModel => _app;
    public ObservableCollection<HomeBannerItem> Banners { get; } = [];
    public ObservableCollection<HomePlaylistItem> Recommendations { get; } = [];
    public ObservableCollection<HomePlaylistItem> SearchResults { get; } = [];
    public ObservableCollection<HomeTagItem> Tags { get; } = [];
    public ObservableCollection<HomeSongItem> Songs { get; } = [];

    public string ActivePlatform => _app.State.Preferences.General.HomeActivePlatform;
    public bool IsNeteaseActive => !string.Equals(ActivePlatform, "Kugou", StringComparison.OrdinalIgnoreCase);
    public bool IsKugouActive => string.Equals(ActivePlatform, "Kugou", StringComparison.OrdinalIgnoreCase);
    public BitmapImage ActivePlatformIcon => IsKugouActive ? BindUtils.GetKugouSourceIcon() : BindUtils.GetNeteaseSourceIcon();

    public bool IsLoggedIn { get; private set => SetProperty(ref field, value); }
    public bool IsBusy
    {
        get;
        private set
        {
            if (SetProperty(ref field, value)) RefreshCommand.NotifyCanExecuteChanged();
        }
    }
    public bool IsSearching { get; private set => SetProperty(ref field, value); }
    public bool IsSearchOpen { get; private set => SetProperty(ref field, value); }
    public bool HasMore { get; private set => SetProperty(ref field, value); }
    public string SearchText { get; set => SetProperty(ref field, value); } = "";
    public string Status { get; private set => SetProperty(ref field, value); } = "";
    private bool _noticeIsSearch;
    public string Notice
    {
        get;
        private set { if (SetProperty(ref field, value)) NotifyNoticePlacement(); }
    } = "";
    public bool ShowRecommendationNotice => Notice.Length > 0 && !_noticeIsSearch;
    public bool ShowSearchNotice => Notice.Length > 0 && _noticeIsSearch;
    public bool ShowJump { get; private set => SetProperty(ref field, value); }
    private string _accountAvatarUrl = "";
    public string AccountLabel { get; private set => SetProperty(ref field, value); } = "";
    public string AccountTooltip { get; private set => SetProperty(ref field, value); } = "";
    public BitmapImage? AccountAvatar
    {
        get;
        private set
        {
            if (SetProperty(ref field, value))
                OnPropertyChanged(nameof(HasAccountAvatar));
        }
    }
    public bool HasAccountAvatar => AccountAvatar is not null;
    public string SongsTitle { get; private set => SetProperty(ref field, value); } = "";
    public string Greeting => ToolUtils.GetString(DateTime.Now.Hour < 11 ? "HomeMorning" : DateTime.Now.Hour < 18 ? "HomeAfternoon" : "HomeEvening");

    public IRelayCommand<string> SelectPlatformCommand { get; }
    public IRelayCommand ToggleSearchCommand { get; }
    public IRelayCommand LoginCommand { get; }
    public IAsyncRelayCommand RefreshCommand { get; }
    public IAsyncRelayCommand SearchCommand { get; }
    public IAsyncRelayCommand LoadMoreCommand { get; }
    public IAsyncRelayCommand DailyCommand { get; }
    public IAsyncRelayCommand RadioCommand { get; }
    public IAsyncRelayCommand FavoritesCommand { get; }
    public IAsyncRelayCommand RecentCommand { get; }
    public IAsyncRelayCommand JumpCommand { get; }
    public IAsyncRelayCommand PlayAllCommand { get; }

    public HomeViewModel(
        AppViewModel app,
        MusicDatabaseService database,
        NeteaseSourceService source,
        NeteaseLibraryService library,
        KugouSourceService kugou,
        KugouLibraryService kugouLibrary,
        RecentPlaybackStore recentPlayback,
        PlaybackCoordinator playback,
        LibraryNavigationService navigation,
        ApplicationTasks tasks,
        ILogger<HomeViewModel> logger)
    {
        _app = app;
        _database = database;
        _source = source;
        _library = library;
        _kugou = kugou;
        _kugouLibrary = kugouLibrary;
        _recentPlayback = recentPlayback;
        _playback = playback;
        _navigation = navigation;
        _tasks = tasks;
        _logger = logger;

        SelectPlatformCommand = new RelayCommand<string>(SelectPlatform);
        _collect = new AsyncRelayCommand<HomePlaylistItem>(item => RunAsync(token => CollectAsync(item, token)));
        _playPlaylist = new AsyncRelayCommand<HomePlaylistItem>(item => RunAsync(token => PlayPlaylistAsync(item, token)));
        _playSong = new AsyncRelayCommand<HomeSongItem>(item => RunAsync(token => item is null ? Task.CompletedTask : PlayAsync([item.Music], true, token, continueWithRadio: true)));
        _playBanner = new AsyncRelayCommand<HomeBannerItem>(item => RunAsync(token => PlayBannerAsync(item, token)));
        _searchTag = new RelayCommand<string>(tag => { SearchText = tag ?? ""; IsSearchOpen = true; SearchCommand.Execute(null); });
        ToggleSearchCommand = new RelayCommand(() => IsSearchOpen = !IsSearchOpen);
        LoginCommand = new RelayCommand(_navigation.ShowSources);
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(RefreshRecommendationsAsync), () => !IsBusy);
        SearchCommand = new AsyncRelayCommand(() => SearchAsync(false), AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadMoreCommand = new AsyncRelayCommand(() => SearchAsync(true));
        DailyCommand = new AsyncRelayCommand(() => RunAsync(OpenDailyAsync));
        RadioCommand = new AsyncRelayCommand(() => RunAsync(StartRadioAsync));
        FavoritesCommand = new AsyncRelayCommand(() => RunAsync(OpenFavoritesAsync));
        RecentCommand = new AsyncRelayCommand(() => RunAsync(OpenRecentAsync));
        JumpCommand = new AsyncRelayCommand(JumpToNoticeTargetAsync);
        PlayAllCommand = new AsyncRelayCommand(() => RunAsync(token => PlayAsync(Songs.Select(row => row.Music).ToArray(), true, token)));
    }

    private void SelectPlatform(string? platform)
    {
        string normalized = string.Equals(platform, "Kugou", StringComparison.OrdinalIgnoreCase) ? "Kugou" : "Netease";
        if (string.Equals(ActivePlatform, normalized, StringComparison.OrdinalIgnoreCase))
        {
            NotifyPlatformProperties();
            return;
        }
        _app.State.Preferences.General.HomeActivePlatform = normalized;
        NotifyPlatformProperties();
        if (_page is not null)
        {
            _loadedContextKey = "";
            _loadedAt = default;
            _openedDailyThisSession = false;
            Activate();
        }
    }

    private void NotifyPlatformProperties()
    {
        OnPropertyChanged(nameof(ActivePlatform));
        OnPropertyChanged(nameof(IsNeteaseActive));
        OnPropertyChanged(nameof(IsKugouActive));
        OnPropertyChanged(nameof(ActivePlatformIcon));
    }

    public void Activate()
    {
        Deactivate();
        NotifyPlatformProperties();
        _page = new();
        _ = RunAsync(LoadAsync);
    }

    public void Deactivate()
    {
        _page?.Cancel(); _page?.Dispose(); _page = null;
        _search?.Cancel(); _notice?.Cancel();
        Notice = ""; ShowJump = false; IsBusy = false; IsSearching = false;
    }

    public void Dispose() { Deactivate(); _guest.Dispose(); }

    private Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_page is null) return Task.CompletedTask;
        var page = _page; var pageToken = page.Token;
        return _tasks.RunAsync(async stopping =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(pageToken, stopping);
            try { await action(linked.Token); }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.LogWarning("Home action failed: {ErrorType}", ex.GetType().Name);
                if (ReferenceEquals(_page, page)) Status = ToolUtils.GetString("HomeRequestFailed");
            }
        });
    }

    private async Task<NeteaseDiscoveryApi> ApiAsync(CancellationToken token) => new(await _source.GetDiscoveryClientAsync(_guest, token));
    private async Task<NeteaseCatalogApi> CatalogAsync(CancellationToken token) => new(await _source.GetDiscoveryClientAsync(_guest, token));

    private bool RequireActivePlatformLogin()
    {
        bool loggedIn = IsKugouActive ? _kugou.IsLoggedIn : _source.IsLoggedIn;
        if (loggedIn) return true;
        _navigation.ShowSources();
        return false;
    }

    private string CurrentContextKey() => IsKugouActive
        ? $"Kugou:{_kugou.PrimaryAccountId}:{(_kugou.IsLoggedIn ? 1 : 0)}"
        : $"Netease:{_source.PrimaryAccountId}:{(_source.IsLoggedIn ? 1 : 0)}";

    private void RefreshHeaderAccount()
    {
        if (IsKugouActive)
        {
            IsLoggedIn = _kugou.IsLoggedIn;
            string nick = _kugou.Account?.Nickname ?? "";
            AccountLabel = IsLoggedIn && nick.Length > 0 ? nick : ToolUtils.GetString("HomeLogin");
            AccountTooltip = string.Format(ToolUtils.GetString("HomeAccountFollowing"),
                ToolUtils.GetString("KugouSourceName"), AccountLabel);
            UpdateAccountAvatar(IsLoggedIn ? _kugou.Account?.AvatarUrl : null, isKugou: true);
        }
        else
        {
            IsLoggedIn = _source.IsLoggedIn;
            string nick = _source.Account?.Nickname ?? "";
            AccountLabel = IsLoggedIn && nick.Length > 0 ? nick : ToolUtils.GetString("HomeLogin");
            AccountTooltip = string.Format(ToolUtils.GetString("HomeAccountFollowing"),
                ToolUtils.GetString("NeteaseSourceName"), AccountLabel);
            UpdateAccountAvatar(IsLoggedIn ? _source.Account?.AvatarUrl : null, isKugou: false);
        }
        NotifyPlatformProperties();
    }

    private async Task LoadAsync(CancellationToken token)
    {
        IsBusy = true;
        try
        {
            await Task.WhenAll(
                _source.RefreshOnLoadAsync(token),
                _kugou.RefreshOnLoadAsync(token));
            token.ThrowIfCancellationRequested();

            RefreshHeaderAccount();
            string contextKey = CurrentContextKey();
            int section = _songSectionRevision;

            if (!string.Equals(_loadedContextKey, contextKey, StringComparison.Ordinal))
            {
                Banners.Clear(); Recommendations.Clear(); SearchResults.Clear(); Tags.Clear(); Songs.Clear();
                _daily.Clear(); _recent.Clear(); _loadedAt = default; _loadedContextKey = contextKey;
                _previousRecommendationIds.Clear();
                _recommendationTagCursor = 0;
            }
            if (DateTime.UtcNow - _loadedAt < TimeSpan.FromMinutes(10)) return;
            Status = "";

            if (IsKugouActive)
                await LoadKugouHomeAsync(contextKey, section, token);
            else
                await LoadNeteaseHomeAsync(contextKey, section, token);
        }
        finally { if (!token.IsCancellationRequested) IsBusy = false; }
    }

    private async Task LoadNeteaseHomeAsync(string contextKey, int section, CancellationToken token)
    {
        var api = await ApiAsync(token);
        async Task PublishAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> read, Action<IReadOnlyList<T>> publish)
        {
            var rows = await ReadAsync(read, token);
            token.ThrowIfCancellationRequested();
            if (string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) publish(rows);
        }
        async Task<IReadOnlyList<DiscoveryPlaylist>> ReadRecommendationsAsync(CancellationToken request)
        {
            var rows = await ReadAsync(t => api.GetRecommendedAsync(IsLoggedIn, t), request);
            return rows.Count == 0 && IsLoggedIn ? await ReadAsync(t => api.GetRecommendedAsync(false, t), request) : rows;
        }
        async Task ReadRecentSectionAsync()
        {
            var rows = await ReadRecentAsync(allSources: true);
            token.ThrowIfCancellationRequested();
            if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;
            _recent.Clear(); _recent.AddRange(rows);
            if (_daily.Count == 0 && section == _songSectionRevision) ShowSongs(_recent.Take(5), "HomeRecent");
        }

        await Task.WhenAll(
            PublishAsync(api.GetBannersAsync, rows => Replace(Banners, rows.Select(row => new HomeBannerItem(row, _playBanner)))),
            PublishAsync(api.GetHotTagsAsync, rows => Replace(Tags, rows.Select(tag => new HomeTagItem(tag, _searchTag)))),
            PublishAsync(ReadRecommendationsAsync, rows => PublishNeteaseRecommendations(rows)),
            IsLoggedIn ? PublishAsync(api.GetDailyTracksAsync, rows =>
            {
                _daily.Clear(); _daily.AddRange(ProjectNetease(rows, _source.SourceId));
                if (_daily.Count == 0 || section != _songSectionRevision) return;
                if (!_openedDailyThisSession || SongsTitle == ToolUtils.GetString("HomeDaily"))
                    ShowDailySongs();
                else
                    ShowSongs(_daily.Take(5), "HomeForYou");
            }) : Task.CompletedTask,
            ReadRecentSectionAsync());

        token.ThrowIfCancellationRequested();
        if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;
        _loadedAt = Recommendations.Count > 0 ? DateTime.UtcNow : default;
        if (Recommendations.Count == 0) Status = ToolUtils.GetString("HomeRequestFailed");
    }

    private async Task LoadKugouHomeAsync(string contextKey, int section, CancellationToken token)
    {
        Replace(Tags, KugouDefaultTags.Select(tag => new HomeTagItem(tag, _searchTag)));

        async Task PublishAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> read, Action<IReadOnlyList<T>> publish)
        {
            var rows = await ReadAsync(read, token);
            token.ThrowIfCancellationRequested();
            if (string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) publish(rows);
        }
        async Task ReadRecentSectionAsync()
        {
            var rows = await ReadRecentAsync(allSources: true);
            token.ThrowIfCancellationRequested();
            if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;
            _recent.Clear(); _recent.AddRange(rows);
            if (_daily.Count == 0 && section == _songSectionRevision) ShowSongs(_recent.Take(5), "HomeRecent");
        }

        await Task.WhenAll(
            PublishAsync(_kugou.GetBannersAsync, rows => Replace(Banners, rows.Select(row => new HomeBannerItem(row, _playBanner)))),
            PublishAsync(t => _kugou.GetRecommendedPlaylistsAsync(RecommendationCount, t), rows => PublishKugouRecommendations(rows)),
            PublishAsync(_kugou.GetDailyRecommendAsync, rows =>
            {
                _daily.Clear();
                _daily.AddRange(rows.Select(r => _kugou.ProjectTransientTrack(r)));
                if (_daily.Count == 0 || section != _songSectionRevision) return;
                if (!_openedDailyThisSession || SongsTitle == ToolUtils.GetString("HomeDaily"))
                    ShowDailySongs();
                else
                    ShowSongs(_daily.Take(5), "HomeForYou");
            }),
            ReadRecentSectionAsync());

        token.ThrowIfCancellationRequested();
        if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;
        _loadedAt = Recommendations.Count > 0 ? DateTime.UtcNow : default;
        if (Recommendations.Count == 0) Status = ToolUtils.GetString("HomeRequestFailed");
    }

    private async Task PlayBannerAsync(HomeBannerItem? item, CancellationToken token)
    {
        if (item is null) return;
        if (item.IsKugou && item.KugouData is { } kugouBanner)
        {
            var tracks = await _kugou.GetRankTracksAsync(kugouBanner.RankId, 30, token);
            token.ThrowIfCancellationRequested();
            if (tracks.Count > 0)
                await PlayAsync(tracks.Select(t => _kugou.ProjectTransientTrack(t)).Where(track => track.IsPlayable).Take(1).ToArray(),
                    true, token, continueWithRadio: true);
            return;
        }
        if (item.NeteaseData is { } neteaseBanner && RequireActivePlatformLogin())
        {
            int scope = _source.SourceId;
            var rows = await (await CatalogAsync(token)).GetTracksAsync([neteaseBanner.TargetId], token);
            if (scope == _source.SourceId) await PlayAsync(ProjectNetease(rows, scope), true, token, continueWithRadio: true);
        }
    }

    private async Task OpenDailyAsync(CancellationToken token)
    {
        if (IsKugouActive)
        {
            int revision = ++_songSectionRevision;
            if (_daily.Count == 0)
            {
                var rows = await _kugou.GetDailyRecommendAsync(token);
                token.ThrowIfCancellationRequested();
                if (!IsKugouActive || revision != _songSectionRevision) return;
                _daily.Clear();
                _daily.AddRange(rows.Select(r => _kugou.ProjectTransientTrack(r)));
            }
            ShowDailySongs();
            return;
        }

        if (!RequireActivePlatformLogin()) return;
        int neteaseRev = ++_songSectionRevision;
        int source = _source.SourceId;
        if (_daily.Count == 0)
        {
            var rows = await (await ApiAsync(token)).GetDailyTracksAsync(token);
            token.ThrowIfCancellationRequested();
            if (source != _source.SourceId || neteaseRev != _songSectionRevision) return;
            _daily.Clear();
            _daily.AddRange(ProjectNetease(rows, source));
        }
        ShowDailySongs();
    }

    private async Task StartRadioAsync(CancellationToken token)
    {
        if (IsKugouActive)
        {
            var tracks = await _kugou.GetStyleRadioTracksAsync(token);
            token.ThrowIfCancellationRequested();
            if (tracks.Count > 0)
                await PlayAsync(tracks.Select(t => _kugou.ProjectTransientTrack(t)).ToArray(), true, token);
            return;
        }
        if (!RequireActivePlatformLogin()) return;
        if (await _playback.StartRadioAsync(token) && _app.CanPublishState)
            _navigation.ShowPlayingDetail();
    }

    private async Task OpenFavoritesAsync(CancellationToken token)
    {
        int revision = ++_songSectionRevision;
        if (IsKugouActive)
        {
            if (!_kugou.IsLoggedIn)
            {
                ShowSongs(_app.SongsSource.Where(m => !m.IsRemote && m.IsFavorite).Take(200), "HomeFavorites");
                return;
            }
            var folders = await _kugouLibrary.GetPlaylistFoldersAsync();
            token.ThrowIfCancellationRequested();
            if (!IsKugouActive || revision != _songSectionRevision) return;
            var favFolder = folders.FirstOrDefault(f => f.SourceId == _kugou.SourceId
                && (f.Name.Contains("我喜欢", StringComparison.Ordinal) || f.Name.Contains("收藏", StringComparison.Ordinal)))
                ?? folders.FirstOrDefault(f => f.SourceId == _kugou.SourceId);
            if (favFolder is not null)
            {
                var songs = _app.SongsSource.Where(m => !m.IsDetached && favFolder.Matches(m)).Take(200).ToList();
                ShowSongs(songs, "HomeFavorites");
                return;
            }
            ShowSongs(_app.SongsSource.Where(m => !m.IsDetached && m.SourceId == _kugou.SourceId).Take(200), "HomeFavorites");
            return;
        }

        if (!_source.IsLoggedIn)
        {
            ShowSongs(_app.SongsSource.Where(m => !m.IsRemote && m.IsFavorite).Take(200), "HomeFavorites");
            return;
        }
        int scope = _source.SourceId;
        var rows = await (await ApiAsync(token)).GetLikedTracksAsync(_source.Account!.ProfileUserId, token);
        token.ThrowIfCancellationRequested();
        if (scope == _source.SourceId && revision == _songSectionRevision)
            ShowSongs(ProjectNetease(rows, scope), "HomeFavorites");
    }

    private async Task OpenRecentAsync(CancellationToken token)
    {
        int revision = ++_songSectionRevision;
        var rows = await ReadRecentAsync(allSources: true);
        token.ThrowIfCancellationRequested();
        if (revision != _songSectionRevision) return;
        _recent.Clear(); _recent.AddRange(rows); ShowSongs(_recent, "HomeRecent");
    }

    private async Task RefreshRecommendationsAsync(CancellationToken token)
    {
        if (IsBusy) return;
        IsBusy = true;
        string contextKey = CurrentContextKey();
        var currentIds = Recommendations.Select(item => item.UniqueId).ToHashSet();
        try
        {
            if (IsKugouActive)
            {
                string tag = KugouDefaultTags[_recommendationTagCursor % KugouDefaultTags.Length];
                int page = (_recommendationTagCursor / KugouDefaultTags.Length % 3) + 1;
                _recommendationTagCursor++;
                var rows = await ReadAsync(t => _kugou.SearchPlaylistsAsync(tag, page, RecommendationCount + 6, t), token);
                token.ThrowIfCancellationRequested();
                if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;
                var candidates = rows.Where(r => !currentIds.Contains("kugou:" + r.GlobalCollectionId)).ToArray();
                if (candidates.Length == 0)
                {
                    if (Notice.Length == 0)
                        ShowNotice(ToolUtils.GetString("HomeNoNewPlaylistRecommendations"), null, false, token);
                    return;
                }
                PublishKugouRecommendations(candidates.Take(RecommendationCount));
                _previousRecommendationIds = currentIds;
                return;
            }

            bool personal = _source.IsLoggedIn;
            var api = await ApiAsync(token);
            token.ThrowIfCancellationRequested();
            if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;

            var batches = await Task.WhenAll(
                ReadAsync(t => api.GetRecommendedAsync(personal, t, limit: 36), token),
                ReadRecommendationCategoryAsync(api, token));
            token.ThrowIfCancellationRequested();
            if (!string.Equals(contextKey, CurrentContextKey(), StringComparison.Ordinal)) return;

            var neteaseCandidates = batches.SelectMany(static batch => batch)
                .Where(row => !currentIds.Contains("netease:" + row.Playlist.Id))
                .DistinctBy(static row => row.Playlist.Id)
                .ToArray();
            if (neteaseCandidates.Length == 0)
            {
                if (Notice.Length == 0)
                    ShowNotice(ToolUtils.GetString("HomeNoNewPlaylistRecommendations"), null, false, token);
                return;
            }
            var next = neteaseCandidates.OrderBy(row => _previousRecommendationIds.Contains("netease:" + row.Playlist.Id))
                .Take(RecommendationCount);
            PublishNeteaseRecommendations(next);
            _previousRecommendationIds = currentIds;
        }
        finally { if (!token.IsCancellationRequested) IsBusy = false; }
    }

    private async Task<IReadOnlyList<DiscoveryPlaylist>> ReadRecommendationCategoryAsync(NeteaseDiscoveryApi api, CancellationToken token)
    {
        IReadOnlyList<string> categories = Tags.Count > 0 ? Tags.Select(tag => tag.Title).ToArray()
            : await ReadAsync(api.GetHotTagsAsync, token);
        token.ThrowIfCancellationRequested();
        if (categories.Count == 0) return [];
        int cursor = _recommendationTagCursor;
        _recommendationTagCursor = (cursor + 1) % (categories.Count * 4);
        string category = categories[cursor % categories.Count];
        int offset = (cursor / categories.Count % 4) * 24;
        return await ReadAsync(t => api.SearchPlaylistsAsync(category, offset, t), token);
    }

    private void PublishNeteaseRecommendations(IEnumerable<DiscoveryPlaylist> rows)
        => Replace(Recommendations, rows.DistinctBy(static row => row.Playlist.Id)
            .Select(row => new HomePlaylistItem(row, _collect, _playPlaylist)));

    private void PublishKugouRecommendations(IEnumerable<KugouPlaylist> rows)
        => Replace(Recommendations, rows.DistinctBy(static row => row.GlobalCollectionId)
            .Select(row => new HomePlaylistItem(row, _collect, _playPlaylist)));

    private async Task<List<Music>> ReadRecentAsync(bool allSources)
    {
        List<Music> rows = [];
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in await _recentPlayback.ReadAsync())
        {
            if (!allSources && entry.SourceId != 0) continue;
            var track = entry.MusicId > 0 ? _app.FindById(entry.MusicId) : null;
            if (track is not { IsDetached: false } || track.SourceId != entry.SourceId ||
                !string.Equals(track.Path, entry.Path, StringComparison.OrdinalIgnoreCase))
            {
                if (!NeteaseLibraryService.IsNeteasePath(entry.Path) && !KugouLibraryService.IsKugouPath(entry.Path))
                    continue;
                track = entry.ToTemporaryTrack();
            }
            if (paths.Add(track.Path)) rows.Add(track);
            if (rows.Count == 30) return rows;
        }

        try
        {
            var previous = await _database.GetDbConnection().QueryAsync<Music>("""
                SELECT m.* FROM Music m JOIN (SELECT MusicId, MAX(StartedAt) stamp FROM PlaybackHistory GROUP BY MusicId) h ON h.MusicId=m.Id
                WHERE m.IsDetached=0 AND (? OR m.SourceId=0) ORDER BY h.stamp DESC LIMIT 30
                """, allSources);
            foreach (var track in previous)
            {
                if (paths.Add(track.Path)) rows.Add(track);
                if (rows.Count == 30) break;
            }
        }
        catch (Exception ex) { _logger.LogWarning("Recent playback unavailable: {ErrorType}", ex.GetType().Name); }
        return rows;
    }

    private async Task<IReadOnlyList<T>> ReadAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> request, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try { return await request(timeout.Token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex) { _logger.LogWarning("Home section unavailable: {ErrorType}", ex.GetType().Name); return []; }
    }

    private Task SearchAsync(bool more) => RunAsync(async token =>
    {
        string query = SearchText.Trim();
        if (query.Length == 0 || more && (IsSearching || !HasMore)) return;
        _search?.Cancel();
        var request = CancellationTokenSource.CreateLinkedTokenSource(token); _search = request;
        int version = ++_requestVersion;
        if (!more) { _searchOffset = 0; _kugouSearchPage = 1; SearchResults.Clear(); }
        IsSearching = true; IsSearchOpen = true; HasMore = false; Status = "";
        try
        {
            if (IsKugouActive)
            {
                var rows = await _kugou.SearchPlaylistsAsync(query, _kugouSearchPage, 20, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (version != _requestVersion) return;
                foreach (var row in rows)
                {
                    string uid = "kugou:" + row.GlobalCollectionId;
                    if (!SearchResults.Any(item => item.UniqueId == uid))
                        SearchResults.Add(new(row, _collect, _playPlaylist, isSearchResult: true));
                }
                _kugouSearchPage++;
                HasMore = rows.Count >= 20;
                if (SearchResults.Count == 0) Status = ToolUtils.GetString("HomeNoResults");
                return;
            }

            var neteaseRows = await (await ApiAsync(request.Token)).SearchPlaylistsAsync(query, _searchOffset, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (version != _requestVersion) return;
            foreach (var row in neteaseRows)
            {
                string uid = "netease:" + row.Playlist.Id;
                if (!SearchResults.Any(item => item.UniqueId == uid))
                    SearchResults.Add(new(row, _collect, _playPlaylist, isSearchResult: true));
            }
            _searchOffset += neteaseRows.Count; HasMore = neteaseRows.Count == 24;
            if (SearchResults.Count == 0) Status = ToolUtils.GetString("HomeNoResults");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_search, request)) { _search = null; IsSearching = false; } request.Dispose(); }
    });

    private async Task CollectAsync(HomePlaylistItem? item, CancellationToken token)
    {
        if (item is null || !RequireActivePlatformLogin()) return;
        Status = "";
        _notice?.Cancel();
        SetNotice(ToolUtils.GetString("HomeAdding"), null, item.IsSearchResult);
        try
        {
            if (item.IsKugou && item.KugouData is { } kugouPlaylist)
            {
                int source = await _kugou.SaveDiscoveryPlaylistLocallyAsync(kugouPlaylist, token);
                token.ThrowIfCancellationRequested();
                Status = "";
                ShowNotice(ToolUtils.GetString("HomeAdded"), new(source, 0, kugouPlaylist.GlobalCollectionId), item.IsSearchResult, token);
                return;
            }
            if (item.NeteaseData is { } neteaseData)
            {
                int source = await _source.SaveDiscoveryPlaylistLocallyAsync(neteaseData.Playlist, token);
                token.ThrowIfCancellationRequested();
                Status = "";
                ShowNotice(ToolUtils.GetString("HomeAdded"), new(source, neteaseData.Playlist.Id, null), item.IsSearchResult, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Local playlist save failed: {ErrorType}", ex.GetType().Name);
            ShowNotice(ToolUtils.GetString("HomeCollectFailed"), null, item.IsSearchResult, token);
        }
    }

    private Task JumpToNoticeTargetAsync()
    {
        if (_noticeTarget is not { } target) return Task.CompletedTask;
        if (!string.IsNullOrWhiteSpace(target.KugouPlaylistId))
            return _navigation.ShowKugouPlaylistAsync(target.SourceId, target.KugouPlaylistId);
        return _navigation.ShowNeteasePlaylistAsync(target.SourceId, target.NeteasePlaylistId);
    }

    private void NotifyNoticePlacement()
    {
        OnPropertyChanged(nameof(ShowRecommendationNotice));
        OnPropertyChanged(nameof(ShowSearchNotice));
    }

    private void SetNotice(string message, NoticeTarget? target, bool isSearch)
    {
        _noticeIsSearch = isSearch;
        _noticeTarget = target;
        ShowJump = target is not null;
        Notice = message;
        NotifyNoticePlacement();
    }

    private void ShowNotice(string message, NoticeTarget? target, bool isSearch, CancellationToken token)
    {
        SetNotice(message, target, isSearch);
        _notice?.Cancel(); var notice = CancellationTokenSource.CreateLinkedTokenSource(token); _notice = notice;
        _ = RunAsync(async stopping =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(stopping, notice.Token);
            try { await Task.Delay(3000, linked.Token); Notice = ""; ShowJump = false; }
            catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
            finally { if (ReferenceEquals(_notice, notice)) _notice = null; notice.Dispose(); }
        });
    }

    private static List<Music> ProjectNetease(IEnumerable<NeteaseTrack> rows, int scope) => rows.Select(row =>
        NeteaseLibraryService.ProjectTrack(scope, row)).ToList();

    private void ShowDailySongs()
    {
        _openedDailyThisSession = true;
        ShowSongs(_daily, "HomeDaily");
    }

    private void ShowSongs(IEnumerable<Music> songs, string title)
    {
        SongsTitle = ToolUtils.GetString(title);
        Replace(Songs, songs.Select(music => new HomeSongItem(music, _playSong)));
    }

    private async Task PlayPlaylistAsync(HomePlaylistItem? item, CancellationToken token)
    {
        if (item is null) return;
        if (item.IsKugou && item.KugouData is { } kugouPlaylist)
        {
            var tracks = await _kugou.GetPlaylistTracksAsync(kugouPlaylist.GlobalCollectionId, 200, token);
            token.ThrowIfCancellationRequested();
            var songs = tracks.Select(t => _kugou.ProjectTransientTrack(t)).ToList();
            if (songs.Count > 0) await PlayAsync(songs, false, token);
            return;
        }
        if (item.NeteaseData is { } neteaseData && RequireActivePlatformLogin())
        {
            int scope = _source.SourceId;
            var catalog = await CatalogAsync(token);
            var ids = await catalog.GetPlaylistTrackIdsAsync(neteaseData.Playlist.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
            List<Music> songs = [];
            foreach (var batch in ids.Chunk(500))
            {
                token.ThrowIfCancellationRequested();
                if (scope != _source.SourceId || !_source.IsLoggedIn) return;
                var tracks = await catalog.GetTracksAsync(batch, token);
                var byId = tracks.ToDictionary(track => track.Id);
                foreach (string id in batch)
                    if (byId.TryGetValue(id, out var track)) songs.Add(NeteaseLibraryService.ProjectTrack(scope, track));
            }
            token.ThrowIfCancellationRequested();
            if (scope == _source.SourceId && _source.IsLoggedIn) await PlayAsync(songs, false, token);
        }
    }

    private async Task PlayAsync(IReadOnlyList<Music> songs, bool expand, CancellationToken token, bool continueWithRadio = false)
    {
        if (!_app.CanStartPlayback) return;
        var playable = songs.Where(row => row.IsPlayable).ToList();
        if (playable.Count == 0) { Status = ToolUtils.GetString("HomeNoPlayable"); return; }
        _app.SetBrowseQueue(new(playable), exactFiles: true, sourceScope: playable[0].SourceId);
        _app.State.Queue.ContinueWithRadio = continueWithRadio && playable.Count == 1;
        int index = _app.CurrentPlayMode == ToolUtils.PlayMode.RandomLoop ? Random.Shared.Next(playable.Count) : 0;
        await _playback.PlayAsync(playable[index], exactVersion: true);
        token.ThrowIfCancellationRequested();
        if (expand && _app.CanPublishState) _navigation.ShowPlayingDetail();
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear(); foreach (var item in items) target.Add(item);
    }

    internal static BitmapImage? Cover(string? url)
    {
        string normalized = NeteaseCoverDownloader.NormalizeCoverUrl(url ?? string.Empty, 400);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }

    internal static BitmapImage? KugouCover(string? url)
    {
        string normalized = KugouCoverDownloader.NormalizeCoverUrl(url, 400);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }

    /// <summary>横幅轮播保留原图宽高比（不追加方形 param=400y400 裁切），仅将 music.126.net 升级为 HTTPS。</summary>
    internal static BitmapImage? BannerCover(string? url)
    {
        string normalized = NeteaseCoverDownloader.NormalizeCoverUrl(url ?? string.Empty, 0);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }

    private void UpdateAccountAvatar(string? rawUrl, bool isKugou)
    {
        string normalized = string.IsNullOrWhiteSpace(rawUrl)
            ? ""
            : isKugou
                ? KugouCoverDownloader.NormalizeCoverUrl(rawUrl, 128)
                : NeteaseCoverDownloader.NormalizeCoverUrl(rawUrl, 128);
        if (string.Equals(_accountAvatarUrl, normalized, StringComparison.Ordinal)) return;
        _accountAvatarUrl = normalized;
        AccountAvatar = Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }
}
