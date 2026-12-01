using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SQLite;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>
/// 把网易云曲目写进曲库。身份用 netease://{sourceId}/{songId}，
/// 它不是可播放地址——播放前必须取址换成 CDN 地址。
/// </summary>
public sealed class NeteaseLibraryService(
    MusicDatabaseService database,
    AppViewModel appViewModel,
    ILogger<NeteaseLibraryService> logger)
{
    private const string TrackPrefix = "netease://";

    public static string BuildPath(int sourceId, string songId) => $"{TrackPrefix}{sourceId}/{songId}";

    internal static bool IsNeteasePath(string path) => path.StartsWith(TrackPrefix, StringComparison.Ordinal);

    /// <summary>从曲库路径反解 songId；非网易云路径返回 null。</summary>
    public static string? ParseSongId(string path)
    {
        if (!IsNeteasePath(path)) return null;
        int slash = path.IndexOf('/', TrackPrefix.Length);
        return slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : null;
    }

    internal static Task EnsureSchemaAsync(SQLiteAsyncConnection db) => db.RunInTransactionAsync(NeteasePlaylistStore.EnsureSchema);

    internal async Task<Dictionary<long, PlaylistSyncRow>> GetPlaylistStatesAsync(int sourceId)
    {
        var rows = await database.GetDbConnection().QueryAsync<PlaylistSyncRow>(
            "SELECT RemoteId, Name, TrackCount, TracksUpdatedAt, IsHidden FROM NeteaseLibraryPlaylist WHERE SourceId=?", sourceId)
            .ConfigureAwait(false);
        return rows.ToDictionary(static row => row.RemoteId);
    }

    internal async Task<Dictionary<string, int>> GetKnownMusicIdsAsync(int sourceId)
    {
        var rows = await database.GetDbConnection().QueryAsync<NeteaseTrackInfo>("""
            SELECT i.SongId, i.MusicId FROM NeteaseTrackInfo i
            JOIN Music m ON m.Id=i.MusicId AND m.SourceId=i.SourceId
            WHERE i.SourceId=? AND m.IsDetached=0
            ORDER BY i.MusicId
            """, sourceId).ConfigureAwait(false);
        Dictionary<string, int> result = new(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows) result.TryAdd(row.SongId, row.MusicId);
        return result;
    }

    internal async Task<IReadOnlyList<string>?> TryReadUnchangedPlaylistAsync(int sourceId, NeteasePlaylist playlist)
    {
        if (playlist.TrackCount == 0) return Array.Empty<string>();
        if (playlist.TracksUpdatedAt <= 0) return null;
        var rows = await database.GetDbConnection().QueryAsync<NeteaseTrackInfo>("""
            SELECT i.SongId FROM NeteaseLibraryPlaylist p
            JOIN NeteaseLibraryPlaylistTrack t ON t.SourceId=p.SourceId AND t.RemoteId=p.RemoteId
            JOIN NeteaseTrackInfo i ON i.SourceId=t.SourceId AND i.MusicId=t.MusicId
            JOIN Music m ON m.Id=t.MusicId AND m.IsDetached=0
            WHERE p.SourceId=? AND p.RemoteId=? AND p.TrackCount=? AND p.TracksUpdatedAt=?
            ORDER BY t.Position
            """, sourceId, playlist.Id, playlist.TrackCount, playlist.TracksUpdatedAt).ConfigureAwait(false);
        return rows.Count == playlist.TrackCount ? rows.Select(static row => row.SongId).ToArray() : null;
    }

    internal async Task<bool> ContainsPlaylistSongAsync(int sourceId, long playlistId, string songId)
        => await database.GetDbConnection().ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM NeteaseLibraryPlaylistTrack t
            JOIN NeteaseTrackInfo i ON i.SourceId=t.SourceId AND i.MusicId=t.MusicId
            JOIN Music m ON m.Id=t.MusicId AND m.IsDetached=0
            WHERE t.SourceId=? AND t.RemoteId=? AND i.SongId=?
            """, sourceId, playlistId, songId).ConfigureAwait(false) > 0;

    internal Task<long> GetLastSyncTicksAsync(int sourceId) => database.GetDbConnection().ExecuteScalarAsync<long>(
        "SELECT LastSyncTicks FROM NeteaseLibrarySync WHERE SourceId=?", sourceId);

    internal sealed class PlaylistSyncRow
    {
        public PlaylistSyncRow() { }
        public long RemoteId { get; set; }
        public string Name { get; set; } = "";
        public int TrackCount { get; set; }
        public long TracksUpdatedAt { get; set; }
        public bool IsHidden { get; set; }
    }

    /// <summary>提交变化的歌单、曲目和同步时间。旧曲目仍可供收藏与其他歌单使用。</summary>
    internal async Task<int> SyncAsync(int sourceId, IReadOnlyList<NeteasePlaylist> playlists,
        Dictionary<long, PlaylistSyncRow> previousPlaylists, Dictionary<long, IReadOnlyList<string>> changedPlaylists,
        Dictionary<string, int> musicIds, IReadOnlyDictionary<string, NeteaseTrack> newTracks, CancellationToken token,
        bool reconcileAll = true, bool saveLocally = false)
    {
        var connection = database.GetDbConnection();
        List<Music> added = [];
        bool libraryChanged = false;
        await connection.RunInTransactionAsync(db =>
        {
            token.ThrowIfCancellationRequested();
            // 取曲目详情期间可能退出账号。禁止把快照写入已经退出的来源。
            if (db.Find<MusicSource>(sourceId) is not { SourceKind: MusicSourceKind.Netease })
                throw new InvalidOperationException("网易云来源已失效");

            foreach (var track in newTracks.Values)
            {
                token.ThrowIfCancellationRequested();
                string path = BuildPath(sourceId, track.Id);
                var music = db.FindWithQuery<Music>(
                    "SELECT * FROM Music WHERE Path=? COLLATE NOCASE AND SourceId=? ORDER BY IsDetached,Id LIMIT 1",
                    path, sourceId);
                bool shouldPublish = music is null || music.IsDetached;
                if (music is null)
                {
                    music = ProjectTrack(sourceId, track);
                    music.CreateTime = music.UpdateTime = DateTime.Now;
                    db.Insert(music);
                    MusicMetadataStorage.AttachSong(db, music);
                }
                else if (music.IsDetached)
                {
                    ApplyMetadata(music, track);
                    music.IsDetached = false;
                    db.Update(music);
                }
                if (shouldPublish) added.Add(music);
                UpsertInfo(db, music, sourceId, track);
                musicIds[track.Id] = music.Id;
            }

            HashSet<long> remaining = new(previousPlaylists.Keys);
            foreach (var playlist in playlists)
            {
                token.ThrowIfCancellationRequested();
                remaining.Remove(playlist.Id);
                if (changedPlaylists.TryGetValue(playlist.Id, out var ids))
                {
                    db.Execute("DELETE FROM NeteaseLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?", sourceId, playlist.Id);
                    bool complete = true;
                    for (int position = 0; position < ids.Count; position++)
                    {
                        if (musicIds.TryGetValue(ids[position], out int musicId))
                            db.Execute("INSERT OR IGNORE INTO NeteaseLibraryPlaylistTrack VALUES (?,?,?,?)",
                                sourceId, playlist.Id, musicId, position);
                        else
                            complete = false;
                    }
                    NeteasePlaylistStore.Upsert(db, sourceId, playlist.Id, playlist.Name, playlist.TrackCount,
                        complete ? playlist.TracksUpdatedAt : 0, saveLocally);
                    libraryChanged = true;
                }
                else
                {
                    if (previousPlaylists[playlist.Id].Name != playlist.Name)
                    {
                        db.Execute("UPDATE NeteaseLibraryPlaylist SET Name=? WHERE SourceId=? AND RemoteId=?",
                            playlist.Name, sourceId, playlist.Id);
                        libraryChanged = true;
                    }
                    if (saveLocally) NeteasePlaylistStore.MarkLocal(db, sourceId, playlist.Id);
                }
            }
            if (reconcileAll)
            {
                foreach (long removed in remaining)
                {
                    libraryChanged |= NeteasePlaylistStore.RemoveUnsubscribed(db, sourceId, removed);
                }
            }
            token.ThrowIfCancellationRequested();
            if (reconcileAll)
                db.Execute("INSERT OR REPLACE INTO NeteaseLibrarySync VALUES (?,?)", sourceId, DateTime.UtcNow.Ticks);
        }).ConfigureAwait(false);

        if (libraryChanged)
            await App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
            {
                appViewModel.AppendSongsBatch(added, publishToSongsList: false);
                appViewModel.NotifySongsSourceChanged();
            });
        logger.LogInformation("网易云同步 {Playlists} 个歌单，更新 {Changed} 个，新增 {Added} 首",
            playlists.Count, changedPlaylists.Count, added.Count);
        return added.Count;
    }

    internal async Task<bool> HidePlaylistAsync(int sourceId, long playlistId, CancellationToken token)
    {
        bool hidden = false;
        await database.GetDbConnection().RunInTransactionAsync(db =>
        {
            token.ThrowIfCancellationRequested();
            hidden = NeteasePlaylistStore.HideLocal(db, sourceId, playlistId);
            token.ThrowIfCancellationRequested();
        }).ConfigureAwait(false);
        return hidden;
    }

    internal async Task<List<FolderLocation>> GetPlaylistFoldersAsync()
    {
        var rows = await database.GetDbConnection().QueryAsync<PlaylistFolderRow>("""
            SELECT p.SourceId, p.RemoteId, p.Name, t.MusicId, t.Position
            FROM NeteaseLibraryPlaylist p
            JOIN MusicSource s ON s.Id=p.SourceId
            LEFT JOIN NeteaseLibraryPlaylistTrack t ON t.SourceId=p.SourceId AND t.RemoteId=p.RemoteId
            WHERE p.IsHidden=0
            ORDER BY p.SourceId, p.RemoteId
            """).ConfigureAwait(false);
        List<FolderLocation> folders = [];
        foreach (var group in rows.GroupBy(static row => (row.SourceId, row.RemoteId)))
        {
            var (sourceId, remoteId) = group.Key;
            Dictionary<int, int> order = [];
            foreach (var row in group)
                if (row.MusicId is int musicId) order.Add(musicId, row.Position);
            var name = group.First().Name;
            var root = GetPlaylistRootPath(sourceId);
            folders.Add(new(sourceId, $"{root}/{remoteId.ToString(CultureInfo.InvariantCulture)}", name)
            {
                DisplayPath = "",
                PlaylistOrder = order,
                NeteasePlaylistId = remoteId,
            });
        }
        return folders;
    }

    internal static string GetPlaylistRootPath(int sourceId) =>
        "netease-playlists://" + sourceId.ToString(CultureInfo.InvariantCulture);

    private sealed class PlaylistFolderRow
    {
        public PlaylistFolderRow() { }
        public int SourceId { get; set; }
        public long RemoteId { get; set; }
        public string Name { get; set; } = "";
        public int? MusicId { get; set; }
        public int Position { get; set; }
    }

    private static void UpsertInfo(SQLite.SQLiteConnection db, Music music, int sourceId, NeteaseTrack track)
    {
        db.InsertOrReplace(new NeteaseTrackInfo
        {
            MusicId = music.Id,
            SourceId = sourceId,
            SongId = track.Id,
            CoverUrl = track.CoverUrl ?? "",
            AlbumId = track.AlbumId,
            Fee = track.Fee,
            NoCopyright = track.NoCopyright,
        });
    }

    internal static Music ProjectTrack(int sourceId, NeteaseTrack track)
    {
        var music = new Music { SourceId = sourceId, Path = BuildPath(sourceId, track.Id) };
        ApplyMetadata(music, track);
        return music;
    }

    private static void ApplyMetadata(Music music, NeteaseTrack track)
    {
        music.Title = track.Title;
        music.Author = track.Artists;
        music.Album = track.Album;
        music.RemoteCoverUrl = track.CoverUrl ?? "";
        music.Duration = track.DurationMs is > 0 and <= int.MaxValue
            ? TimeSpan.FromMilliseconds(track.DurationMs) : TimeSpan.Zero;
        // 音质取详情给出的最高可用档；位深只有无损档能确定，其余留 0 表示未知。
        music.SampleRate = track.SampleRate;
        music.BitRate = track.BitRate / 1000;
        music.BitDepth = track.BitDepth;
        music.Extension = track.Container;
        // 无版权曲目进库但标记缺失，列表置灰且不参与自动播放；不做任何绕过。
        music.IsMissing = track.NoCopyright;
        music.TitleFromFileName = false;
    }
}
