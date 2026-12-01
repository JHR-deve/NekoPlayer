using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.WebDav;

namespace WinUIMusicPlayer.Services;

public partial class MusicDatabaseService
{
    public async Task<List<WebDavSource>> GetWebDavSourcesAsync()
    {
        await WhenInitialized;
        return await _dbConnection.Table<WebDavSource>().ToListAsync();
    }
    private static void MigrateWebDavScopes(SQLite.SQLiteConnection db)
    {
        foreach (var source in db.Table<WebDavSource>())
            ApplyWebDavScope(db, source);
    }

    private static void ApplyWebDavScope(SQLite.SQLiteConnection db, WebDavSource source)
    {
        var connection = new WebDavConnection(WebDavTransport.NormalizeRoot(source.BaseUri), "", "");
        var roots = source.Roots.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (roots.Length == 0) roots = [connection.Root.AbsolutePath];
        var sql = new StringBuilder("SourceId = ? AND NOT (");
        var parameters = new List<object>(1 + roots.Length * 2) { source.Id };
        for (int i = 0; i < roots.Length; i++)
        {
            string root = WebDavTransport.Resolve(connection, roots[i]).AbsolutePath.TrimEnd('/') + "/";
            if (i != 0) sql.Append(" OR ");
            // 按完整目录前缀匹配，避免 music/ 匹配 music-old/ 或把 %、_ 当通配符。
            sql.Append("substr(Href, 1, ?) = ? COLLATE BINARY");
            parameters.Add(root.Length);
            parameters.Add(root);
        }
        sql.Append(')');
        var args = parameters.ToArray();
        db.Execute("UPDATE RemoteTrack SET Missing=1 WHERE Missing=0 AND " + sql, args);
        db.Execute("UPDATE Music SET IsDetached=1,IsMissing=1 WHERE IsDetached=0 AND Id IN (SELECT MusicId FROM RemoteTrack WHERE " + sql + ")", args);
    }
    /// <summary>保留缺失版本的资料和歌曲共享状态，显式解绑的墓碑不进入曲库。</summary>
    public Task<List<Music>> GetVisibleMusicAsync() => _dbConnection.QueryAsync<Music>(
        "SELECT Music.* FROM Music WHERE IsDetached=0 ORDER BY Title");
    public Task<RemoteTrack?> GetRemoteTrackAsync(int musicId) => _dbConnection.FindAsync<RemoteTrack>(musicId)!;
    public Task<List<RemoteTrack>> GetVisibleRemoteTracksAsync() => _dbConnection.QueryAsync<RemoteTrack>(
        "SELECT r.* FROM RemoteTrack r WHERE EXISTS(SELECT 1 FROM Music m WHERE m.Id=r.MusicId AND m.IsDetached=0)");
    public async Task<WebDavCacheSettings> GetWebDavCacheSettingsAsync()
    {
        await WhenInitialized;
        return await _dbConnection.FindAsync<WebDavCacheSettings>(1) ?? new();
    }
    public Task RemoveWebDavSourceAsync(int sourceId) => _dbConnection.RunInTransactionAsync(db =>
    {
        db.Execute("UPDATE Music SET IsDetached=1,IsMissing=1 WHERE SourceId=?", sourceId);
        db.Execute("DELETE FROM RemoteTrack WHERE SourceId = ?", sourceId);
        db.Delete<WebDavSource>(sourceId);
    });
}
