using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using CommunityToolkit.WinUI;
using System.Diagnostics;
using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

/// <summary>独立目录浏览页的会话状态；离开页面后取消读取并解绑曲库通知。</summary>
public partial class FolderViewModel : ObservableObject
{
    private readonly MusicDatabaseService _database;
    private readonly LibraryProjectionService _projections;
    private readonly NeteaseLibraryService _netease;
    private readonly NeteaseSourceViewModel _neteaseSync;
    private readonly FolderAccessService _folderAccess;
    private readonly NeteaseSourceService _neteaseSource;
    private readonly KugouLibraryService _kugou;
    private readonly KugouSourceViewModel _kugouSync;
    private readonly KugouSourceService _kugouSource;
    private readonly ApplicationTasks _tasks;
    private FolderLocation? _pendingLocation;
    private int _activationRevision;
    private FolderLocation _cacheFolder = CreateCacheFolder();
    private static FolderLocation CreateCacheFolder() => new(0, AppPaths.NeteaseCache, ToolUtils.GetString("NeteaseCacheFolder"))
        { CacheDirectories = AppPaths.NeteaseCacheDirectories };
    private readonly ILogger<FolderViewModel> _logger;
    private FolderBrowserIndex _index = new();
    private readonly record struct IndexKey(long LibraryVersion, long FolderRevision, int SourceFilter);
    private IndexKey? _indexKey;
    private long _folderRevision;
    private long _lastIndexBuilt;
    private CancellationTokenSource? _read;
    private bool _active;
    private bool _stopped;
    private bool _refreshPending;
    private Task _loadTask = Task.CompletedTask;
    private Task _songsTask = Task.CompletedTask;
    private int _navigationRevision;
    private List<FolderLocation> _playlists = [];
    private string _cachePlatformFilter = "All";
    private int _cacheTotalCount;
    private int _cacheNeteaseCount;
    private int _cacheKugouCount;

    public AppViewModel AppViewModel { get; }
    public MusicBrowseViewModel MusicBrowseViewModel { get; }
    public BulkObservableCollection<FolderBrowserNode> Roots { get; } = [];
    public BulkObservableCollection<FolderBrowserNode> VisibleNodes { get; } = [];
    public FolderBrowserNode? SelectedNode { get; private set => SetProperty(ref field, value); }
    public string Title { get; private set => SetProperty(ref field, value); } = ToolUtils.GetString("FolderBrowserTitle");
    public string CurrentPath { get; private set => SetProperty(ref field, value); } = string.Empty;
    public string Summary { get; private set => SetProperty(ref field, value); } = string.Empty;
    public string Error { get; private set => SetProperty(ref field, value); } = string.Empty;
    public bool IsLoading { get; private set => SetProperty(ref field, value); }
    public bool IsLoadingSongs { get; private set => SetProperty(ref field, value); }
    public bool IsBusy => IsLoading || IsLoadingSongs;
    public bool IsEmpty => !IsBusy && Error.Length == 0 && AppViewModel.FolderSongs.Count == 0;
    public bool ShowAddFolder => Roots.Count == 0 || (Roots.Count == 1 && Roots[0].Location == _cacheFolder);
    public bool CanOpenCacheFolder => SelectedNode?.Location == _cacheFolder;
    public bool IsNeteasePlaylist => SelectedNode?.Location.PlaylistOrder is not null;
    public bool IsCacheFilterAll => _cachePlatformFilter == "All";
    public bool IsCacheFilterNetease => _cachePlatformFilter == "Netease";
    public bool IsCacheFilterKugou => _cachePlatformFilter == "Kugou";
    public string CacheFilterAllLabel => $"{ToolUtils.GetString("GlobalSearchFilterAll")} ({_cacheTotalCount})";
    public string CacheFilterNeteaseLabel => $"{ToolUtils.GetString("HomePlatformNetease")} ({_cacheNeteaseCount})";
    public string CacheFilterKugouLabel => $"{ToolUtils.GetString("HomePlatformKugou")} ({_cacheKugouCount})";
    public bool HasSongs => !IsBusy && Error.Length == 0 && AppViewModel.FolderSongs.Count > 0;
    // 会话内保留分栏比例；GridSplitter 的两列通过双向绑定共享同一份布局状态。
    public GridLength FolderColumnWidth { get; set => SetProperty(ref field, value); } = new(1, GridUnitType.Star);
    public GridLength SongsColumnWidth { get; set => SetProperty(ref field, value); } = new(3, GridUnitType.Star);
    public string ResizePanesLabel => ToolUtils.GetString("FolderBrowserResizePanes");
    public string PageTitle => ToolUtils.GetString("FolderBrowserTitle");
    public string EmptyTitle => ToolUtils.GetString("FolderBrowserEmpty");
    public string EmptyHint => ToolUtils.GetString("FolderBrowserEmptyHint");
    public string RetryLabel => ToolUtils.GetString("FolderBrowserRetry");

    public FolderViewModel(MusicBrowseViewModel musicBrowseViewModel, AppViewModel appViewModel,
        MusicDatabaseService database, LibraryProjectionService projections, NeteaseLibraryService netease,
        NeteaseSourceViewModel neteaseSync, FolderAccessService folderAccess, NeteaseSourceService neteaseSource,
        KugouLibraryService kugou, KugouSourceViewModel kugouSync, KugouSourceService kugouSource,
        ApplicationTasks tasks, ILogger<FolderViewModel> logger)
    {
        MusicBrowseViewModel = musicBrowseViewModel;
        AppViewModel = appViewModel;
        _database = database;
        _projections = projections;
        _netease = netease;
        _neteaseSync = neteaseSync;
        _folderAccess = folderAccess;
        _neteaseSource = neteaseSource;
        _kugou = kugou;
        _kugouSync = kugouSync;
        _kugouSource = kugouSource;
        _tasks = tasks;
        _logger = logger;
    }

    public Task ActivateAsync()
    {
        if (_stopped || _active) return _loadTask;
        _active = true;
        _activationRevision++;
        foreach (var location in _index.GetExpandedLocations())
            if (_index.Find(location) is { } expanded) expanded.IsExpanded = false;
        SelectedNode = null;
        AppViewModel.State.Browse.CurrentFolder = _pendingLocation;
        _pendingLocation = null;
        AppData.CurrentPage = typeof(View.FolderBrowsePage);
        AppViewModel.PageType = "folder";
        AppViewModel.IsBackBtnEnable = false;
        _projections.RefreshRequested += LibraryChanged;
        AppViewModel.SongsSourceChanged += LibraryChanged;
        AppViewModel.State.Browse.PropertyChanged += BrowseChanged;
        AppViewModel.FolderSongs.CollectionChanged += SongsChanged;
        IsLoading = true;
        Error = string.Empty;
        PublishAvailability();
        var key = CurrentIndexKey();
        // Warm entry can show a recent tree immediately. Versioned writes invalidate it;
        // a short lifetime also picks up source names changed independently of the library.
        if (_indexKey == key && Stopwatch.GetElapsedTime(_lastIndexBuilt) < TimeSpan.FromSeconds(15))
        {
            IsLoading = false;
            PublishIndex(_index);
        }
        else
        {
            // Do not show the previous source's rows while rebuilding.
            Roots.Clear();
            VisibleNodes.Clear();
            RequestRefresh();
        }
        int activation = _activationRevision;
        App.MainWindow.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_active && activation == _activationRevision)
            {
                _ = _neteaseSync.TryAutoSyncAsync();
                _ = _kugouSync.TryAutoSyncAsync();
            }
        });
        return _loadTask;
    }

    /// <summary>来源增删后由外部触发重新读取目录与歌单根。</summary>
    public void RefreshFolders()
    {
        _folderRevision++;
        RequestRefresh();
    }

    private IndexKey CurrentIndexKey() => new(AppViewModel.State.Library.Version,
        _folderRevision, AppViewModel.State.Browse.SourceFilterId);

    private void RequestRefresh()
    {
        if (!_active || _stopped) return;
        _refreshPending = true;
        if (_read is { IsCancellationRequested: false }) return;
        var request = new CancellationTokenSource();
        _read = request;
        // 新会话等待上一次读取收尾；关闭时等待此链，取消不代表 SQLite 已停止。
        _loadTask = LoadAsync(_loadTask, request);
    }

    private async Task LoadAsync(Task previous, CancellationTokenSource request)
    {
        try
        {
            await previous;
            var dispatcher = App.MainWindow.DispatcherQueue;
            var token = request.Token;
            await dispatcher.EnqueueAsync(static () => { }, DispatcherQueuePriority.Low);
            while (_active && !token.IsCancellationRequested && _refreshPending)
            {
                _refreshPending = false;
                var key = CurrentIndexKey();
                long started = Stopwatch.GetTimestamp();
                var roots = await _database.GetFolders();
                var playlists = await _netease.GetPlaylistFoldersAsync();
                playlists.AddRange(await _kugou.GetPlaylistFoldersAsync());
                var names = new Dictionary<int, string>();
                foreach (var source in await _database.Sources.ListAsync()) names[source.Id] = source.Name;
                var primaryIds = await _database.GetPrimaryOnlineSourceIdsAsync();
                if (!IsReadCurrent(request)) return;
                if (key != CurrentIndexKey()) { _refreshPending = true; continue; }

                // Only copy value data on the UI thread. No live Music or UI collection
                // crosses to the worker, which owns the new index until publication.
                List<FolderBrowserIndex.TrackDirectory> directories = [];
                foreach (var song in AppViewModel.SongsSource)
                    if (!string.IsNullOrWhiteSpace(song.FolderPath))
                        directories.Add(new(song.SourceId, song.FolderPath, song.LastLevelFolderPath ?? ""));
                var cache = CreateCacheFolder();
                var next = await Task.Run(() =>
                {
                    var index = new FolderBrowserIndex();
                    index.Rebuild(directories, roots, key.SourceFilter, playlists, cache, names, primaryIds, token);
                    return index;
                }, token);
                if (!IsReadCurrent(request)) return;
                if (key != CurrentIndexKey()) { _refreshPending = true; continue; }
                _cacheFolder = cache;
                _playlists = playlists;
                PublishIndex(next);
                _indexKey = key;
                _lastIndexBuilt = Stopwatch.GetTimestamp();
                _logger.LogInformation("Playlist library prepared in {Milliseconds:F1} ms, {Directories} folder song rows, {Playlists} playlists",
                    Stopwatch.GetElapsedTime(started).TotalMilliseconds, directories.Count, playlists.Count);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _logger.LogError(exception, "加载目录浏览器失败");
            if (_active && !request.IsCancellationRequested) Error = ToolUtils.GetString("FolderBrowserLoadError");
        }
        finally
        {
            if (ReferenceEquals(_read, request))
            {
                _read = null;
                IsLoading = false;
                PublishAvailability();
            }
            request.Dispose();
        }
    }

    private bool IsReadCurrent(CancellationTokenSource request) =>
        _active && !request.IsCancellationRequested && ReferenceEquals(_read, request);

    public void Deactivate()
    {
        if (!_active) return;
        _active = false;
        _activationRevision++;
        _navigationRevision++;
        IsLoadingSongs = false;
        _read?.Cancel();
        _projections.RefreshRequested -= LibraryChanged;
        AppViewModel.SongsSourceChanged -= LibraryChanged;
        AppViewModel.State.Browse.PropertyChanged -= BrowseChanged;
        AppViewModel.FolderSongs.CollectionChanged -= SongsChanged;
    }

    public async Task StopAsync()
    {
        _stopped = true;
        Deactivate();
        await Task.WhenAll(_loadTask, _songsTask);
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        Deactivate();
        await ActivateAsync();
    }

    private void LibraryChanged() => RequestRefresh();
    private void BrowseChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(AppViewModel.State.Browse.SourceFilterId)) RequestRefresh();
    }
    private void PublishIndex(FolderBrowserIndex next)
    {
        var state = AppViewModel.State;
        if (state.Browse.CurrentFolder?.CacheDirectories is not null)
            state.Browse.CurrentFolder = _cacheFolder;
        var previousNode = SelectedNode;
        if (!ReferenceEquals(_index, next))
        {
            foreach (var location in _index.GetExpandedLocations())
                if (next.Find(location) is { } expandedNode) expandedNode.IsExpanded = true;
            _index = next;
        }
        var selected = _index.Find(state.Browse.CurrentFolder);
        // 当前目录被移除时退到仍存在的最近祖先。
        for (var ancestor = previousNode?.Parent; selected is null && ancestor is not null; ancestor = ancestor.Parent)
            selected = _index.Find(ancestor.Location);
        Roots.FillFrom(CollectionsMarshal.AsSpan(_index.Roots));
        RebuildVisibleNodes();
        if (selected is null)
        {
            foreach (var root in Roots)
            {
                if (root.Location == _cacheFolder) continue;
                selected = root;
                break;
            }
        }
        Navigate(selected ?? (Roots.Count > 0 ? Roots[0] : null));
    }

    [RelayCommand]
    private void SelectFolder(FolderBrowserNode? node)
    {
        var current = _index.Find(node?.Location);
        if (current is not null && !ReferenceEquals(current, SelectedNode)) Navigate(current);
    }

    [RelayCommand(CanExecute = nameof(CanNavigateIntoFolder))]
    private void NavigateIntoFolder(FolderBrowserNode? node)
    {
        if (node is not { HasChildren: true }) return;
        if (node.IsExpanded) SelectFolder(node.Children[0]);
        else ExpandFolder(node);
    }

    private static bool CanNavigateIntoFolder(FolderBrowserNode? node) => node?.HasChildren == true;

    [RelayCommand(CanExecute = nameof(CanNavigateOutOfFolder))]
    private void NavigateOutOfFolder(FolderBrowserNode? node)
    {
        if (node is null) return;
        if (node.IsExpanded) CollapseFolder(node);
        else if (node.Parent is not null) SelectFolder(node.Parent);
    }

    private static bool CanNavigateOutOfFolder(FolderBrowserNode? node)
        => node is not null && (node.IsExpanded || node.Parent is not null);

    public void ExpandFolder(FolderBrowserNode node)
    {
        if (node.IsExpanded || !node.HasChildren) return;
        node.IsExpanded = true;
        int index = VisibleNodes.IndexOf(node);
        if (index < 0) return;
        List<FolderBrowserNode> descendants = [];
        Stack<FolderBrowserNode> pending = new();
        PushChildren(node, pending);
        while (pending.TryPop(out var current))
        {
            descendants.Add(current);
            if (current.IsExpanded) PushChildren(current, pending);
        }
        VisibleNodes.InsertRangeWithItemNotifications(index + 1, descendants);
        // 收起会移除列表选择；只有选中项重新可见时才重新推送。
        if (SelectedNode is { } selected && VisibleNodes.Contains(selected))
            for (var current = selected; current is not null; current = current.Parent)
                if (ReferenceEquals(current, node))
                {
                    OnPropertyChanged(nameof(SelectedNode));
                    break;
                }
    }

    public void CollapseFolder(FolderBrowserNode node)
    {
        if (!node.IsExpanded) return;
        node.IsExpanded = false;
        int index = VisibleNodes.IndexOf(node);
        if (index < 0) return;
        int descendant = index + 1;
        while (descendant < VisibleNodes.Count && VisibleNodes[descendant].Depth > node.Depth) descendant++;
        VisibleNodes.RemoveRangeWithItemNotifications(index + 1, descendant - index - 1);
    }

    private void RebuildVisibleNodes()
    {
        List<FolderBrowserNode> rows = [];
        Stack<FolderBrowserNode> pending = new();
        for (int i = _index.Roots.Count - 1; i >= 0; i--) pending.Push(_index.Roots[i]);
        while (pending.TryPop(out var current))
        {
            rows.Add(current);
            if (current.IsExpanded) PushChildren(current, pending);
        }
        VisibleNodes.FillFrom(CollectionsMarshal.AsSpan(rows));
    }

    private static void PushChildren(FolderBrowserNode node, Stack<FolderBrowserNode> pending)
    {
        for (int i = node.Children.Count - 1; i >= 0; i--) pending.Push(node.Children[i]);
    }

    internal async Task<FolderLocation?> FindTrackLocationAsync(Music music, string? originPath)
    {
        if (NeteaseLibraryService.ParseSongId(music.Path) is not null || KugouLibraryService.IsKugouPath(music.Path))
        {
            List<FolderLocation> playlists;
            if (_active && !IsLoading)
            {
                playlists = _playlists;
            }
            else
            {
                playlists = await _netease.GetPlaylistFoldersAsync();
                playlists.AddRange(await _kugou.GetPlaylistFoldersAsync());
            }
            FolderLocation? fallback = null;
            foreach (var playlist in playlists)
            {
                if (!playlist.Matches(music)) continue;
                if (playlist.Path == originPath) return playlist;
                fallback ??= playlist;
            }
            return fallback;
        }

        string path = FolderLocation.Normalize(music.FolderPath, music.SourceId);
        return path.Length > 0 ? new FolderLocation(music.SourceId, path, music.LastLevelFolderPath ?? path) : null;
    }

    internal async Task<bool> SelectLocationAsync(FolderLocation location)
    {
        int activation = _activationRevision;
        await _loadTask;
        if (!_active || activation != _activationRevision || _index.Find(location) is not { } node) return false;
        var collapsed = new Stack<FolderBrowserNode>();
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            if (!parent.IsExpanded) collapsed.Push(parent);
        while (collapsed.TryPop(out var parent)) ExpandFolder(parent);
        if (!ReferenceEquals(SelectedNode, node)) Navigate(node);
        int revision = _navigationRevision;
        await _songsTask;
        return _active && activation == _activationRevision && revision == _navigationRevision;
    }

    internal async Task RemovePlaylistAsync(FolderBrowserNode? node)
    {
        if (!_active || node is not { IsCloudPlaylist: true } || LibraryOperationGate.IsBusy) return;
        var target = _index.Find(node.Location);
        if (target is not { IsCloudPlaylist: true }) return;
        int activation = _activationRevision;
        int sourceId = target.Location.SourceId;
        string message = string.Format(ToolUtils.GetString("LocalPlaylistRemoveConfirm"), target.Name);
        if (!await DialogHelper.ShowConfirmAsync(App.MainWindow.Content.XamlRoot, "LocalPlaylistRemoveTitle", message)) return;
        if (!_active || activation != _activationRevision || !AppViewModel.CanPublishState) return;
        try
        {
            await _tasks.RunCommittedAsync(async () =>
            {
                if (target.IsNeteasePlaylist && target.Location.NeteasePlaylistId is long playlistId)
                    await _neteaseSource.RemovePlaylistLocallyAsync(sourceId, playlistId, CancellationToken.None);
                else if (target.IsKugouPlaylist && !string.IsNullOrWhiteSpace(target.Location.CloudPlaylistId))
                    await _kugouSource.RemovePlaylistLocallyAsync(sourceId, target.Location.CloudPlaylistId, CancellationToken.None);
                if (AppViewModel.CanPublishState) RefreshFolders();
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "移除本地歌单失败");
            if (_active && AppViewModel.CanPublishState) Error = ToolUtils.GetString("LocalPlaylistRemoveFailed");
        }
    }

    internal void SelectCacheLocation()
    {
        _cacheFolder = CreateCacheFolder();
        if (_active && _index.Find(_cacheFolder) is { } node)
            Navigate(node);
        else
        {
            _pendingLocation = _cacheFolder;
            AppViewModel.State.Browse.CurrentFolder = _cacheFolder;
        }
    }

    private void Navigate(FolderBrowserNode? node)
    {
        if (!_active) return;
        SelectedNode = node;
        OnPropertyChanged(nameof(CanOpenCacheFolder));
        OnPropertyChanged(nameof(IsNeteasePlaylist));
        // 清除不同目录的可操作列表，防止异步排序期间播放到上一个目录。
        if (AppViewModel.State.Browse.CurrentFolder?.Identity != node?.Location.Identity)
            _projections.ClearSongCollection(AppViewModel.FolderSongs);
        AppViewModel.State.Browse.CurrentFolder = node?.Location;
        Title = node?.Name ?? PageTitle;
        CurrentPath = node?.Path ?? string.Empty;
        int revision = ++_navigationRevision;
        IsLoadingSongs = node is not null && (node.DirectSongCount > 0 || CanOpenCacheFolder);
        if (IsLoadingSongs)
            _songsTask = LoadSongsAsync(revision);
        else if (AppViewModel.FolderSongs.Count > 0)
            _projections.ClearSongCollection(AppViewModel.FolderSongs);
        PublishAvailability();
    }
    [RelayCommand]
    private void SetCachePlatformFilter(string? filter)
    {
        string normalized = filter is "Netease" or "Kugou" ? filter : "All";
        if (_cachePlatformFilter == normalized) return;
        _cachePlatformFilter = normalized;
        NotifyCacheFilterProperties();
        if (CanOpenCacheFolder)
        {
            int revision = ++_navigationRevision;
            IsLoadingSongs = true;
            _songsTask = LoadSongsAsync(revision);
        }
    }

    private void NotifyCacheFilterProperties()
    {
        OnPropertyChanged(nameof(IsCacheFilterAll));
        OnPropertyChanged(nameof(IsCacheFilterNetease));
        OnPropertyChanged(nameof(IsCacheFilterKugou));
        OnPropertyChanged(nameof(CacheFilterAllLabel));
        OnPropertyChanged(nameof(CacheFilterNeteaseLabel));
        OnPropertyChanged(nameof(CacheFilterKugouLabel));
    }

    private async Task LoadSongsAsync(int revision)
    {
        try
        {
            if (CanOpenCacheFolder)
            {
                List<Music> allCached = [];
                int neteaseCount = 0;
                int kugouCount = 0;
                foreach (var music in AppViewModel.SongsSource)
                {
                    if (music.IsDetached || music.IsMissing || !_cacheFolder.Matches(music)) continue;
                    var platform = music.CachePlatform ?? NeteaseCacheMarkers.DetectCachePlatform(music.Path);
                    if (platform is not null && music.CachePlatform != platform)
                        music.CachePlatform = platform;
                    if (platform == MusicSourceKind.Kugou) kugouCount++;
                    else if (platform == MusicSourceKind.Netease) neteaseCount++;
                    allCached.Add(music);
                }
                _cacheTotalCount = allCached.Count;
                _cacheNeteaseCount = neteaseCount;
                _cacheKugouCount = kugouCount;
                NotifyCacheFilterProperties();

                IEnumerable<Music> filtered = _cachePlatformFilter switch
                {
                    "Netease" => allCached.Where(static m => m.CachePlatform == MusicSourceKind.Netease),
                    "Kugou" => allCached.Where(static m => m.CachePlatform == MusicSourceKind.Kugou),
                    _ => allCached,
                };
                // 「我的缓存」默认严格按缓存时间倒序排列（最新缓存优先）。
                var ordered = filtered
                    .OrderByDescending(static m => m.CreateTime > DateTime.MinValue ? m.CreateTime : m.UpdateTime)
                    .ThenByDescending(static m => m.Id)
                    .ToList();
                if (_active && revision == _navigationRevision)
                    AppViewModel.FolderSongs.FillFrom(CollectionsMarshal.AsSpan(ordered));
                return;
            }

            await _projections.UpdateSongCollectionsAsync(AppViewModel.FolderSongs, SongViewType.Folder,
                music => AppViewModel.State.Browse.CurrentFolder?.Matches(music) == true);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "加载当前目录歌曲失败");
            if (_active && revision == _navigationRevision) Error = ToolUtils.GetString("FolderBrowserLoadError");
        }
        finally
        {
            if (_active && revision == _navigationRevision)
            {
                IsLoadingSongs = false;
                PublishAvailability();
            }
        }
    }

    [RelayCommand]
    private async Task OpenCacheFolderAsync()
    {
        if (!CanOpenCacheFolder) return;
        try
        {
            await Task.Run(() => System.IO.Directory.CreateDirectory(_cacheFolder.Path));
            await _folderAccess.OpenAsync(_cacheFolder.Path);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "打开网易云缓存目录失败");
            AppViewModel.InfoBarTitle = ToolUtils.GetString("Error");
            AppViewModel.InfoBarMessage = ToolUtils.GetString("NeteaseCacheOpenFailed");
            AppViewModel.InfoBarIsOpen = true;
        }
    }

    private void SongsChanged(object? sender, NotifyCollectionChangedEventArgs args) => PublishAvailability();
    private void PublishAvailability()
    {
        Summary = string.Format(ToolUtils.GetString("FolderBrowserSummary"), AppViewModel.FolderSongs.Count);
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HasSongs));
        OnPropertyChanged(nameof(ShowAddFolder));
    }
}
