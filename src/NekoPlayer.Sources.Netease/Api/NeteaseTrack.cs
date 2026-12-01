namespace NekoPlayer.Sources.Netease.Api;

/// <summary>
/// 网易云曲目的元数据投影，字段按写入曲库所需裁剪。
/// Fee: 0 免费 / 1 VIP / 4 付费专辑 / 8 低音质免费，用于列表标注，不用于绕过限制。
/// </summary>
public sealed record NeteaseTrack
{
    public required string Id { get; init; }
    public string Title { get; init; } = "";
    public string Artists { get; init; } = "";
    public string Album { get; init; } = "";
    public string AlbumId { get; init; } = "";
    public long DurationMs { get; init; }
    public string? CoverUrl { get; init; }
    public int Fee { get; init; }
    /// <summary>服务端标记无版权或不可播；列表置灰用，不做任何绕过。</summary>
    public bool NoCopyright { get; init; }
    /// <summary>详情给出的最高可用档采样率（h/m/l/sq/hr 的 sr）。</summary>
    public int SampleRate { get; init; }
    /// <summary>最高可用档码率，单位 bps。</summary>
    public int BitRate { get; init; }
    /// <summary>最高可用档容器（flac/mp3 等），由档位推断。</summary>
    public string Container { get; init; } = "";
    /// <summary>位深仅在无损档可确定，其余留 0 表示未知，不猜测。</summary>
    public int BitDepth { get; init; }
}
