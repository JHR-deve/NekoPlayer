using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Dispatching;
using System.Diagnostics;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;
using WinUIMusicPlayer.Extensions;
using WinUIMusicPlayer.Model;

using WinUIMusicPlayer.State;
using WinUIMusicPlayer.Utils;
using static WinUIMusicPlayer.Utils.ToolUtils;

namespace WinUIMusicPlayer.Services;

public enum SongViewType
{
    All,
    Album,
    Artist,
    Folder,
    Favorite
}

/// <summary>音乐库展示查询的所有者；UI 线程读取稳定库版本，只发布当前查询结果。</summary>
public sealed class LibraryProjectionService(AppState state, LibraryQueries queries, ILogger<LibraryProjectionService> logger)
{
    public event Action? RefreshRequested;
    public void RequestRefresh() => RefreshRequested?.Invoke();
    private List<Music> SongsSource => state.Library.Songs;
    private string SearchText => state.Browse.SearchText;
    private SortOption SelectedSortOption => state.Browse.SelectedSortOption;
    private int CurrentPlayListId => state.Browse.CurrentPlayListId;
    // 仅缓存固定页面投影的键，结果仍由绑定集合持有，不额外复制全库或保留第二份结果。
    private readonly Dictionary<object, QueryKey> _published = new();
    private readonly record struct QueryKey(long Version, string Search, string Sort, string? Group,
        string ArtistSymbols, int Source, FolderLocation? Folder);
    private QueryKey Key(string? group = null, FolderLocation? folder = null) => new(state.Library.Version, SearchText,
        SelectedSortOption?.Tag?.ToString() ?? "DefaultOrder", group, AppSettings.ArtistSplitSymbols,
        folder?.SourceId ?? state.Browse.SourceFilterId, folder);
    private QueryKey SongKey(SongViewType kind) => Key(kind switch
    {
        SongViewType.Album => state.Browse.CurrentAlbumObj?.Album,
        SongViewType.Artist => state.Browse.CurrentArtistObj?.Author,
        _ => null
    }, kind == SongViewType.Folder ? state.Browse.CurrentFolder : null);
    private readonly Dictionary<BulkObservableCollection<Music>, (SongViewType Kind, Func<Music, bool>? Filter)> _requested = new();
    private readonly Dictionary<BulkObservableCollection<Music>, Task> _inflight = new();
    private readonly SemaphoreSlim _computeGate = new(1, 1);
    private bool _stopped;

    /// <summary>清空歌曲投影，并同步使其已发布的查询缓存失效。</summary>
    /// <param name="target">需要清空的歌曲集合。</param>
    /// <remarks>必须在 UI 线程调用；保留在途刷新屏障，由后续请求发布最新目录的结果。</remarks>
    public void ClearSongCollection(BulkObservableCollection<Music> target)
    {
        // 缓存只记录查询键；集合清空后即不再持有该键的结果，不能继续命中缓存。
        _published.Remove(target);
        target.Clear();
    }

    /// <summary>同一列表最多一个在途计算；新请求替换待执行参数，不为每次输入复制音乐库。</summary>
    public Task UpdateSongCollectionsAsync(BulkObservableCollection<Music> target, SongViewType kind, Func<Music, bool>? filterPredicate = null)
    {
        if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping) return Task.CompletedTask;
        var dispatcher = App.MainWindow.DispatcherQueue;
        if (!dispatcher.HasThreadAccess)
            return dispatcher.EnqueueAsync(() => UpdateSongCollectionsAsync(target, kind, filterPredicate));
        _requested[target] = (kind, filterPredicate);
        if (_inflight.TryGetValue(target, out var pending)) return pending;
        if (_published.TryGetValue(target, out var published) && published == SongKey(kind)) return Task.CompletedTask;
        return _inflight[target] = RefreshSongsAsync(target);
    }

    private async Task RefreshSongsAsync(BulkObservableCollection<Music> target)
    {
        // 文件页和选择状态先让出界面线程。
        var dispatcher = App.MainWindow.DispatcherQueue;
        await Task.Yield();
        try
        {
            while (!_stopped && state.Lifecycle.Phase != AppPhase.Stopping)
            {
                await _computeGate.WaitAsync();
                try
                {
                    if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping) return;
                    var request = _requested[target];
                    var key = SongKey(request.Kind);
                    if (_published.TryGetValue(target, out var published) && published == key) return;
                    var rows = ArrayPool<SongRow>.Shared.Rent(Math.Max(1, SongsSource.Count));
                    var result = ArrayPool<Music>.Shared.Rent(Math.Max(1, SongsSource.Count));
                    int count = 0;
                    try
                    {
                        HashSet<int> includedSongs = [];

                        // 在 UI 线程复制字段；后台比较器绝不读取可变 Music 属性或 UI 集合。
                        var songs = SongsSource;
                        bool stale = false;
                        long sliceStarted = Stopwatch.GetTimestamp();
                        for (int i = 0; i < songs.Count; i++)
                        {
                            if (i > 0 && (i & 127) == 0 && Stopwatch.GetElapsedTime(sliceStarted).TotalMilliseconds >= 6)
                            {
                                await dispatcher.EnqueueAsync(static () => { }, DispatcherQueuePriority.Low);
                                if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping) return;
                                if (SongKey(request.Kind) != key)
                                {
                                    stale = true;
                                    break;
                                }
                                sliceStarted = Stopwatch.GetTimestamp();
                            }
                            var music = songs[i];
                            if (!LibraryQueries.MatchesSource(music, key.Source)) continue;

                            if (request.Kind == SongViewType.Folder || music.SongId <= 0)
                            {
                                if (request.Filter is not null && !request.Filter(music)) continue;
                                var row = new SongRow(music);
                                if (key.Folder?.PlaylistOrder?.TryGetValue(music.Id, out int position) == true)
                                    row = row with { PlaylistPosition = position };
                                rows[count++] = row;
                                continue;
                            }
                            if (!includedSongs.Add(music.SongId)) continue;
                            var display = queries.FindDisplayVersion(music.SongId, key.Source) ?? music;

                            if (request.Filter is not null && !request.Filter(display)) continue;
                            bool matchedOtherVersion = false;
                            if (!string.IsNullOrWhiteSpace(key.Search))
                                foreach (var version in queries.GetVersions(music.SongId))
                                    if (LibraryQueries.MatchesSource(version, key.Source) && MusicMatchesSearch(version, key.Search))
                                    { matchedOtherVersion = true; break; }
                            rows[count++] = new SongRow(display) { MatchedOtherVersion = matchedOtherVersion };
                        }
                        if (stale) continue;
                        int written = await Task.Run(() =>
                        {
                            int matches = 0;
                            for (int i = 0; i < count; i++)
                                if (rows[i].Matches(key.Search, request.Kind == SongViewType.Folder)) rows[matches++] = rows[i];
                            Array.Sort(rows, 0, matches, SongRow.Comparer(key.Sort, request.Kind));
                            for (int i = 0; i < matches; i++) result[i] = rows[i].Music;
                            return matches;
                        });
                        if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping) return;
                        if (SongKey(request.Kind) == key && _requested[target].Kind == request.Kind)
                        {
                            target.FillFrom(result.AsSpan(0, written));
                            _published[target] = key;
                            return;
                        }
                    }
                    finally
                    {
                        ArrayPool<SongRow>.Shared.Return(rows, clearArray: true);
                        ArrayPool<Music>.Shared.Return(result, clearArray: true);
                    }
                }
                finally { _computeGate.Release(); }
            }
        }
        catch (Exception ex) { logger.LogError(ex, "刷新音乐列表失败"); }
        finally { _inflight.Remove(target); }
    }

    public async Task StopAsync()
    {
        _stopped = true;
        await Task.WhenAll(_inflight.Values.ToArray());
        _requested.Clear();
        _published.Clear();
    }

    private readonly record struct SongRow(Music Music, string? Title, string? Author, string? Album, string? Folder, string? Path,
        int Disk, int Track, int Order, DateTime Created, DateTime Updated, int Id, AdditionalMusicMetadata Additional)
    {
        public bool MatchedOtherVersion { get; init; }
        public int? PlaylistPosition { get; init; }
        public SongRow(Music music) : this(music, music.Title, music.Author, music.Album, music.LastLevelFolderPath, music.Path,
            music.DiskNumber, music.TrackNumber, music.Order, music.CreateTime, music.UpdateTime, music.Id, AdditionalMusicMetadata.From(music))
        { }
        public bool Matches(string search, bool folder) => MatchedOtherVersion || string.IsNullOrWhiteSpace(search) ||
            (Title?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (Author?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
            (Album?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
            Additional.Matches(search) ||
            FileNameMatchesSearch(Path, search) ||
            (folder && (Folder?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false));
        public static IComparer<SongRow> Comparer(string sort, SongViewType kind) => System.Collections.Generic.Comparer<SongRow>.Create((a, b) =>
        {
            int c;
            switch (sort)
            {
                case "CreateTimeASC": return a.Created.CompareTo(b.Created);
                case "CreateTimeDESC": return b.Created.CompareTo(a.Created);
                case "UpdateTimeASC": return a.Updated.CompareTo(b.Updated);
                case "UpdateTimeDESC": return b.Updated.CompareTo(a.Updated);
                case "DefaultOrder" when a.PlaylistPosition.HasValue && b.PlaylistPosition.HasValue:
                    return a.PlaylistPosition.Value.CompareTo(b.PlaylistPosition.Value);
                case "DefaultOrder" when kind == SongViewType.Favorite: return b.Order.CompareTo(a.Order);
                case "DefaultOrder" when kind is SongViewType.Album or SongViewType.Artist or SongViewType.Folder:
                    c = kind == SongViewType.Album ? 0 : CjkStringComparer.Compare(a.Album, b.Album);
                    if (c != 0) return c;
                    c = a.Disk.CompareTo(b.Disk);
                    return c != 0 ? c : a.Track.CompareTo(b.Track);
                default: return CjkStringComparer.Compare(a.Title, b.Title);
            }
        });
    }

    public void UpdateGroupedByFirstLetter(Func<Music, string> distinctSelector, Func<Music, string> groupSelector, CollectionViewSource source)
    {
        if (_published.TryGetValue(source, out var existing) && existing == Key()) return;
        try
        {
            var srcSpan = CollectionsMarshal.AsSpan(SongsSource);
            bool hasSearch = !string.IsNullOrWhiteSpace(SearchText);
            var search = SearchText;

            var distinctMap = new Dictionary<string, Music>(srcSpan.Length / 4 + 1);
            for (int i = 0; i < srcSpan.Length; i++)
            {
                var original = srcSpan[i];
                if (!LibraryQueries.MatchesSource(original, state.Browse.SourceFilterId)) continue;
                var m = original.SongId > 0 ? queries.FindDisplayVersion(original.SongId, state.Browse.SourceFilterId) ?? original : original;
                if (hasSearch && !MatchesSearchShape(m, search))
                    continue;

                var key = distinctSelector(m);
                if (string.IsNullOrWhiteSpace(key)) continue;
                if (ReferenceEquals(source, state.LibraryViews.AlbumPageSource))
                {
                    // 专辑卡片按专辑名展示，不把来源作为卡片身份；详情歌曲按歌曲记录展示，
                    // 因而同一专辑在本地和 WebDAV 的不同来源曲目都会保留。
                    if (!distinctMap.TryGetValue(key, out var existingMusic) || (existingMusic.IsRemote && !m.IsRemote))
                        distinctMap[key] = m;
                }
                else
                {
                    distinctMap.TryAdd(key, m);
                }
            }

            PublishGroupedSource(distinctMap, distinctSelector, groupSelector, source);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, ex.Message);
        }
    }

    public void UpdateArtistGroupedByFirstLetter(CollectionViewSource source)
    {
        if (_published.TryGetValue(source, out var existing) && existing == Key()) return;
        try
        {
            var srcSpan = CollectionsMarshal.AsSpan(SongsSource);
            bool hasSearch = !string.IsNullOrWhiteSpace(SearchText);
            var search = SearchText;

            var distinctMap = new Dictionary<string, Music>(srcSpan.Length / 4 + 1);
            for (int i = 0; i < srcSpan.Length; i++)
            {
                var original = srcSpan[i];
                if (!LibraryQueries.MatchesSource(original, state.Browse.SourceFilterId)) continue;
                var m = original.SongId > 0 ? queries.FindDisplayVersion(original.SongId, state.Browse.SourceFilterId) ?? original : original;
                if (string.IsNullOrWhiteSpace(m.Author)) continue;
                if (hasSearch && !MatchesSearchShape(m, search))
                    continue;

                var names = ArtistHelper.GetArtistNames(m.Author);
                for (int n = 0; n < names.Length; n++)
                {
                    if (!distinctMap.ContainsKey(names[n]))
                        distinctMap[names[n]] = ArtistHelper.CreateArtistTile(m, names[n]);
                }
            }

            PublishGroupedSource(distinctMap, m => m.Author, m => GetFirstLetterAdvanced(m.Author), source);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, ex.Message);
        }
    }

    private static bool MatchesSearchShape(Music m, string search)
    {
        return MusicMatchesSearch(m, search) ||
               (m.LastLevelFolderPath?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private void PublishGroupedSource(Dictionary<string, Music> distinctMap, Func<Music, string> distinctSelector, Func<Music, string> groupSelector, CollectionViewSource source)
    {
        var key = Key();
        var pool = ArrayPool<Music>.Shared;
        var buf = pool.Rent(Math.Max(distinctMap.Count, 1));
        int count = 0;
        try
        {
            foreach (var kvp in distinctMap)
                buf[count++] = kvp.Value;

            var slice = buf.AsSpan(0, count);
            IComparer<Music> comparer = (SelectedSortOption.Tag as string) switch
            {
                "A-Z" => _songByTitle,
                "CreateTimeASC" => _songByCreateTimeAsc,
                "CreateTimeDESC" => _songByCreateTimeDesc,
                "UpdateTimeASC" => _songByUpdateTimeAsc,
                "UpdateTimeDESC" => _songByUpdateTimeDesc,
                _ => Comparer<Music>.Create((a, b) => CjkStringComparer.Compare(distinctSelector(a), distinctSelector(b))),
            };
            slice.Sort(comparer);

            var groupDict = new Dictionary<string, List<Music>>(count / 4 + 1);
            for (int i = 0; i < count; i++)
            {
                var gKey = groupSelector(buf[i]);
                if (!groupDict.TryGetValue(gKey, out var list))
                {
                    list = new List<Music>();
                    groupDict[gKey] = list;
                }
                list.Add(buf[i]);
            }

            var groups = new List<MusicGroup>(groupDict.Count);
            foreach (var kvp in groupDict)
                groups.Add(new MusicGroup(kvp.Key, kvp.Value));
            groups.Sort((a, b) => string.Compare(
                a.Key == "ZZZ" ? "#" : a.Key,
                b.Key == "ZZZ" ? "#" : b.Key,
                StringComparison.Ordinal));

            App.MainWindow.DispatcherQueue.TryEnqueue(() =>
            {
                if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping || Key() != key) return;
                source.Source = groups;
                _published[source] = key;
            });
        }
        finally
        {
            pool.Return(buf, clearArray: true);
        }
    }

    internal List<PlayListMusicItem> GetPlaylistItems(int playlistId, string? search, int scope)
    {
        List<PlayListMusicItem> items = [];
        bool hasSearch = !string.IsNullOrWhiteSpace(search);
        foreach (var relation in AppData.AllPlayListMusics)
        {
            if (relation.PlayListId != playlistId) continue;
            var music = relation.RequestedMusicId is int requested ? queries.FindById(requested)
                : relation.SongId > 0 ? queries.FindDisplayVersion(relation.SongId, scope) : queries.FindById(relation.MusicId);
            if (music is null || !LibraryQueries.MatchesSource(music, scope) || hasSearch && !MusicMatchesSearch(music, search!)) continue;
            items.Add(new PlayListMusicItem { EntryId = relation.Id, RequestedMusicId = relation.RequestedMusicId, Music = music, PlayListOrder = relation.Order });
        }
        items.Sort(_byPlayListOrderDesc);
        return items;
    }

    public Task RefreshPlayListSongMapping(BulkObservableCollection<PlayListMusicItem> PlayListSongs)
    {
        int playlist = CurrentPlayListId;
        var key = Key();
        var items = GetPlaylistItems(playlist, key.Search, key.Source);
        return App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
        {
            if (_stopped || state.Lifecycle.Phase == AppPhase.Stopping || CurrentPlayListId != playlist || Key() != key) return;
            PlayListSongs.FillFrom(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(items));
        });
    }

    internal static bool MusicMatchesSearch(Music m, string search)
    {
        return (m.Title is not null && m.Title.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
               (m.Album is not null && m.Album.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
               (m.Author is not null && m.Author.Contains(search, StringComparison.OrdinalIgnoreCase)) ||
               AdditionalMusicMetadata.From(m).Matches(search) ||
               FileNameMatchesSearch(m.Path, search);
    }

    private static readonly char[] _pathSeparators = ['/', '\\'];

    /// <summary>按原始文件名（最后一个路径段，含扩展名）匹配搜索词；本地路径用切片零分配匹配。</summary>
    internal static bool FileNameMatchesSearch(string? path, string search)
    {
        if (string.IsNullOrEmpty(path)) return false;
        ReadOnlySpan<char> fileName = path.AsSpan(path.LastIndexOfAny(_pathSeparators) + 1);
        if (fileName.Contains(search, StringComparison.OrdinalIgnoreCase)) return true;
        // WebDAV 远程曲目的 Path 是 URL 编码的 href（空格等为 %XX 转义），解码后再匹配一次。
        if (fileName.IndexOf('%') < 0 || !path.StartsWith("webdav://", StringComparison.OrdinalIgnoreCase)) return false;
        return Uri.UnescapeDataString(fileName.ToString()).Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly System.Collections.Generic.IComparer<PlayListMusicItem> _byPlayListOrderDesc =
        Comparer<PlayListMusicItem>.Create((a, b) => b.PlayListOrder.CompareTo(a.PlayListOrder));
    private static readonly IComparer<Music> _songByTitle =
        Comparer<Music>.Create((a, b) => CjkStringComparer.Compare(a.Title, b.Title));
    private static readonly IComparer<Music> _songByCreateTimeAsc =
        Comparer<Music>.Create((a, b) => a.CreateTime.CompareTo(b.CreateTime));
    private static readonly IComparer<Music> _songByCreateTimeDesc =
        Comparer<Music>.Create((a, b) => b.CreateTime.CompareTo(a.CreateTime));
    private static readonly IComparer<Music> _songByUpdateTimeAsc =
        Comparer<Music>.Create((a, b) => a.UpdateTime.CompareTo(b.UpdateTime));
    private static readonly IComparer<Music> _songByUpdateTimeDesc =
        Comparer<Music>.Create((a, b) => b.UpdateTime.CompareTo(a.UpdateTime));

}
