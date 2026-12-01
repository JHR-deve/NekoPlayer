using SQLite;
using System;
using System.Linq;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>Local playlist persistence. Call writes within the library synchronization transaction.</summary>
internal static class NeteasePlaylistStore
{
    internal static void EnsureSchema(SQLiteConnection connection)
    {
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS NeteaseLibraryPlaylist (
                SourceId INTEGER NOT NULL, RemoteId INTEGER NOT NULL, Name TEXT NOT NULL,
                TrackCount INTEGER NOT NULL, TracksUpdatedAt INTEGER NOT NULL,
                IsLocalCollection INTEGER NOT NULL DEFAULT 0, IsHidden INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (SourceId, RemoteId))
            """);
        if (!connection.GetTableInfo("NeteaseLibraryPlaylist").Any(column =>
            string.Equals(column.Name, "IsLocalCollection", StringComparison.OrdinalIgnoreCase)))
            connection.Execute("ALTER TABLE NeteaseLibraryPlaylist ADD COLUMN IsLocalCollection INTEGER NOT NULL DEFAULT 0");
        if (!connection.GetTableInfo("NeteaseLibraryPlaylist").Any(column =>
            string.Equals(column.Name, "IsHidden", StringComparison.OrdinalIgnoreCase)))
            connection.Execute("ALTER TABLE NeteaseLibraryPlaylist ADD COLUMN IsHidden INTEGER NOT NULL DEFAULT 0");
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS NeteaseLibraryPlaylistTrack (
                SourceId INTEGER NOT NULL, RemoteId INTEGER NOT NULL, MusicId INTEGER NOT NULL, Position INTEGER NOT NULL,
                PRIMARY KEY (SourceId, RemoteId, MusicId))
            """);
        connection.Execute("""
            CREATE TABLE IF NOT EXISTS NeteaseLibrarySync (
                SourceId INTEGER PRIMARY KEY, LastSyncTicks INTEGER NOT NULL)
            """);
    }

    internal static void Upsert(SQLiteConnection connection, int sourceId, long remoteId, string name,
        int count, long updatedAt, bool saveLocally)
        => connection.Execute("""
            INSERT INTO NeteaseLibraryPlaylist(SourceId,RemoteId,Name,TrackCount,TracksUpdatedAt,IsLocalCollection)
            VALUES (?,?,?,?,?,?) ON CONFLICT(SourceId,RemoteId) DO UPDATE SET
                Name=excluded.Name, TrackCount=excluded.TrackCount, TracksUpdatedAt=excluded.TracksUpdatedAt,
                IsLocalCollection=MAX(NeteaseLibraryPlaylist.IsLocalCollection,excluded.IsLocalCollection),
                IsHidden=CASE WHEN excluded.IsLocalCollection=1 THEN 0 ELSE NeteaseLibraryPlaylist.IsHidden END
            """, sourceId, remoteId, name, count, updatedAt, saveLocally);

    internal static void MarkLocal(SQLiteConnection connection, int sourceId, long remoteId)
    {
        if (connection.Execute("UPDATE NeteaseLibraryPlaylist SET IsLocalCollection=1, IsHidden=0 WHERE SourceId=? AND RemoteId=?", sourceId, remoteId) != 1)
            throw new InvalidOperationException("Local playlist was not created");
    }

    internal static bool HideLocal(SQLiteConnection connection, int sourceId, long remoteId)
    {
        if (sourceId <= 0 || remoteId <= 0) return false;
        int changed = connection.Execute("UPDATE NeteaseLibraryPlaylist SET IsHidden=1 WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        if (changed == 0) return false;
        connection.Execute("DELETE FROM NeteaseLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        return true;
    }

    internal static bool RemoveUnsubscribed(SQLiteConnection connection, int sourceId, long remoteId)
    {
        if (connection.ExecuteScalar<int>("SELECT IsLocalCollection OR IsHidden FROM NeteaseLibraryPlaylist WHERE SourceId=? AND RemoteId=?", sourceId, remoteId) != 0)
            return false;
        connection.Execute("DELETE FROM NeteaseLibraryPlaylistTrack WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        connection.Execute("DELETE FROM NeteaseLibraryPlaylist WHERE SourceId=? AND RemoteId=?", sourceId, remoteId);
        return true;
    }
}
