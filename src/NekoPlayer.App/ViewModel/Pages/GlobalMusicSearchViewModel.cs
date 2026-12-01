using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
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
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

internal sealed record GlobalSearchPlaylistChoice(long Id, string Name, bool ContainsSong);
internal sealed record GlobalSearchPlaylistSelection(GlobalMusicSearchResult Result, long PlaylistId);

public sealed class GlobalMusicSearchResult : ObservableObject
{
    private NeteasePlaybackAccess? _access;
    private int _neteaseFee;
    internal Music Music { get; }
    internal MusicSourceKind Kind { get; }

    public string Title => Music.Title;
    public string Author => Music.Author;
    public string Album => Music.Album;
    public string SourceName { get; }
    public bool IsNetease => Kind == MusicSourceKind.Netease;
    public string SourceGlyph => Kind == MusicSourceKind.Local ? "\uE8B7" : "\uE753";
    public bool CanPlay => !Music.IsDetached &&
        (Kind == MusicSourceKind.WebDav || Music.IsPlayable && _access?.Availability != NeteaseAvailability.Unavailable);

    public string PlaybackLabel
    {
        get
        {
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

    internal void SetPlaybackAccess(NeteasePlaybackAccess access)
    {
        if (_access == access) return;
        _access = access;
        OnPropertyChanged(nameof(PlaybackLabel));
        OnPropertyChanged(nameof(CanPlay));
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
    }
}

/// <summary>全站搜索使用独立结果集。在线搜索结果只在当前页面和播放队列中使用。</summary>
public sealed class GlobalMusicSearchViewModel : ObservableObject
{
    private const int PageSize = 30;
    private readonly BulkObservableCollection<GlobalMusicSearchResult> _results = [];
    private readonly Dictionary<string, Music> _neteaseLibraryTracks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GlobalMusicSearchResult> _shownNeteasePaths = new(StringComparer.Ordinal);
    private readonly AppViewModel _app;
    private readonly MusicDatabaseService _database;
    private readonly NeteaseSourceService _netease;
    private readonly NeteaseSongCollections _collections;
    private readonly PlaybackCoordinator _playback;
    private readonly ApplicationTasks _tasks;
    private readonly ILogger<GlobalMusicSearchViewModel> _logger;
    private readonly IAsyncRelayCommand<GlobalMusicSearchResult> _play;
    private CancellationTokenSource? _request;
    private int _onlineOffset;
    private int _searchVersion;
    private NeteasePlaylistSnapshot? _playlistSnapshot;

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
    public IAsyncRelayCommand LoadMoreCommand { get; }
    internal IAsyncRelayCommand<GlobalSearchPlaylistSelection> AddToPlaylistCommand { get; }

    internal GlobalMusicSearchViewModel(AppViewModel app, MusicDatabaseService database, NeteaseSourceService netease,
        NeteaseSongCollections collections, PlaybackCoordinator playback, ApplicationTasks tasks, ILogger<GlobalMusicSearchViewModel> logger)
    {
        _app = app;
        _database = database;
        _netease = netease;
        _collections = collections;
        _playback = playback;
        _tasks = tasks;
        _logger = logger;
        Results = new(_results);
        _play = new AsyncRelayCommand<GlobalMusicSearchResult>(PlayAsync, item => item?.CanPlay == true,
            AsyncRelayCommandOptions.AllowConcurrentExecutions);
        LoadMoreCommand = new AsyncRelayCommand(() => StartRequest(initial: false), () => HasMore && !IsBusy);
        AddToPlaylistCommand = new AsyncRelayCommand<GlobalSearchPlaylistSelection>(AddToPlaylistAsync);
    }

    public Task SearchAsync(string query)
    {
        query = query.Trim();
        if (query.Length == 0 || !_app.CanPublishState) return Task.CompletedTask;
        CancelSearch();
        Input = Query = query;
        _onlineOffset = 0;
        HasMore = false;
        _results.Clear();
        _neteaseLibraryTracks.Clear();
        _shownNeteasePaths.Clear();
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
                    await _netease.RefreshOnLoadAsync(token);
                    token.ThrowIfCancellationRequested();
                    AddIndexedNetease(query);
                    if (_netease.IsLoggedIn && _netease.SourceId != 0)
                        _ = RefreshPlaylistBadgesAsync(_netease.SourceId, _searchVersion);
                }

                var page = await _netease.SearchCatalogAsync(query, PageSize, _onlineOffset, token);
                token.ThrowIfCancellationRequested();
                if (page is null)
                {
                    HasMore = false;
                    return;
                }

                string name = NeteaseLabel(page.SourceName);
                var accessRows = new Dictionary<string, GlobalMusicSearchResult>(StringComparer.Ordinal);
                foreach (var track in page.Tracks)
                {
                    if (!long.TryParse(track.Id, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) continue;
                    string path = NeteaseLibraryService.BuildPath(page.SourceId, track.Id);
                    if (!_shownNeteasePaths.TryGetValue(path, out var result))
                    {
                        var music = _neteaseLibraryTracks.GetValueOrDefault(path) ?? NeteaseLibraryService.ProjectTrack(page.SourceId, track);
                        result = CreateNeteaseResult(music, name);
                        _shownNeteasePaths.Add(path, result);
                        _results.Add(result);
                    }
                    // Indexed results can also use fresh catalog artwork without rewriting the library.
                    if (!string.IsNullOrWhiteSpace(track.CoverUrl)) result.Music.RemoteCoverUrl = track.CoverUrl;
                    result.SetNeteaseFee(track.Fee);
                    if (!result.Music.IsMissing) accessRows.TryAdd(track.Id, result);
                }
                if (initial)
                {
                    int indexedBudget = PageSize;
                    foreach (var result in _shownNeteasePaths.Values)
                    {
                        if (indexedBudget == 0) break;
                        if (!result.Music.IsMissing && NeteaseLibraryService.ParseSongId(result.Music.Path) is { } id
                            && accessRows.TryAdd(id, result)) indexedBudget--;
                    }
                }
                _onlineOffset += page.Tracks.Count;
                HasMore = page.Tracks.Count == PageSize;
                await LoadPlaybackAccessAsync(page.SourceId, accessRows, token);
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
        _results.AddRange(matches);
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
        _results.AddRange(matches);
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
        foreach (var result in _results) UpdatePlaylistBadge(result);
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
        return _playback.PlayAsync(music, exactVersion: true);
    }

    private void PublishBusy(bool busy)
    {
        IsBusy = busy;
        OnPropertyChanged(nameof(HasNoResults));
        LoadMoreCommand.NotifyCanExecuteChanged();
    }
}
