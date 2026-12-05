using SQLite;
using System;

namespace WinUIMusicPlayer.Services.Kugou;

/// <summary>酷狗歌单与曲目关系的本地持久化（幂等建表）。</summary>
internal static class KugouPlaylistStore
{
    internal static void EnsureSchema(SQLiteConnection connection)
    {
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS KugouLibraryPlaylist (
                SourceId INTEGER NOT NULL,
                RemoteId TEXT NOT NULL,
                Name TEXT NOT NULL,
                TrackCount INTEGER NOT NULL,
                CoverUrl TEXT NOT NULL DEFAULT '',
                IsLocalCollection INTEGER NOT NULL DEFAULT 0,
                IsHidden INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (SourceId, RemoteId))
            """);
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS KugouLibraryPlaylistTrack (
                SourceId INTEGER NOT NULL,
                RemoteId TEXT NOT NULL,
                MusicId INTEGER NOT NULL,
                Position INTEGER NOT NULL,
                PRIMARY KEY (SourceId, RemoteId, MusicId))
            """);
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS KugouLibrarySync (
                SourceId INTEGER PRIMARY KEY,
                LastSyncTicks INTEGER NOT NULL)
            """);
    }

    internal static void Upsert(SQLiteConnection connection, int sourceId, string remoteId, string name,
        int count, string coverUrl, bool saveLocally)
        => connection.Execute("""
            INSERT INTO KugouLibraryPlaylist(SourceId,RemoteId,Name,TrackCount,CoverUrl,IsLocalCollection)
            VALUES (?,?,?,?,?,?) ON CONFLICT(SourceId,RemoteId) DO UPDATE SET
                Name=excluded.Name,
                TrackCount=excluded.TrackCount,
                CoverUrl=excluded.CoverUrl,
                IsLocalCollection=MAX(KugouLibraryPlaylist.IsLocalCollection,excluded.IsLocalCollection),
                IsHidden=CASE WHEN excluded.IsLocalCollection=1 THEN 0 ELSE KugouLibraryPlaylist.IsHidden END
            """, sourceId, remoteId, name, count, coverUrl ?? "", saveLocally ? 1 : 0);

    internal static bool HideLocal(SQLiteConnection connection, int sourceId, string remoteId)
    {
        if (sourceId <= 0 || string.IsNullOrWhiteSpace(remoteId)) return false;
        int changed = connection.Execute(
            "UPDATE KugouLibraryPlaylist SET IsHidden=1 WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        if (changed == 0) return false;
        connection.Execute(
            "DELETE FROM KugouLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        return true;
    }

    internal static bool RemoveUnsubscribed(SQLiteConnection connection, int sourceId, string remoteId)
    {
        if (connection.ExecuteScalar<int>(
            "SELECT IsLocalCollection OR IsHidden FROM KugouLibraryPlaylist WHERE SourceId=? AND RemoteId=?",
            sourceId, remoteId) != 0)
        {
            return false;
        }
        connection.Execute("DELETE FROM KugouLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        connection.Execute("DELETE FROM KugouLibraryPlaylist WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        return true;
    }
}
