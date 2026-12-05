using SQLite;

namespace WinUIMusicPlayer.Model;

/// <summary>来源类型。决定播放提供者、缓存键与是否参与文件夹浏览。</summary>
public enum MusicSourceKind
{
    /// <summary>本地扫描根与外部导入，SourceId 恒为 0，不占本表行。</summary>
    Local = 0,
    WebDav = 1,
    Netease = 2,
    Kugou = 3,
}

/// <summary>
/// 来源目录与统一发号器。各来源的专属配置仍存各自的表
/// （WebDavSource / NeteaseAccount），本表只负责 Id、类型与展示名。
/// <para>
/// 存在的原因：<see cref="Music.SourceId"/> 是单个 int，不带类型信息。
/// 若各来源表各自自增，Id 必然撞车，来源筛选会把不同来源的曲目混在一起。
/// </para>
/// </summary>
public sealed class MusicSource
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    public int Kind { get; set; }

    public string Name { get; set; } = "";

    public bool Enabled { get; set; } = true;

    /// <summary>子类型配置表中的主键。存量 WebDAV 行与本表 Id 相同，以保持既有 Music.SourceId 有效。</summary>
    public int RefId { get; set; }

    [Ignore]
    public MusicSourceKind SourceKind => (MusicSourceKind)Kind;
}
