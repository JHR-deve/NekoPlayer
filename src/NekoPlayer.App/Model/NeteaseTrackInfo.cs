using SQLite;

namespace WinUIMusicPlayer.Model;

/// <summary>
/// 网易云曲目的来源侧信息，与 WebDAV 的 RemoteTrack 对等。
/// 曲库主表只存通用元数据，封面地址等来源专属字段放这里。
/// </summary>
public sealed class NeteaseTrackInfo
{
    [PrimaryKey]
    public int MusicId { get; set; }

    [Indexed]
    public int SourceId { get; set; }

    public string SongId { get; set; } = "";

    public string CoverUrl { get; set; } = "";

    public string AlbumId { get; set; } = "";

    public int Fee { get; set; }

    public bool NoCopyright { get; set; }
}
