using Microsoft.Extensions.Logging;
using SQLite;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services;

/// <summary>
/// 来源 Id 的唯一发号处。任何来源写入 Music.SourceId 前必须先在此登记，
/// 否则不同来源表的自增 Id 会撞车。
/// </summary>
public sealed class SourceRegistry(SQLiteAsyncConnection database, ILogger<SourceRegistry> logger)
{
    private readonly Dictionary<int, MusicSource> _cache = [];
    private readonly object _gate = new();
    private bool _loaded;
    private readonly HashSet<int> _warned = [];

    /// <summary>
    /// 存量 WebDAV 来源镜像进目录表，Id 原样保留，使既有 Music.SourceId 继续有效。
    /// 幂等：已登记的 Id 不重复插入。
    /// </summary>
    public async Task MirrorWebDavSourcesAsync()
    {
        var sources = await database.Table<WebDavSource>().ToListAsync().ConfigureAwait(false);
        foreach (var source in sources)
        {
            int exists = await database.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM MusicSource WHERE Id=?", source.Id).ConfigureAwait(false);
            if (exists != 0) continue;
            // 显式指定 Id 插入：本表是发号器，存量 Id 必须保持不变。
            await database.ExecuteAsync(
                "INSERT INTO MusicSource(Id,Kind,Name,Enabled,RefId) VALUES(?,?,?,?,?)",
                source.Id, (int)MusicSourceKind.WebDav, source.Name, source.Enabled ? 1 : 0, source.Id)
                .ConfigureAwait(false);
            logger.LogInformation("来源目录登记存量 WebDAV：{Id} {Name}", source.Id, source.Name);
        }
        await ListAsync().ConfigureAwait(false);
    }

    /// <summary>登记新来源并返回分配到的 Id。refId 为子类型配置表主键。</summary>
    public async Task<int> RegisterAsync(MusicSourceKind kind, string name, int refId)
    {
        var row = new MusicSource { Kind = (int)kind, Name = name, Enabled = true, RefId = refId };
        await database.InsertAsync(row).ConfigureAwait(false);
        await ListAsync().ConfigureAwait(false);
        return row.Id;
    }

    /// <summary>回填子类型主键。来源表先发号、后写入自身行时使用。</summary>
    public async Task SetRefAsync(int sourceId, int refId)
    {
        await database.ExecuteAsync("UPDATE MusicSource SET RefId=? WHERE Id=?", refId, sourceId)
            .ConfigureAwait(false);
        await ListAsync().ConfigureAwait(false);
    }

    /// <summary>按子类型主键查已登记的来源；未登记返回 null。</summary>
    public async Task<MusicSource?> FindByRefAsync(MusicSourceKind kind, int refId)
    {
        return await database.Table<MusicSource>()
            .Where(s => s.Kind == (int)kind && s.RefId == refId)
            .FirstOrDefaultAsync().ConfigureAwait(false);
    }

    public async Task RemoveAsync(int sourceId)
    {
        await database.ExecuteAsync("DELETE FROM MusicSource WHERE Id=?", sourceId).ConfigureAwait(false);
        await ListAsync().ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<MusicSource>> ListAsync()
    {
        var rows = await database.Table<MusicSource>().ToListAsync().ConfigureAwait(false);
        lock (_gate)
        {
            _cache.Clear();
            foreach (var row in rows) _cache[row.Id] = row;
            _loaded = true;
        }
        return rows;
    }

    /// <summary>
    /// 热路径用：取来源类型。未登记说明曲库存在孤儿行（历史上退出登录曾注销来源却留下曲目）。
    /// 这里不再抛异常——抛出会连带击穿封面加载、可播性判定与引擎首推，把一处数据不一致
    /// 放大成整个应用不可用。改为告警一次并按本地降级，下游会自然失败到默认封面/不可播。
    /// </summary>
    public MusicSourceKind KindOf(int sourceId)
    {
        if (sourceId == 0) return MusicSourceKind.Local;
        lock (_gate)
        {
            if (_cache.TryGetValue(sourceId, out var row)) return row.SourceKind;
            if (_warned.Add(sourceId))
                logger.LogWarning("Music.SourceId={SourceId} 未在来源目录登记，按本地降级处理", sourceId);
        }
        return MusicSourceKind.Local;
    }

    /// <summary>更新来源展示名（账号昵称变更后同步）。</summary>
    public async Task SetNameAsync(int sourceId, string name)
    {
        await database.ExecuteAsync("UPDATE MusicSource SET Name=? WHERE Id=?", name, sourceId).ConfigureAwait(false);
        await ListAsync().ConfigureAwait(false);
    }

    /// <summary>启用/停用来源。退出登录只停用，不注销，避免其曲目变成孤儿。</summary>
    public async Task SetEnabledAsync(int sourceId, bool enabled)
    {
        await database.ExecuteAsync("UPDATE MusicSource SET Enabled=? WHERE Id=?", enabled ? 1 : 0, sourceId)
            .ConfigureAwait(false);
        await ListAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// 修复孤儿：曲库里存在但目录未登记的 SourceId 重新登记为停用来源。
    /// 类型按曲库路径前缀推断，幂等，可重复执行。
    /// </summary>
    public async Task<int> RepairOrphansAsync()
    {
        var orphanIds = new List<int>();
        var rows = await database.QueryAsync<OrphanRow>(
            "SELECT DISTINCT m.SourceId AS SourceId, MIN(m.Path) AS SamplePath FROM Music m " +
            "LEFT JOIN MusicSource s ON m.SourceId = s.Id " +
            "WHERE m.SourceId <> 0 AND m.IsDetached = 0 AND s.Id IS NULL GROUP BY m.SourceId").ConfigureAwait(false);
        foreach (var row in rows) orphanIds.Add(row.SourceId);
        if (orphanIds.Count == 0) return 0;
        foreach (var row in rows)
        {
            var kind = row.SamplePath?.StartsWith("netease://", StringComparison.Ordinal) == true
                ? MusicSourceKind.Netease
                : row.SamplePath?.StartsWith("kugou://", StringComparison.Ordinal) == true
                    ? MusicSourceKind.Kugou
                    : MusicSourceKind.WebDav;
            await database.ExecuteAsync(
                "INSERT INTO MusicSource(Id,Kind,Name,Enabled,RefId) VALUES(?,?,?,0,0)",
                row.SourceId, (int)kind, $"已失效来源 {row.SourceId}").ConfigureAwait(false);
            logger.LogWarning("修复孤儿来源：SourceId={SourceId} 类型={Kind}", row.SourceId, kind);
        }
        await ListAsync().ConfigureAwait(false);
        return orphanIds.Count;
    }

    private sealed class OrphanRow
    {
        public int SourceId { get; set; }
        public string? SamplePath { get; set; }
    }

    public void Invalidate()
    {
        lock (_gate) { _cache.Clear(); _loaded = false; }
    }
}
