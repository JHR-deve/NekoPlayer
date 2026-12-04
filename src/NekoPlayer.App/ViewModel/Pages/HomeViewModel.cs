using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Media.Imaging;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public sealed class HomePlaylistItem(DiscoveryPlaylist data, ICommand collect, ICommand play, bool isSearchResult = false)
{
    internal DiscoveryPlaylist Data => data;
    internal bool IsSearchResult => isSearchResult;
    public string Title => data.Playlist.Name;
    public string Count => data.PlayCount >= 100_000_000
        ? string.Format(ToolUtils.GetString("HomeCountLarge"), data.PlayCount / 100_000_000d)
        : data.PlayCount >= 10_000 ? string.Format(ToolUtils.GetString("HomeCountMedium"), data.PlayCount / 10_000d)
        : data.PlayCount.ToString("N0");
    public BitmapImage? Cover { get; } = HomeViewModel.Cover(data.Playlist.CoverUrl);
    public ICommand CollectCommand => collect;
    public ICommand PlayCommand => play;
}
public sealed class HomeBannerItem(DiscoveryBanner data, ICommand play)
{
    internal DiscoveryBanner Data => data;
    public string Title => data.Title;
    public BitmapImage? Cover { get; } = HomeViewModel.BannerCover(data.ImageUrl);
    public ICommand PlayCommand => play;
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

/// <summary>One home session; page reads are cancelled on exit and all asynchronous work joins the application barrier.</summary>
public sealed class HomeViewModel : ObservableObject, IDisposable
{
    private readonly AppViewModel _app;
    private readonly MusicDatabaseService _database;
    private readonly NeteaseSourceService _source;
    private readonly NeteaseLibraryService _library;
    private readonly RecentPlaybackStore _recentPlayback;
    private readonly PlaybackCoordinator _playback;
    private readonly LibraryNavigationService _navigation;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<HomeViewModel> _logger;
    private readonly NeteaseClient _guest = new(new());
    private CancellationTokenSource? _page, _search, _notice;
    private readonly List<Music> _daily = [], _recent = [];
    private int _loadedAccount = -1, _searchOffset, _requestVersion;
    private DateTime _loadedAt;
    private HashSet<long> _previousRecommendationIds = [];
    private int _recommendationTagCursor;
    private const int RecommendationCount = 12;
    private bool _openedDailyThisSession;
    private int _songSectionRevision;
    private (int SourceId, long PlaylistId)? _noticeTarget;
    private readonly IAsyncRelayCommand<HomePlaylistItem> _collect, _playPlaylist;
    private readonly IAsyncRelayCommand<HomeSongItem> _playSong;
    public ObservableCollection<HomeBannerItem> Banners { get; } = [];
    public ObservableCollection<HomePlaylistItem> Recommendations { get; } = [];
    public ObservableCollection<HomePlaylistItem> SearchResults { get; } = [];
    public ObservableCollection<HomeTagItem> Tags { get; } = [];
    public ObservableCollection<HomeSongItem> Songs { get; } = [];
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
    private readonly IAsyncRelayCommand<HomeBannerItem> _playBanner;
    private readonly IRelayCommand<string> _searchTag;

    public HomeViewModel(AppViewModel app, MusicDatabaseService database, NeteaseSourceService source,
        NeteaseLibraryService library, RecentPlaybackStore recentPlayback, PlaybackCoordinator playback, LibraryNavigationService navigation,
        ApplicationTasks tasks, ILogger<HomeViewModel> logger)
    {
        _app = app; _database = database; _source = source; _library = library;
        _recentPlayback = recentPlayback;
        _playback = playback; _navigation = navigation; _tasks = tasks; _logger = logger;
        _collect = new AsyncRelayCommand<HomePlaylistItem>(item => RunAsync(token => CollectAsync(item, token)));
        _playPlaylist = new AsyncRelayCommand<HomePlaylistItem>(item => RunAsync(token => PlayPlaylistAsync(item, token)));
        _playSong = new AsyncRelayCommand<HomeSongItem>(item => RunAsync(token => item is null ? Task.CompletedTask : PlayAsync([item.Music], true, token)));
        _playBanner = new AsyncRelayCommand<HomeBannerItem>(item => RunAsync(async token =>
        {
            if (item is null || !RequireLogin()) return;
            int scope = _source.SourceId;
            var rows = await (await CatalogAsync(token)).GetTracksAsync([item.Data.TargetId], token);
            if (scope == _source.SourceId) await PlayAsync(Project(rows, scope), true, token);
        }));
        _searchTag = new RelayCommand<string>(tag => { SearchText = tag ?? ""; IsSearchOpen = true; SearchCommand.Execute(null); });
        ToggleSearchCommand = new RelayCommand(() => IsSearchOpen = !IsSearchOpen);
        LoginCommand = new RelayCommand(_navigation.ShowSources);
        RefreshCommand = new AsyncRelayCommand(() => RunAsync(RefreshRecommendationsAsync), () => !IsBusy);
        SearchCommand = new AsyncRelayCommand(() => SearchAsync(false), AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadMoreCommand = new AsyncRelayCommand(() => SearchAsync(true));
        DailyCommand = new AsyncRelayCommand(() => RunAsync(async token =>
        {
            if (!RequireLogin()) return;
            int revision = ++_songSectionRevision;
            int source = _source.SourceId;
            if (_daily.Count == 0)
            {
                var rows = await (await ApiAsync(token)).GetDailyTracksAsync(token);
                token.ThrowIfCancellationRequested();
                if (source != _source.SourceId || revision != _songSectionRevision) return;
                _daily.Clear();
                _daily.AddRange(Project(rows, source));
            }
            ShowDailySongs();
        }));
        RadioCommand = new AsyncRelayCommand(() => RunAsync(async token =>
        {
            if (!RequireLogin()) return;
            if (await _playback.StartRadioAsync(token) && _app.CanPublishState)
                _navigation.ShowPlayingDetail();
        }));
        FavoritesCommand = new AsyncRelayCommand(() => RunAsync(async token =>
        {
            int revision = ++_songSectionRevision;
            if (!_source.IsLoggedIn) { ShowSongs(_app.SongsSource.Where(m => !m.IsRemote && m.IsFavorite).Take(200), "HomeFavorites"); return; }
            int scope = _source.SourceId;
            var rows = await (await ApiAsync(token)).GetLikedTracksAsync(_source.Account!.ProfileUserId, token);
            token.ThrowIfCancellationRequested();
            if (scope == _source.SourceId && revision == _songSectionRevision)
                ShowSongs(Project(rows, scope), "HomeFavorites");
        }));
        RecentCommand = new AsyncRelayCommand(() => RunAsync(async token =>
        {
            int revision = ++_songSectionRevision;
            var rows = await ReadRecentAsync(_source.IsLoggedIn);
            token.ThrowIfCancellationRequested();
            if (revision != _songSectionRevision) return;
            _recent.Clear(); _recent.AddRange(rows); ShowSongs(_recent, "HomeRecent");
        }));
        JumpCommand = new AsyncRelayCommand(() => _noticeTarget is { } target
            ? _navigation.ShowNeteasePlaylistAsync(target.SourceId, target.PlaylistId) : Task.CompletedTask);
        PlayAllCommand = new AsyncRelayCommand(() => RunAsync(token => PlayAsync(Songs.Select(row => row.Music).ToArray(), true, token)));
    }

    public void Activate()
    {
        Deactivate();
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
    private async Task<DiscoveryApi> ApiAsync(CancellationToken token) => new(await _source.GetDiscoveryClientAsync(_guest, token));
    private async Task<CatalogApi> CatalogAsync(CancellationToken token) => new(await _source.GetDiscoveryClientAsync(_guest, token));
    private bool RequireLogin()
    {
        if (_source.IsLoggedIn) return true;
        _navigation.ShowSources();
        return false;
    }

    private async Task LoadAsync(CancellationToken token)
    {
        IsBusy = true;
        try
        {
            await _source.RefreshOnLoadAsync(token);
            token.ThrowIfCancellationRequested();
            int account = _source.PrimaryAccountId;
            int section = _songSectionRevision;
            IsLoggedIn = _source.IsLoggedIn;
            AccountLabel = IsLoggedIn ? _source.Account?.Nickname ?? "" : ToolUtils.GetString("HomeLogin");
            UpdateAccountAvatar(IsLoggedIn ? _source.Account?.AvatarUrl : null);
            if (_loadedAccount != account)
            {
                Banners.Clear(); Recommendations.Clear(); SearchResults.Clear(); Tags.Clear(); Songs.Clear();
                _daily.Clear(); _recent.Clear(); _loadedAt = default; _loadedAccount = account;
                _previousRecommendationIds.Clear();
                _recommendationTagCursor = 0;
            }
            if (DateTime.UtcNow - _loadedAt < TimeSpan.FromMinutes(10)) return;
            Status = "";
            var api = await ApiAsync(token);
            async Task PublishAsync<T>(Func<CancellationToken, Task<IReadOnlyList<T>>> read, Action<IReadOnlyList<T>> publish)
            {
                var rows = await ReadAsync(read, token);
                token.ThrowIfCancellationRequested();
                if (account == _source.PrimaryAccountId) publish(rows);
            }
            async Task<IReadOnlyList<DiscoveryPlaylist>> ReadRecommendationsAsync(CancellationToken request)
            {
                var rows = await ReadAsync(t => api.GetRecommendedAsync(IsLoggedIn, t), request);
                return rows.Count == 0 && IsLoggedIn ? await ReadAsync(t => api.GetRecommendedAsync(false, t), request) : rows;
            }
            async Task ReadRecentSectionAsync()
            {
                var rows = await ReadRecentAsync(IsLoggedIn);
                token.ThrowIfCancellationRequested();
                if (account != _source.PrimaryAccountId) return;
                _recent.Clear(); _recent.AddRange(rows);
                if (_daily.Count == 0 && section == _songSectionRevision) ShowSongs(_recent.Take(5), "HomeRecent");
            }
            await Task.WhenAll(
                PublishAsync(api.GetBannersAsync, rows => Replace(Banners, rows.Select(row => new HomeBannerItem(row, _playBanner)))),
                PublishAsync(api.GetHotTagsAsync, rows => Replace(Tags, rows.Select(tag => new HomeTagItem(tag, _searchTag)))),
                PublishAsync(ReadRecommendationsAsync, rows => PublishRecommendations(rows)),
                IsLoggedIn ? PublishAsync(api.GetDailyTracksAsync, rows =>
                {
                    _daily.Clear(); _daily.AddRange(Project(rows, _source.SourceId));
                    if (_daily.Count == 0 || section != _songSectionRevision) return;
                    // 首页本来就并行读取日推，首次直接展开同一批歌曲。
                    if (!_openedDailyThisSession || SongsTitle == ToolUtils.GetString("HomeDaily"))
                        ShowDailySongs();
                    else
                        ShowSongs(_daily.Take(5), "HomeForYou");
                }) : Task.CompletedTask,
                ReadRecentSectionAsync());
            token.ThrowIfCancellationRequested();
            if (account != _source.PrimaryAccountId) return;
            _loadedAt = Recommendations.Count > 0 ? DateTime.UtcNow : default;
            if (Recommendations.Count == 0) Status = ToolUtils.GetString("HomeRequestFailed");
        }
        finally { if (!token.IsCancellationRequested) IsBusy = false; }
    }
    private async Task RefreshRecommendationsAsync(CancellationToken token)
    {
        if (IsBusy) return;
        IsBusy = true;
        int account = _source.PrimaryAccountId;
        bool personal = _source.IsLoggedIn;
        var currentIds = Recommendations.Select(item => item.Data.Playlist.Id).ToHashSet();
        try
        {
            var api = await ApiAsync(token);
            token.ThrowIfCancellationRequested();
            if (account != _source.PrimaryAccountId) return;

            // The featured feed can stay stable. Also read a rotating category using the playlist search.
            var batches = await Task.WhenAll(
                ReadAsync(t => api.GetRecommendedAsync(personal, t, limit: 36), token),
                ReadRecommendationCategoryAsync(api, token));
            token.ThrowIfCancellationRequested();
            if (account != _source.PrimaryAccountId) return;

            var candidates = batches.SelectMany(static batch => batch)
                .Where(row => !currentIds.Contains(row.Playlist.Id))
                .DistinctBy(static row => row.Playlist.Id)
                .ToArray();
            if (candidates.Length == 0)
            {
                if (Notice.Length == 0)
                    ShowNotice(ToolUtils.GetString("HomeNoNewPlaylistRecommendations"), null, false, token);
                return;
            }

            // Prefer playlists absent from the last two displays. Keep the current display excluded
            // even when the provider only returns enough new material for a short batch.
            var next = candidates.OrderBy(row => _previousRecommendationIds.Contains(row.Playlist.Id))
                .Take(RecommendationCount);
            PublishRecommendations(next);
            _previousRecommendationIds = currentIds;
        }
        finally { if (!token.IsCancellationRequested) IsBusy = false; }
    }

    private async Task<IReadOnlyList<DiscoveryPlaylist>> ReadRecommendationCategoryAsync(DiscoveryApi api, CancellationToken token)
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

    private void PublishRecommendations(IEnumerable<DiscoveryPlaylist> rows)
        => Replace(Recommendations, rows.DistinctBy(static row => row.Playlist.Id)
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
                if (!NeteaseLibraryService.IsNeteasePath(entry.Path)) continue;
                track = entry.ToTemporaryTrack();
            }
            if (paths.Add(track.Path)) rows.Add(track);
            if (rows.Count == 30) return rows;
        }

        // Keep previously recorded history available as the new start-based list fills up.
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
        if (!more) { _searchOffset = 0; SearchResults.Clear(); }
        IsSearching = true; IsSearchOpen = true; HasMore = false; Status = "";
        try
        {
            var rows = await (await ApiAsync(request.Token)).SearchPlaylistsAsync(query, _searchOffset, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (version != _requestVersion) return;
            foreach (var row in rows)
                if (!SearchResults.Any(item => item.Data.Playlist.Id == row.Playlist.Id)) SearchResults.Add(new(row, _collect, _playPlaylist, isSearchResult: true));
            _searchOffset += rows.Count; HasMore = rows.Count == 24;
            if (SearchResults.Count == 0) Status = ToolUtils.GetString("HomeNoResults");
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_search, request)) { _search = null; IsSearching = false; } request.Dispose(); }
    });

    private async Task CollectAsync(HomePlaylistItem? item, CancellationToken token)
    {
        if (item is null || !RequireLogin()) return;
        Status = "";
        _notice?.Cancel();
        SetNotice(ToolUtils.GetString("HomeAdding"), null, item.IsSearchResult);
        try
        {
            int source = await _source.SaveDiscoveryPlaylistLocallyAsync(item.Data.Playlist, token);
            token.ThrowIfCancellationRequested();
            Status = "";
            ShowNotice(ToolUtils.GetString("HomeAdded"), (source, item.Data.Playlist.Id), item.IsSearchResult, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogWarning("Local playlist save failed: {ErrorType}", ex.GetType().Name);
            ShowNotice(ToolUtils.GetString("HomeCollectFailed"), null, item.IsSearchResult, token);
        }
    }
    private void NotifyNoticePlacement()
    {
        OnPropertyChanged(nameof(ShowRecommendationNotice));
        OnPropertyChanged(nameof(ShowSearchNotice));
    }
    private void SetNotice(string message, (int SourceId, long PlaylistId)? target, bool isSearch)
    {
        _noticeIsSearch = isSearch;
        _noticeTarget = target;
        ShowJump = target is not null;
        Notice = message;
        NotifyNoticePlacement();
    }
    private void ShowNotice(string message, (int SourceId, long PlaylistId)? target, bool isSearch, CancellationToken token)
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

    private List<Music> Project(IEnumerable<NeteaseTrack> rows, int scope) => rows.Select(row =>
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
        if (item is null || !RequireLogin()) return;
        int scope = _source.SourceId;
        var catalog = await CatalogAsync(token);
        var ids = await catalog.GetPlaylistTrackIdsAsync(item.Data.Playlist.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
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

    private async Task PlayAsync(IReadOnlyList<Music> songs, bool expand, CancellationToken token)
    {
        if (!_app.CanStartPlayback) return;
        var playable = songs.Where(row => row.IsPlayable).ToList();
        if (playable.Count == 0) { Status = ToolUtils.GetString("HomeNoPlayable"); return; }
        _app.SetBrowseQueue(new(playable), exactFiles: true, sourceScope: playable[0].SourceId);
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
        string normalized = Services.Netease.NeteaseCoverDownloader.NormalizeCoverUrl(url ?? string.Empty, 400);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }

    /// <summary>横幅轮播保留原图宽高比（不追加方形 param=400y400 裁切），仅将 music.126.net 升级为 HTTPS。</summary>
    internal static BitmapImage? BannerCover(string? url)
    {
        string normalized = Services.Netease.NeteaseCoverDownloader.NormalizeCoverUrl(url ?? string.Empty, 0);
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }

    private void UpdateAccountAvatar(string? rawUrl)
    {
        string normalized = string.IsNullOrWhiteSpace(rawUrl)
            ? ""
            : Services.Netease.NeteaseCoverDownloader.NormalizeCoverUrl(rawUrl, 128);
        if (string.Equals(_accountAvatarUrl, normalized, StringComparison.Ordinal)) return;
        _accountAvatarUrl = normalized;
        AccountAvatar = Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http" ? new BitmapImage(uri) : null;
    }
}
