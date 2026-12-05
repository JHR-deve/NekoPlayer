using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Tasks;
using SQLite;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services;
using WinUIMusicPlayer.Services.Kugou;

namespace WinUIMusicPlayer;

internal static class Upgrade200Library
{
    internal static string Journal => Path.Combine(AppContext.BaseDirectory, "v200-migration.pending");
    private static string? Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } path
        ? Path.Combine(path, "NekoPlayer", "DataBase") : null;

    private static string ActiveDatabase()
    {
        if (Documents is { } docs && File.Exists(Path.Combine(docs, LibraryDatabaseMigration.ActiveFile)))
            return Path.Combine(docs, LibraryDatabaseMigration.ActiveFile);
        string local = Path.Combine(AppPaths.LocalData, LibraryDatabaseMigration.ActiveFile);
        if (File.Exists(local)) return local;
        throw new IOException("The library initialized by the previous player could not be found.");
    }

    internal static async Task MigrateAsync()
    {
        string active = ActiveDatabase();
        using (var db = new SQLiteConnection(active, SQLiteOpenFlags.ReadOnly))
        {
            if (db.ExecuteScalar<int>("PRAGMA user_version") != 10 ||
                db.ExecuteScalar<int>("SELECT Version FROM SongVersionSchema WHERE Id=1") != 4)
                throw new InvalidDataException("Expected the initialized v1.0.2 music library.");
        }

        var connection = await V200LibraryMigration.OpenAsync(Documents, AppPaths.LocalData, async (db, _) =>
        {
            await db.CreateTableAsync<KugouAccount>();
            await db.CreateTableAsync<KugouTrackInfo>();
            await db.RunInTransactionAsync(KugouPlaylistStore.EnsureSchema);
        }, backup =>
        {
            string tmp = Journal + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
                {
                    output.Write(System.Text.Encoding.UTF8.GetBytes(Path.GetFileName(backup) + "\n" + active));
                    output.Flush(true);
                }
                File.Move(tmp, Journal);
            }
            finally { File.Delete(tmp); }
        });
        await connection.CloseAsync();
    }

    internal static void Restore()
    {
        if (!File.Exists(Journal)) return;
        string[] lines = File.ReadAllLines(Journal);
        string active = ActiveDatabase();
        const string prefix = "MusicDatabase.v10-to-v11.";
        if (lines.Length != 2 || !string.Equals(lines[1], active, StringComparison.OrdinalIgnoreCase) ||
            !lines[0].StartsWith(prefix, StringComparison.Ordinal) || !lines[0].EndsWith(".db", StringComparison.Ordinal))
            throw new InvalidDataException("Invalid database recovery journal.");
        string digest = lines[0][prefix.Length..^3];
        if (digest.Length != 64 || !Array.TrueForAll(digest.ToCharArray(), char.IsAsciiHexDigit))
            throw new InvalidDataException("Invalid database backup digest.");
        string backup = Path.Combine(Path.GetDirectoryName(active)!, "Backups", lines[0]);
        using (var bytes = File.OpenRead(backup))
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), digest, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The pre-upgrade backup checksum does not match.");
        using (var source = new SQLiteConnection(backup, SQLiteOpenFlags.ReadOnly))
        {
            if (source.ExecuteScalar<int>("PRAGMA user_version") != 10 || source.ExecuteScalar<string>("PRAGMA quick_check(1)") != "ok")
                throw new InvalidDataException("The pre-upgrade backup is invalid.");
            source.Backup(active);
        }
        File.Delete(Journal);
    }
}
