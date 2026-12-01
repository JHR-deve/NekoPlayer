using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WinUIMusicPlayer.Services.Netease;

internal sealed record NeteaseOwnedPlaylist(NeteasePlaylist Playlist, IReadOnlySet<string> SongIds);
internal sealed record NeteasePlaylistSnapshot(int SourceId, IReadOnlyList<NeteaseOwnedPlaylist> Playlists)
{
    internal bool Contains(string id) => Playlists.Any(playlist => playlist.SongIds.Contains(id));
}

internal sealed record NeteaseCollectionReceipt(NeteasePlaylistSnapshot Snapshot, string PlaylistName,
    bool LibraryUpdated, bool OriginRemoved = true);

/// <summary>从当前账号读取自建歌单及成员。云端确认后，使用原有同步路径更新被选中的本地歌单。</summary>
internal sealed class NeteaseSongCollections(
    NeteaseSourceService source, NeteaseLibraryService library, ILogger<NeteaseSongCollections> logger) : IDisposable
{
    private static readonly TimeSpan SnapshotLifetime = TimeSpan.FromSeconds(45);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NeteasePlaylistSnapshot? _snapshot;
    private long _loadedAt;

    internal async Task<NeteasePlaylistSnapshot?> GetAsync(int sourceId, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { return await GetSnapshotCoreAsync(sourceId, token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    internal async Task<NeteaseCollectionReceipt?> AddAsync(int sourceId, long playlistId, string songId, CancellationToken token)
    {
        if (!long.TryParse(songId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) return null;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await GetSnapshotCoreAsync(sourceId, token).ConfigureAwait(false);
            if (snapshot is null) return null;
            var target = snapshot.Playlists.FirstOrDefault(entry => entry.Playlist.Id == playlistId);
            if (target is null) return null;
            if (target.SongIds.Contains(songId)) return new(snapshot, target.Playlist.Name, LibraryUpdated: true);

            await ChangeTrackAsync(sourceId, target.Playlist, id, songId, add: true, token).ConfigureAwait(false);
            var members = new HashSet<string>(target.SongIds, StringComparer.Ordinal) { songId };
            var updated = UpdateSnapshot(snapshot, target, members);
            bool synced = await TrySyncAsync(sourceId, updated, songId, expectedPresent: true, token).ConfigureAwait(false);
            return new(_snapshot!, updated.Name, synced);
        }
        finally { _gate.Release(); }
    }

    internal bool IsKnownReadOnly(int sourceId, long playlistId)
    {
        var snapshot = Volatile.Read(ref _snapshot);
        return snapshot?.SourceId == sourceId && Stopwatch.GetElapsedTime(_loadedAt) < SnapshotLifetime &&
            !snapshot.Playlists.Any(entry => entry.Playlist.Id == playlistId);
    }

    internal async Task<NeteaseCollectionReceipt?> RemoveAsync(int sourceId, long playlistId, string songId, CancellationToken token)
    {
        if (!long.TryParse(songId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) return null;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await GetSnapshotCoreAsync(sourceId, token).ConfigureAwait(false);
            var origin = snapshot?.Playlists.FirstOrDefault(entry => entry.Playlist.Id == playlistId);
            if (snapshot is null || origin is null) return null;

            await ChangeTrackAsync(sourceId, origin.Playlist, id, songId, add: false, token).ConfigureAwait(false);
            var members = new HashSet<string>(origin.SongIds, StringComparer.Ordinal);
            members.Remove(songId);
            var updated = UpdateSnapshot(snapshot, origin, members);
            bool synced = await TrySyncAsync(sourceId, updated, songId, expectedPresent: false, token).ConfigureAwait(false);
            return new(_snapshot!, updated.Name, synced);
        }
        finally { _gate.Release(); }
    }

    internal async Task<NeteaseCollectionReceipt?> MoveAsync(int sourceId, long fromPlaylistId, long targetPlaylistId,
        string songId, CancellationToken token)
    {
        if (fromPlaylistId == targetPlaylistId ||
            !long.TryParse(songId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0) return null;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var snapshot = await GetSnapshotCoreAsync(sourceId, token).ConfigureAwait(false);
            var origin = snapshot?.Playlists.FirstOrDefault(entry => entry.Playlist.Id == fromPlaylistId);
            var target = snapshot?.Playlists.FirstOrDefault(entry => entry.Playlist.Id == targetPlaylistId);
            if (snapshot is null || origin is null || target is null) return null;

            // 目标可能已被其他客户端修改，必须读服务器确认后才能移除原歌单中的歌曲。
            var targetIds = await source.GetCloudPlaylistTrackIdsAsync(target.Playlist, token).ConfigureAwait(false);
            if (!targetIds.Contains(songId, StringComparer.Ordinal))
            {
                await ChangeTrackAsync(sourceId, target.Playlist, id, songId, add: true, token).ConfigureAwait(false);
                targetIds = await source.GetCloudPlaylistTrackIdsAsync(target.Playlist, token).ConfigureAwait(false);
                if (!targetIds.Contains(songId, StringComparer.Ordinal))
                    throw new InvalidOperationException("尚未确认目标网易云歌单包含歌曲");
            }
            var updatedTarget = UpdateSnapshot(snapshot, target, new HashSet<string>(targetIds, StringComparer.Ordinal));

            try
            {
                await ChangeTrackAsync(sourceId, origin.Playlist, id, songId, add: false, token).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning("目标网易云歌单已收录，原歌单移除未确认: PlaylistId={PlaylistId}, ErrorType={ErrorType}",
                    fromPlaylistId, exception.GetType().Name);
                bool updated = await TrySyncAsync(sourceId, updatedTarget, songId, expectedPresent: true, token).ConfigureAwait(false);
                return new(_snapshot!, updatedTarget.Name, updated, OriginRemoved: false);
            }

            var originalMembers = new HashSet<string>(origin.SongIds, StringComparer.Ordinal);
            originalMembers.Remove(songId);
            var updatedOrigin = UpdateSnapshot(_snapshot!, origin, originalMembers);
            bool targetSynced = await TrySyncAsync(sourceId, updatedTarget, songId, expectedPresent: true, token).ConfigureAwait(false);
            bool originSynced = await TrySyncAsync(sourceId, updatedOrigin, songId, expectedPresent: false, token).ConfigureAwait(false);
            return new(_snapshot!, updatedTarget.Name, targetSynced && originSynced);
        }
        finally { _gate.Release(); }
    }

    private async Task ChangeTrackAsync(int sourceId, NeteasePlaylist playlist, long trackId, string songId,
        bool add, CancellationToken token)
    {
        try
        {
            await source.ChangeCloudPlaylistTrackAsync(sourceId, playlist.Id, trackId, add, token).ConfigureAwait(false);
        }
        catch (NeteaseApiException exception) when (exception.Code == 502)
        {
            var ids = await source.GetCloudPlaylistTrackIdsAsync(playlist, token).ConfigureAwait(false);
            if (ids.Contains(songId, StringComparer.Ordinal) != add) throw;
        }
        token.ThrowIfCancellationRequested();
        if (!source.IsLoggedIn || source.SourceId != sourceId)
            throw new InvalidOperationException("网易云来源已退出登录");
    }

    private NeteasePlaylist UpdateSnapshot(NeteasePlaylistSnapshot snapshot, NeteaseOwnedPlaylist old, HashSet<string> members)
    {
        var updated = old.Playlist with { TrackCount = members.Count, TracksUpdatedAt = 0 };
        var replacement = new NeteaseOwnedPlaylist(updated, members);
        _snapshot = new(snapshot.SourceId, snapshot.Playlists.Select(entry =>
            entry.Playlist.Id == old.Playlist.Id ? replacement : entry).ToArray());
        return updated;
    }

    private async Task<bool> TrySyncAsync(int sourceId, NeteasePlaylist playlist, string songId,
        bool expectedPresent, CancellationToken token)
    {
        try
        {
            return await source.SyncChangedPlaylistAsync(sourceId, playlist, songId, token, expectedPresent).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning("网易云已确认歌单修改，本地同步失败: PlaylistId={PlaylistId}, ErrorType={ErrorType}",
                playlist.Id, exception.GetType().Name);
            return false;
        }
    }

    private async Task<NeteasePlaylistSnapshot?> GetSnapshotCoreAsync(int sourceId, CancellationToken token)
    {
        await source.RefreshOnLoadAsync(token).ConfigureAwait(false);
        if (!source.IsLoggedIn || sourceId == 0 || source.SourceId != sourceId ||
            !long.TryParse(source.Account?.ProfileUserId, NumberStyles.None, CultureInfo.InvariantCulture, out long ownerId)
            || ownerId <= 0) return null;
        if (_snapshot?.SourceId == sourceId && Stopwatch.GetElapsedTime(_loadedAt) < SnapshotLifetime)
            return _snapshot;

        var playlists = await source.GetMyPlaylistsAsync(token).ConfigureAwait(false);
        List<NeteaseOwnedPlaylist> owned = [];
        foreach (var playlist in playlists)
        {
            token.ThrowIfCancellationRequested();
            if (playlist.CreatorUserId != ownerId) continue;
            var previous = _snapshot?.SourceId == sourceId && playlist.TracksUpdatedAt > 0
                ? _snapshot.Playlists.FirstOrDefault(entry => entry.Playlist.Id == playlist.Id &&
                    entry.Playlist.TracksUpdatedAt == playlist.TracksUpdatedAt && entry.Playlist.TrackCount == playlist.TrackCount)
                : null;
            var members = previous?.SongIds;
            if (members is null)
            {
                var ids = await library.TryReadUnchangedPlaylistAsync(sourceId, playlist).ConfigureAwait(false)
                    ?? await source.GetCloudPlaylistTrackIdsAsync(playlist, token).ConfigureAwait(false);
                members = new HashSet<string>(ids, StringComparer.Ordinal);
            }
            owned.Add(new(playlist, members));
        }

        token.ThrowIfCancellationRequested();
        if (!source.IsLoggedIn || source.SourceId != sourceId) return null;
        _loadedAt = Stopwatch.GetTimestamp();
        return _snapshot = new(sourceId, owned);
    }

    public void Dispose() => _gate.Dispose();
}
