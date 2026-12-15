using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou.Api;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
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

internal sealed record GlobalSearchPlaylistChoice(long Id, string Name, bool ContainsSong);
internal sealed record GlobalSearchPlaylistSelection(GlobalMusicSearchResult Result, long PlaylistId);

public sealed class GlobalMusicSearchResult : ObservableObject
{
    private NeteasePlaybackAccess? _access;
    private int _neteaseFee;
    private string _kugouQualityHint = "";
    private bool _cacheRequested;
    internal Music Music { get; }
    internal MusicSourceKind Kind { get; }

    public string Title => Music.Title;
    public string Author => Music.Author;
    public string Album => Music.Album;
    public string SourceName { get; }
    public bool IsNetease => Kind == MusicSourceKind.Netease;
    public bool IsKugou => Kind == MusicSourceKind.Kugou;
    public bool IsOtherSource => !IsNetease && !IsKugou;
    public bool HasPlaybackLabel => IsNetease || IsKugou;
    public string SourceGlyph => Kind == MusicSourceKind.Local ? "\uE8B7" : "\uE753";
    public bool CanPlay => !Music.IsDetached &&
        (Kind is MusicSourceKind.WebDav or MusicSourceKind.Kugou
            || (Music.IsPlayable && _access?.Availability != NeteaseAvailability.Unavailable));
    public bool CanCache => CanPlay && NeteaseCacheService.CanCache(Music);
    public string CacheGlyph => _cacheRequested || Music.HasLocalCache ? "\uE73E" : "\uE896";
    public ICommand CacheCommand { get; }

    public string PlaybackLabel
    {
        get
        {
            if (IsKugou)
                return string.IsNullOrWhiteSpace(_kugouQualityHint)
                    ? ToolUtils.GetString("KugouAccessOnline")
                    : _kugouQualityHint;
            if (!IsNetease) return "";
            if (Music.IsMissing) return ToolUtils.GetString("NeteaseAccessNoRights");
            return _access?.Availability switch
            {
                NeteaseAvailability.Playable => WithQuality(ToolUtils.GetString("NeteaseAccessFull")),
                NeteaseAvailability.Trial => WithQuality(_access.Value.TrialSeconds > 0
                    ? string.Format(ToolUtils.GetString("NeteaseAccessTrialSeconds"), _access.Value.TrialSeconds)
                    : ToolUtils.GetString("NeteaseAccessTrial")),
                NeteaseAvailability.Unavailable => ToolUtils.GetString(_neteaseFee switch
                {
                    1 => "NeteaseAccessMember",
                    4 => "NeteaseAccessPaid",
                    _ => "NeteaseAccessUnavailable",
                }),
                _ => ToolUtils.GetString("NeteaseAccessUnknown"),
            };
        }
    }

    private string WithQuality(string label)
    {
        var access = _access.GetValueOrDefault();
        var quality = access.Level switch
        {
            "standard" => ToolUtils.GetString("NeteaseCacheQualityStandard"),
            "higher" => ToolUtils.GetString("NeteaseAccessHigher"),
            "exhigh" => ToolUtils.GetString("NeteaseCacheQualityHigh"),
            "lossless" => ToolUtils.GetString("NeteaseCacheQualityLossless"),
            "hires" => "Hi-Res",
            "dolby" => "Dolby Atmos",
            _ => access.Bitrate > 0 ? $"{access.Bitrate / 1000} kbps" : "",
        };
        if (access.Availability == NeteaseAvailability.Trial && _neteaseFee == 1)
            label += " · " + ToolUtils.GetString("NeteaseAccessMember");
        return quality.Length == 0 ? label : label + " · " + quality;
    }

    internal void SetNeteaseFee(int fee)
    {
        if (_neteaseFee == fee) return;
        _neteaseFee = fee;
        OnPropertyChanged(nameof(PlaybackLabel));
    }

    internal void SetKugouHint(string hint)
    {
        if (string.Equals(_kugouQualityHint, hint, StringComparison.Ordinal)) return;
        _kugouQualityHint = hint;
        OnPropertyChanged(nameof(PlaybackLabel));
    }

    internal void SetPlaybackAccess(NeteasePlaybackAccess access)
    {
        if (_access == access) return;
        _access = access;
        OnPropertyChanged(nameof(PlaybackLabel));
        OnPropertyChanged(nameof(CanPlay));
        OnPropertyChanged(nameof(CanCache));
        (CacheCommand as IRelayCommand)?.NotifyCanExecuteChanged();
    }

    public ICommand PlayCommand { get; }
    public string PlaylistGlyph => IsInNeteasePlaylist ? "\uE73E" : "\uE896";
    public string PlaylistTooltip => ToolUtils.GetString(IsInNeteasePlaylist ? "NeteaseSongCollected" : "NeteaseSongCollect");
    public bool IsInNeteasePlaylist
    {
        get;
        internal set
        {
            if (!SetProperty(ref field, value)) return;
            OnPropertyChanged(nameof(PlaylistGlyph));
            OnPropertyChanged(nameof(PlaylistTooltip));
        }
    }

    internal GlobalMusicSearchResult(Music music, MusicSourceKind kind, string name, ICommand playCommand)
    {
        Music = music;
        Kind = kind;
        SourceName = name;
        PlayCommand = playCommand;
        CacheCommand = new RelayCommand(() =>
        {
            NeteaseCacheCommand.Command.Execute(Music);
            if (!_cacheRequested)
            {
                _cacheRequested = true;
                OnPropertyChanged(nameof(CacheGlyph));
            }
        }, () => CanCache);
    }
}

/// <summary>全站多平台搜索：并发检索本地与所有已登录在线平台（网易云、酷狗），支持按平台筛选。</summary>
public sealed class GlobalMusicSearchViewModel : ObservableObject
{
    private const int PageSize = 30;
    private readonly List<GlobalMusicSearchResult> _allResults = [];
    private readonly BulkObservableCollection<GlobalMusicSearchResult> _results = [];
    private readonly Dictionary<string, Music> _neteaseLibraryTracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GlobalMusicSearchResult> _shownNeteasePaths = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Music> _kugouLibraryTracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GlobalMusicSearchResult> _shownKugouPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly AppViewModel _app;
    private readonly MusicDatabaseService _database;
    private readonly NeteaseSourceService _netease;
    private readonly NeteaseSongCollections _collections;
    private readonly KugouSourceService _kugou;
    private readonly PlaybackCoordinator _playback;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<GlobalMusicSearchViewModel> _logger;
    private readonly IAsyncRelayCommand<GlobalMusicSearchResult> _play;
    private CancellationTokenSource? _request;
    private int _neteaseOffset;
    private int _kugouPage;
    private bool _neteaseHasMore;
    private bool _kugouHasMore;
    private int _searchVersion;
    private NeteasePlaylistSnapshot? _playlistSnapshot;
    private string _platformFilter = "All";

    public AppViewModel AppViewModel => _app;
    public ReadOnlyObservableCollection<GlobalMusicSearchResult> Results { get; }
    public string Input { get; set => SetProperty(ref field, value); } = "";
    public string Query { get; private set => SetProperty(ref field, value); } = "";
    public string Status
    {
        get;
        private set { if (SetProperty(ref field, value)) OnPropertyChanged(nameof(HasStatus)); }
    } = "";

    public bool HasStatus => Status.Length != 0;
    public bool IsBusy { get; private set => SetProperty(ref field, value); }
    public bool HasMore { get; private set => SetProperty(ref field, value); }
    public bool HasNoResults => !IsBusy && Query.Length > 0 && _results.Count == 0;

    public bool IsFilterAll => _platformFilter == "All";
    public bool IsFilterLocal => _platformFilter == "Local";
    public bool IsFilterNetease => _platformFilter == "Netease";
    public bool IsFilterKugou => _platformFilter == "Kugou";

    public string FilterAllLabel => $"{ToolUtils.GetString("GlobalSearchFilterAll")} ({_allResults.Count})";
    public string FilterLocalLabel => $"{ToolUtils.GetString("MusicSourceLocal")} ({_allResults.Count(static r => r.Kind is MusicSourceKind.Local or MusicSourceKind.WebDav)})";
    public string FilterNeteaseLabel => $"{ToolUtils.GetString("NeteaseSourceName")} ({_allResults.Count(static r => r.Kind == MusicSourceKind.Netease)})";
    public string FilterKugouLabel => $"{ToolUtils.GetString("KugouSourceName")} ({_allResults.Count(static r => r.Kind == MusicSourceKind.Kugou)})";
    public string FilterNeteaseTooltip => _netease.IsLoggedIn
        ? ToolUtils.GetString("NeteaseSourceName")
        : string.Format(ToolUtils.GetString("GlobalSearchPlatformNotSignedIn"), ToolUtils.GetString("NeteaseSourceName"));
    public string FilterKugouTooltip => _kugou.IsLoggedIn
        ? ToolUtils.GetString("KugouSourceName")
        : string.Format(ToolUtils.GetString("GlobalSearchPlatformNotSignedIn"), ToolUtils.GetString("KugouSourceName"));
    public double FilterNeteaseOpacity => _netease.IsLoggedIn ? 1.0 : 0.65;
    public double FilterKugouOpacity => _kugou.IsLoggedIn ? 1.0 : 0.65;

    public IRelayCommand<string> SetPlatformFilterCommand { get; }
    public IAsyncRelayCommand LoadMoreCommand { get; }
    internal IAsyncRelayCommand<GlobalSearchPlaylistSelection> AddToPlaylistCommand { get; }

    internal GlobalMusicSearchViewModel(
        AppViewModel app,
        MusicDatabaseService database,
        NeteaseSourceService netease,
        NeteaseSongCollections collections,
        KugouSourceService kugou,
        PlaybackCoordinator playback,
        ApplicationTasks tasks,
        ILogger<GlobalMusicSearchViewModel> logger)
    {
        _app = app;
        _database = database;
        _netease = netease;
        _collections = collections;
        _kugou = kugou;
        _playback = playback;
        _tasks = tasks;
        _logger = logger;
        Results = new(_results);
        _play = new AsyncRelayCommand<GlobalMusicSearchResult>(PlayAsync, item => item?.CanPlay == true,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        SetPlatformFilterCommand = new RelayCommand<string>(SetPlatformFilter);
        LoadMoreCommand = new AsyncRelayCommand(() => StartRequest(initial: false), () => HasMore && !IsBusy);
        AddToPlaylistCommand = new AsyncRelayCommand<GlobalSearchPlaylistSelection>(AddToPlaylistAsync);
    }

    private void SetPlatformFilter(string? filter)
    {
        string normalized = filter is "Local" or "Netease" or "Kugou" ? filter : "All";
        if (_platformFilter == normalized) return;
        _platformFilter = normalized;
        ApplyFilter();
        NotifyFilterState();
        if (!IsBusy)
        {
            if (normalized == "Netease" && !_netease.IsLoggedIn)
                Status = FilterNeteaseTooltip;
            else if (normalized == "Kugou" && !_kugou.IsLoggedIn)
                Status = FilterKugouTooltip;
            else if (Status == FilterNeteaseTooltip || Status == FilterKugouTooltip)
                Status = "";
        }
    }

    private bool MatchesFilter(GlobalMusicSearchResult item) => _platformFilter switch
    {
        "Local" => item.Kind is MusicSourceKind.Local or MusicSourceKind.WebDav,
        "Netease" => item.Kind == MusicSourceKind.Netease,
        "Kugou" => item.Kind == MusicSourceKind.Kugou,
        _ => true,
    };

    private void AppendResult(GlobalMusicSearchResult item)
    {
        _allResults.Add(item);
        if (MatchesFilter(item))
            _results.Add(item);
    }

    private void AppendResults(IEnumerable<GlobalMusicSearchResult> items)
    {
        List<GlobalMusicSearchResult> visible = [];
        foreach (var item in items)
        {
            _allResults.Add(item);
            if (MatchesFilter(item)) visible.Add(item);
        }
        if (visible.Count > 0) _results.AddRange(visible);
        NotifyFilterCounts();
    }

    private void ApplyFilter()
    {
        _results.Clear();
        _results.AddRange(_allResults.Where(MatchesFilter));
        OnPropertyChanged(nameof(HasNoResults));
    }

    private void NotifyFilterState()
    {
        OnPropertyChanged(nameof(IsFilterAll));
        OnPropertyChanged(nameof(IsFilterLocal));
        OnPropertyChanged(nameof(IsFilterNetease));
        OnPropertyChanged(nameof(IsFilterKugou));
        NotifyFilterCounts();
    }

    private void NotifyFilterCounts()
    {
        OnPropertyChanged(nameof(FilterAllLabel));
        OnPropertyChanged(nameof(FilterLocalLabel));
        OnPropertyChanged(nameof(FilterNeteaseLabel));
        OnPropertyChanged(nameof(FilterKugouLabel));
        OnPropertyChanged(nameof(FilterNeteaseTooltip));
        OnPropertyChanged(nameof(FilterKugouTooltip));
        OnPropertyChanged(nameof(FilterNeteaseOpacity));
        OnPropertyChanged(nameof(FilterKugouOpacity));
        OnPropertyChanged(nameof(HasNoResults));
    }

    public Task SearchAsync(string query)
    {
        query = query.Trim();
        if (query.Length == 0 || !_app.CanPublishState) return Task.CompletedTask;
        CancelSearch();
        Input = Query = query;
        _neteaseOffset = 0;
        _kugouPage = 1;
        _neteaseHasMore = false;
        _kugouHasMore = false;
        HasMore = false;
        _allResults.Clear();
        _results.Clear();
        _neteaseLibraryTracks.Clear();
        _shownNeteasePaths.Clear();
        _kugouLibraryTracks.Clear();
        _shownKugouPaths.Clear();
        NotifyFilterCounts();
        return StartRequest(initial: true);
    }

    internal void CancelSearch()
    {
        _searchVersion++;
        var previous = _request;
        _request = null;
        previous?.Cancel();
        if (IsBusy) PublishBusy(false);
        Status = "";
    }

    private Task StartRequest(bool initial)
    {
        if (!_app.CanPublishState || _request is not null || (!initial && !HasMore)) return Task.CompletedTask;
        var request = new CancellationTokenSource();
        _request = request;
        PublishBusy(true);
        Status = ToolUtils.GetString("GlobalSearchLoading");
        return RunRequestAsync(request, Query, initial);
    }

    private async Task RunRequestAsync(CancellationTokenSource request, string query, bool initial)
    {
        bool indexedResultsReady = !initial;
        try
        {
            await _tasks.RunAsync(async stopping =>
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token, stopping);
                var token = linked.Token;
                if (initial)
                {
                    await LoadIndexedAsync(query, token);
                    indexedResultsReady = true;
                    await Task.WhenAll(
                        _netease.RefreshOnLoadAsync(token),
                        _kugou.RefreshOnLoadAsync(token));
                    token.ThrowIfCancellationRequested();
                    AddIndexedNetease(query);
                    AddIndexedKugou(query);
                    if (_netease.IsLoggedIn && _netease.SourceId != 0)
                        _ = RefreshPlaylistBadgesAsync(_netease.SourceId, _searchVersion);
                }

                // 并发搜索所有活跃（已登录）在线平台；单个平台异常不阻断另一平台结果展示。
                bool searchNetease = initial || _neteaseHasMore;
                bool searchKugou = _kugou.IsLoggedIn && (initial || _kugouHasMore);

                Task<(NeteaseCatalogPage? Page, Exception? Error)> neteaseTask = searchNetease
                    ? SearchNeteaseSafeAsync(query, token)
                    : Task.FromResult<(NeteaseCatalogPage?, Exception?)>((null, null));

                Task<(IReadOnlyList<KugouTrack> Tracks, Exception? Error)> kugouTask = searchKugou
                    ? SearchKugouSafeAsync(query, token)
                    : Task.FromResult<(IReadOnlyList<KugouTrack>, Exception?)>((Array.Empty<KugouTrack>(), null));

                await Task.WhenAll(neteaseTask, kugouTask);
                token.ThrowIfCancellationRequested();

                var (neteasePage, neteaseErr) = await neteaseTask;
                var (kugouTracks, kugouErr) = await kugouTask;

                var accessRows = new Dictionary<string, GlobalMusicSearchResult>(StringComparer.Ordinal);
                int neteaseSourceId = 0;

                if (neteasePage is not null)
                {
                    neteaseSourceId = neteasePage.SourceId;
                    string name = NeteaseLabel(neteasePage.SourceName);
                    List<GlobalMusicSearchResult> added = [];
                    foreach (var track in neteasePage.Tracks)
                    {
                        if (!long.TryParse(track.Id, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) continue;
                        string path = NeteaseLibraryService.BuildPath(neteasePage.SourceId, track.Id);
                        if (!_shownNeteasePaths.TryGetValue(path, out var result))
                        {
                            var music = _neteaseLibraryTracks.GetValueOrDefault(path) ?? NeteaseLibraryService.ProjectTrack(neteasePage.SourceId, track);
                            result = CreateNeteaseResult(music, name);
                            _shownNeteasePaths.Add(path, result);
                            added.Add(result);
                        }
                        if (!string.IsNullOrWhiteSpace(track.CoverUrl)) result.Music.RemoteCoverUrl = track.CoverUrl;
                        result.SetNeteaseFee(track.Fee);
                        if (!result.Music.IsMissing) accessRows.TryAdd(track.Id, result);
                    }
                    if (added.Count > 0) AppendResults(added);
                    _neteaseOffset += neteasePage.Tracks.Count;
                    _neteaseHasMore = neteasePage.Tracks.Count == PageSize;
                }
                else if (searchNetease)
                {
                    _neteaseHasMore = false;
                }

                if (kugouTracks.Count > 0)
                {
                    int kugouSourceId = _kugou.SourceId;
                    string kugouName = KugouLabel(_kugou.Account?.Nickname);
                    List<GlobalMusicSearchResult> added = [];
                    foreach (var track in kugouTracks)
                    {
                        var projected = _kugou.ProjectTransientTrack(track, kugouSourceId > 0 ? kugouSourceId : null);
                        if (_shownKugouPaths.ContainsKey(projected.Path)) continue;
                        var music = _kugouLibraryTracks.GetValueOrDefault(projected.Path) ?? projected;
                        if (!string.IsNullOrWhiteSpace(track.CoverUrl)) music.RemoteCoverUrl = track.CoverUrl;
                        var result = new GlobalMusicSearchResult(music, MusicSourceKind.Kugou, kugouName, _play);
                        result.SetKugouHint(FormatKugouHint(track));
                        _shownKugouPaths.Add(projected.Path, result);
                        added.Add(result);
                    }
                    if (added.Count > 0) AppendResults(added);
                    _kugouPage++;
                    _kugouHasMore = kugouTracks.Count >= PageSize;
                }
                else if (searchKugou)
                {
                    _kugouHasMore = false;
                }

                if (initial && neteaseSourceId > 0)
                {
                    int indexedBudget = PageSize;
                    foreach (var result in _shownNeteasePaths.Values)
                    {
                        if (indexedBudget == 0) break;
                        if (!result.Music.IsMissing && NeteaseLibraryService.ParseSongId(result.Music.Path) is { } id
                            && accessRows.TryAdd(id, result)) indexedBudget--;
                    }
                }

                HasMore = _neteaseHasMore || _kugouHasMore;
                NotifyFilterCounts();

                if (neteaseSourceId > 0 && accessRows.Count > 0)
                    await LoadPlaybackAccessAsync(neteaseSourceId, accessRows, token);

                if ((neteaseErr is not null && !searchKugou)
                    || (kugouErr is not null && !searchNetease)
                    || (neteaseErr is not null && kugouErr is not null))
                {
                    throw neteaseErr ?? kugouErr!;
                }
            });
            if (ReferenceEquals(_request, request)) Status = "";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested || !_app.CanPublishState) { }
        catch (Exception exception)
        {
            if (!ReferenceEquals(_request, request) || !_app.CanPublishState) return;
            _logger.LogWarning("全站搜索失败: ErrorType={ErrorType}", exception.GetType().Name);
            Status = ToolUtils.GetString(indexedResultsReady ? "GlobalSearchOnlineFailed" : "GlobalSearchFailed");
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                PublishBusy(false);
            }
            request.Dispose();
        }
    }

    private async Task<(NeteaseCatalogPage? Page, Exception? Error)> SearchNeteaseSafeAsync(string query, CancellationToken token)
    {
        try
        {
            var page = await _netease.SearchCatalogAsync(query, PageSize, _neteaseOffset, token);
            return (page, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug("网易云在线搜索异常: {ErrorType}", ex.GetType().Name);
            return (null, ex);
        }
    }

    private async Task<(IReadOnlyList<KugouTrack> Tracks, Exception? Error)> SearchKugouSafeAsync(string query, CancellationToken token)
    {
        try
        {
            var tracks = await _kugou.SearchSongsAsync(query, page: _kugouPage, limit: PageSize, token: token);
            return (tracks, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogDebug("酷狗在线搜索异常: {ErrorType}", ex.GetType().Name);
            return (Array.Empty<KugouTrack>(), ex);
        }
    }

    private static string FormatKugouHint(KugouTrack track)
    {
        string quality = !string.IsNullOrWhiteSpace(track.HashFlac)
            ? ToolUtils.GetString("NeteaseCacheQualityLossless")
            : !string.IsNullOrWhiteSpace(track.Hash320)
                ? ToolUtils.GetString("NeteaseCacheQualityHigh")
                : ToolUtils.GetString("NeteaseCacheQualityStandard");
        return track.Privilege >= 8
            ? $"{quality} · VIP"
            : quality;
    }

    private async Task LoadPlaybackAccessAsync(int sourceId, Dictionary<string, GlobalMusicSearchResult> rows, CancellationToken token)
    {
        try
        {
            foreach (var batch in rows.Keys.Chunk(PageSize))
            {
                var access = await _netease.GetPlaybackAccessAsync(sourceId, batch, token);
                token.ThrowIfCancellationRequested();
                foreach (var (id, status) in access)
                    if (rows.TryGetValue(id, out var result)) result.SetPlaybackAccess(status);
                _play.NotifyCanExecuteChanged();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogDebug("网易云播放权限查询失败: ErrorType={ErrorType}", exception.GetType().Name);
        }
    }

    private async Task LoadIndexedAsync(string query, CancellationToken token)
    {
        var sources = await _database.GetWebDavSourcesAsync();
        token.ThrowIfCancellationRequested();
        var webDavNames = new Dictionary<int, string>();
        foreach (var source in sources)
            if (source.Enabled)
                webDavNames[source.Id] = SourceLabel("WebDAV", source.Name);

        string local = ToolUtils.GetString("MusicSourceLocal");
        List<GlobalMusicSearchResult> matches = [];
        foreach (var music in _app.SongsSource)
        {
            if (music.IsDetached) continue;
            if (music.SourceId == 0)
            {
                if (LibraryProjectionService.MusicMatchesSearch(music, query))
                    matches.Add(new(music, MusicSourceKind.Local, local, _play));
            }
            else if (webDavNames.TryGetValue(music.SourceId, out string? name)
                && LibraryProjectionService.MusicMatchesSearch(music, query))
            {
                matches.Add(new(music, MusicSourceKind.WebDav, name, _play));
            }
        }
        AppendResults(matches);
    }

    private void AddIndexedNetease(string query)
    {
        if (!_netease.IsLoggedIn || _netease.SourceId == 0) return;
        int sourceId = _netease.SourceId;
        string name = NeteaseLabel(_netease.Account?.Nickname);
        List<GlobalMusicSearchResult> matches = [];
        foreach (var music in _app.SongsSource)
        {
            if (music.SourceId != sourceId || music.IsDetached || !_neteaseLibraryTracks.TryAdd(music.Path, music)) continue;
            if (!LibraryProjectionService.MusicMatchesSearch(music, query)) continue;
            var result = CreateNeteaseResult(music, name);
            _shownNeteasePaths.Add(music.Path, result);
            matches.Add(result);
        }
        AppendResults(matches);
    }

    private void AddIndexedKugou(string query)
    {
        if (!_kugou.IsLoggedIn || _kugou.SourceId == 0) return;
        int sourceId = _kugou.SourceId;
        string name = KugouLabel(_kugou.Account?.Nickname);
        List<GlobalMusicSearchResult> matches = [];
        foreach (var music in _app.SongsSource)
        {
            if (music.SourceId != sourceId || music.IsDetached || !_kugouLibraryTracks.TryAdd(music.Path, music)) continue;
            if (!LibraryProjectionService.MusicMatchesSearch(music, query)) continue;
            var result = new GlobalMusicSearchResult(music, MusicSourceKind.Kugou, name, _play);
            _shownKugouPaths.Add(music.Path, result);
            matches.Add(result);
        }
        AppendResults(matches);
    }

    private GlobalMusicSearchResult CreateNeteaseResult(Music music, string name)
    {
        var result = new GlobalMusicSearchResult(music, MusicSourceKind.Netease, name, _play);
        UpdatePlaylistBadge(result);
        return result;
    }

    private void UpdatePlaylistBadge(GlobalMusicSearchResult result)
    {
        if (!result.IsNetease) return;
        var snapshot = _playlistSnapshot;
        result.IsInNeteasePlaylist = snapshot?.SourceId == result.Music.SourceId
            && NeteaseLibraryService.ParseSongId(result.Music.Path) is { } id && snapshot.Contains(id);
    }

    private void ApplyPlaylistSnapshot(NeteasePlaylistSnapshot? snapshot)
    {
        _playlistSnapshot = snapshot;
        foreach (var result in _allResults) UpdatePlaylistBadge(result);
    }

    private async Task RefreshPlaylistBadgesAsync(int sourceId, int version)
    {
        try
        {
            await _tasks.RunAsync(async token =>
            {
                var snapshot = await _collections.GetAsync(sourceId, token);
                if (version == _searchVersion && _app.CanPublishState && !token.IsCancellationRequested)
                    ApplyPlaylistSnapshot(snapshot);
            });
        }
        catch (OperationCanceledException) when (!_app.CanPublishState) { }
        catch (Exception exception)
        {
            _logger.LogDebug("读取网易云歌单标记失败: ErrorType={ErrorType}", exception.GetType().Name);
        }
    }

    internal async Task<IReadOnlyList<GlobalSearchPlaylistChoice>?> GetPlaylistChoicesAsync(GlobalMusicSearchResult result)
    {
        if (!_app.CanPublishState || !result.IsNetease ||
            NeteaseLibraryService.ParseSongId(result.Music.Path) is not { } songId) return null;
        IReadOnlyList<GlobalSearchPlaylistChoice>? choices = null;
        int version = _searchVersion;
        try
        {
            await _tasks.RunAsync(async token =>
            {
                var snapshot = await _collections.GetAsync(result.Music.SourceId, token);
                if (snapshot is null || token.IsCancellationRequested || version != _searchVersion) return;
                ApplyPlaylistSnapshot(snapshot);
                var items = new List<GlobalSearchPlaylistChoice>(snapshot.Playlists.Count);
                foreach (var playlist in snapshot.Playlists)
                    items.Add(new(playlist.Playlist.Id, playlist.Playlist.Name, playlist.SongIds.Contains(songId)));
                choices = items;
            });
        }
        catch (OperationCanceledException) when (!_app.CanPublishState) { }
        catch (Exception exception)
        {
            _logger.LogWarning("读取自建网易云歌单失败: ErrorType={ErrorType}", exception.GetType().Name);
        }
        return choices;
    }

    private async Task AddToPlaylistAsync(GlobalSearchPlaylistSelection? selection)
    {
        if (!_app.CanPublishState || selection is not { Result.IsNetease: true } ||
            NeteaseLibraryService.ParseSongId(selection.Result.Music.Path) is not { } songId) return;
        try
        {
            await _tasks.RunAsync(async token =>
            {
                var receipt = await _collections.AddAsync(selection.Result.Music.SourceId, selection.PlaylistId, songId, token);
                if (token.IsCancellationRequested || !_app.CanPublishState) return;
                if (receipt is null)
                {
                    ReportPlaylistResult(ToolUtils.GetString("NeteaseSongCollectFailed"));
                    return;
                }

                ApplyPlaylistSnapshot(receipt.Snapshot);
                UpdatePlaylistBadge(selection.Result);
                string key = receipt.LibraryUpdated ? "NeteaseSongCollectedIn" : "NeteaseSongCollectedCloudOnly";
                ReportPlaylistResult(string.Format(ToolUtils.GetString(key), receipt.PlaylistName));
            });
        }
        catch (OperationCanceledException) when (!_app.CanPublishState) { }
        catch (Services.Netease.NeteasePrimaryAccountRequiredException required)
        {
            if (_app.CanPublishState)
                ReportPlaylistResult(string.Format(ToolUtils.GetString("NeteasePrimaryRequired"), required.PrimaryNickname));
        }
        catch (Exception exception)
        {
            _logger.LogWarning("添加到网易云歌单失败: ErrorType={ErrorType}", exception.GetType().Name);
            if (_app.CanPublishState) ReportPlaylistResult(ToolUtils.GetString("NeteaseSongCollectFailed"));
        }
    }

    private void ReportPlaylistResult(string message)
    {
        _app.InfoBarTitle = ToolUtils.GetString("NeteaseSongCollect");
        _app.InfoBarMessage = message;
        _app.InfoBarIsOpen = true;
    }

    private static string NeteaseLabel(string? name) => SourceLabel(ToolUtils.GetString("NeteaseSourceTitle"), name);
    private static string KugouLabel(string? name) => SourceLabel(ToolUtils.GetString("KugouSourceName"), name);

    private static string SourceLabel(string platform, string? name)
        => string.IsNullOrWhiteSpace(name) || string.Equals(platform, name, StringComparison.OrdinalIgnoreCase)
            ? platform : $"{platform} · {name}";

    private Task PlayAsync(GlobalMusicSearchResult? result)
    {
        if (result is not { CanPlay: true } || !_app.CanStartPlayback) return Task.CompletedTask;
        var music = result.Music;
        if (result.IsNetease && (!_netease.IsLoggedIn || _netease.SourceId != music.SourceId)) return Task.CompletedTask;
        // 每次播放保留所点击结果的来源，避免同名歌曲切到另一个平台版本。
        _app.SetBrowseQueue(new([music]), exactFiles: true, sourceScope: music.SourceId);
        _app.State.Queue.ContinueWithRadio = true;
        return _playback.PlayAsync(music, exactVersion: true);
    }

    private void PublishBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(HasNoResults));
        LoadMoreCommand.NotifyCanExecuteChanged();
    }
}
