using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou.Api;
using SQLite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services.Kugou;

/// <summary>
/// 酷狗曲库持久化服务：曲目身份格式为 kugou://{sourceId}/{mixSongId或hash}，播放前实时取址。
/// </summary>
public sealed class KugouLibraryService(
    MusicDatabaseService database,
    AppViewModel appViewModel,
    ILogger<KugouLibraryService> logger)
{
    private const string TrackPrefix = "kugou://";
    private const string PlaylistRootPrefix = "kugou-playlists://";

    public static string BuildPath(int sourceId, string trackId) => $"{TrackPrefix}{sourceId}/{trackId}";

    internal static bool IsKugouPath(string? path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith(TrackPrefix, StringComparison.Ordinal);

    internal static bool IsKugouPlaylistPath(string? path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith(PlaylistRootPrefix, StringComparison.Ordinal);

    public static string? ParseTrackId(string? path)
    {
        if (!IsKugouPath(path)) return null;
        int slash = path!.IndexOf('/', TrackPrefix.Length);
        return slash >= 0 && slash < path.Length - 1 ? path[(slash + 1)..] : null;
    }

    internal static string GetPlaylistRootPath(int sourceId) =>
        PlaylistRootPrefix + sourceId.ToString(CultureInfo.InvariantCulture);

    internal static Task EnsureSchemaAsync(SQLiteAsyncConnection db)
        => db.RunInTransactionAsync(KugouPlaylistStore.EnsureSchema);

    internal async Task<Dictionary<string, PlaylistSyncRow>> GetPlaylistStatesAsync(int sourceId)
    {
        var rows = await database.GetDbConnection().QueryAsync<PlaylistSyncRow>(
            "SELECT RemoteId, Name, TrackCount, IsHidden FROM KugouLibraryPlaylist WHERE SourceId=?", sourceId)
            .ConfigureAwait(false);
        return rows.ToDictionary(static row => row.RemoteId, StringComparer.Ordinal);
    }

    internal Task<long> GetLastSyncTicksAsync(int sourceId) => database.GetDbConnection().ExecuteScalarAsync<long>(
        "SELECT LastSyncTicks FROM KugouLibrarySync WHERE SourceId=?", sourceId);

    internal async Task<KugouTrackInfo?> FindTrackInfoAsync(Music music)
    {
        var conn = database.GetDbConnection();
        if (music.Id > 0)
        {
            var byId = await conn.Table<KugouTrackInfo>()
                .Where(t => t.MusicId == music.Id)
                .FirstOrDefaultAsync().ConfigureAwait(false);
            if (byId is not null) return byId;
        }
        string? trackId = ParseTrackId(music.Path);
        if (string.IsNullOrWhiteSpace(trackId)) return null;
        return await conn.FindWithQueryAsync<KugouTrackInfo>(
            "SELECT * FROM KugouTrackInfo WHERE SourceId=? AND (MixSongId=? OR LOWER(Hash128)=LOWER(?)) LIMIT 1",
            music.SourceId, trackId, trackId).ConfigureAwait(false);
    }

    internal async Task<int> SyncAsync(
        int sourceId,
        IReadOnlyList<KugouPlaylist> playlists,
        Dictionary<string, PlaylistSyncRow> previousPlaylists,
        Dictionary<string, IReadOnlyList<KugouTrack>> playlistTracks,
        CancellationToken token,
        bool reconcileAll = true,
        bool saveLocally = false)
    {
        var connection = database.GetDbConnection();
        List<Music> added = [];
        bool libraryChanged = false;

        await connection.RunInTransactionAsync(db =>
        {
            token.ThrowIfCancellationRequested();
            if (db.Find<MusicSource>(sourceId) is not { SourceKind: MusicSourceKind.Kugou })
                throw new InvalidOperationException("酷狗来源已失效");

            var trackIdToMusicId = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var list in playlistTracks.Values)
            {
                foreach (var track in list)
                {
                    token.ThrowIfCancellationRequested();
                    if (trackIdToMusicId.ContainsKey(track.Id)) continue;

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
                    else
                    {
                        ApplyMetadata(music, track);
                        music.IsDetached = false;
                        music.UpdateTime = DateTime.Now;
                        db.Update(music);
                    }
                    if (shouldPublish) added.Add(music);
                    UpsertInfo(db, music, sourceId, track);
                    trackIdToMusicId[track.Id] = music.Id;
                }
            }

            var remaining = new HashSet<string>(previousPlaylists.Keys, StringComparer.Ordinal);
            foreach (var playlist in playlists)
            {
                token.ThrowIfCancellationRequested();
                remaining.Remove(playlist.GlobalCollectionId);
                if (playlistTracks.TryGetValue(playlist.GlobalCollectionId, out var tracks))
                {
                    db.Execute("DELETE FROM KugouLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?",
                        sourceId, playlist.GlobalCollectionId);
                    for (int pos = 0; pos < tracks.Count; pos++)
                    {
                        if (trackIdToMusicId.TryGetValue(tracks[pos].Id, out int musicId))
                            db.Execute("INSERT OR IGNORE INTO KugouLibraryPlaylistTrack VALUES (?,?,?,?)",
                                sourceId, playlist.GlobalCollectionId, musicId, pos);
                    }
                    KugouPlaylistStore.Upsert(db, sourceId, playlist.GlobalCollectionId, playlist.Name,
                        tracks.Count, playlist.CoverUrl ?? "", saveLocally);
                    libraryChanged = true;
                }
                else if (previousPlaylists.TryGetValue(playlist.GlobalCollectionId, out var prev)
                    && prev.Name != playlist.Name)
                {
                    db.Execute("UPDATE KugouLibraryPlaylist SET Name=? WHERE SourceId=? AND RemoteId=?",
                        playlist.Name, sourceId, playlist.GlobalCollectionId);
                    libraryChanged = true;
                }
            }

            if (reconcileAll)
            {
                foreach (string removed in remaining)
                    libraryChanged |= KugouPlaylistStore.RemoveUnsubscribed(db, sourceId, removed);
                db.Execute("INSERT OR REPLACE INTO KugouLibrarySync VALUES (?,?)", sourceId, DateTime.UtcNow.Ticks);
            }
        }).ConfigureAwait(false);

        if (libraryChanged)
        {
            await App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
            {
                appViewModel.AppendSongsBatch(added, publishToSongsList: false);
                appViewModel.NotifySongsSourceChanged();
            });
        }
        logger.LogInformation("酷狗同步 {Playlists} 个歌单，更新 {Updated} 个，新增 {Added} 首",
            playlists.Count, playlistTracks.Count, added.Count);
        return added.Count;
    }

    internal async Task<bool> HidePlaylistAsync(int sourceId, string remoteId, CancellationToken token)
    {
        bool hidden = false;
        await database.GetDbConnection().RunInTransactionAsync(db =>
        {
            token.ThrowIfCancellationRequested();
            hidden = KugouPlaylistStore.HideLocal(db, sourceId, remoteId);
        }).ConfigureAwait(false);
        return hidden;
    }

    internal async Task<List<FolderLocation>> GetPlaylistFoldersAsync()
    {
        var rows = await database.GetDbConnection().QueryAsync<PlaylistFolderRow>("""
            SELECT p.SourceId, p.RemoteId, p.Name, t.MusicId, t.Position
            FROM KugouLibraryPlaylist p
            JOIN MusicSource s ON s.Id=p.SourceId
            LEFT JOIN KugouLibraryPlaylistTrack t ON t.SourceId=p.SourceId AND t.RemoteId=p.RemoteId
            WHERE p.IsHidden=0
            ORDER BY p.SourceId, p.RemoteId
            """).ConfigureAwait(false);

        List<FolderLocation> folders = [];
        foreach (var group in rows.GroupBy(static row => (row.SourceId, row.RemoteId)))
        {
            var (sourceId, remoteId) = group.Key;
            Dictionary<int, int> order = [];
            foreach (var row in group)
                if (row.MusicId is int musicId) order[musicId] = row.Position;
            var name = group.First().Name;
            var root = GetPlaylistRootPath(sourceId);
            folders.Add(new(sourceId, $"{root}/{remoteId}", name)
            {
                DisplayPath = "",
                PlaylistOrder = order,
                CloudPlaylistId = remoteId,
                CloudSourceKind = MusicSourceKind.Kugou,
            });
        }
        return folders;
    }

    private static void UpsertInfo(SQLiteConnection db, Music music, int sourceId, KugouTrack track)
    {
        db.InsertOrReplace(new KugouTrackInfo
        {
            MusicId = music.Id,
            SourceId = sourceId,
            MixSongId = track.MixSongId,
            Hash128 = track.Hash128,
            Hash320 = track.Hash320 ?? "",
            HashFlac = track.HashFlac ?? "",
            CoverUrl = track.CoverUrl ?? "",
            Privilege = track.Privilege,
        });
    }

    internal static Music ProjectTrack(int sourceId, KugouTrack track)
    {
        var music = new Music { SourceId = sourceId, Path = BuildPath(sourceId, track.Id) };
        ApplyMetadata(music, track);
        return music;
    }

    private static void ApplyMetadata(Music music, KugouTrack track)
    {
        music.Title = track.Title;
        music.Author = track.Artist;
        music.Album = track.Album;
        music.RemoteCoverUrl = track.CoverUrl ?? "";
        music.Duration = track.Duration;
        music.BitRate = !string.IsNullOrWhiteSpace(track.HashFlac) ? 900
            : !string.IsNullOrWhiteSpace(track.Hash320) ? 320 : 128;
        music.Extension = !string.IsNullOrWhiteSpace(track.HashFlac) ? "flac" : "mp3";
        music.IsMissing = false;
        music.TitleFromFileName = false;
    }

    internal sealed class PlaylistSyncRow
    {
        public string RemoteId { get; set; } = "";
        public string Name { get; set; } = "";
        public int TrackCount { get; set; }
        public bool IsHidden { get; set; }
    }

    private sealed class PlaylistFolderRow
    {
        public int SourceId { get; set; }
        public string RemoteId { get; set; } = "";
        public string Name { get; set; } = "";
        public int? MusicId { get; set; }
        public int Position { get; set; }
    }
}
