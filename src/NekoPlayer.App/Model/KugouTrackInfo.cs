using SQLite;

namespace WinUIMusicPlayer.Model;

/// <summary>
/// 酷狗曲目的来源侧信息（保存三档音质 hash 与 mixsongid，播放取址与 KRC 歌词时使用）。
/// </summary>
public sealed class KugouTrackInfo
{
    [PrimaryKey]
    public int MusicId { get; set; }

    [Indexed]
    public int SourceId { get; set; }

    public string MixSongId { get; set; } = "";

    public string Hash128 { get; set; } = "";

    public string Hash320 { get; set; } = "";

    public string HashFlac { get; set; } = "";

    public string CoverUrl { get; set; } = "";

    public int Privilege { get; set; }
}
