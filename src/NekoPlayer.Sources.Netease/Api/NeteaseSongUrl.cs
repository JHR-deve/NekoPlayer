namespace NekoPlayer.Sources.Netease.Api;

/// <summary>可播性三态。试听与不可播必须显式建模，不能当成正常曲目静默播放。</summary>
public enum NeteaseAvailability
{
    Playable,
    /// <summary>VIP 试听片段，服务端只给前若干秒。</summary>
    Trial,
    /// <summary>无版权、无权限或取址失败。</summary>
    Unavailable,
}

/// <summary>
/// 取址结果。URL 自带 expi（实测 1200 秒），只在内存短缓存，禁止落盘复用。
/// </summary>
public sealed record NeteaseSongUrl
{
    public required string SongId { get; init; }
    public required NeteaseAvailability Availability { get; init; }
    public string? Url { get; init; }
    /// <summary>服务端实际给出的音质档位，可能低于请求档位（降级）。</summary>
    public string? Level { get; init; }
    public long Bitrate { get; init; }
    public long SizeBytes { get; init; }
    public int ExpiresSeconds { get; init; }
    public string? Container { get; init; }
    /// <summary>试听片段时长（秒），仅 Trial 有值。</summary>
    public int TrialSeconds { get; init; }
    public int Code { get; init; }

    /// <summary>请求档位与实际档位不一致即为降级，UI 需提示。</summary>
    public bool IsDowngraded(string requestedLevel) =>
        Availability != NeteaseAvailability.Unavailable
        && !string.IsNullOrEmpty(Level)
        && !string.Equals(Level, requestedLevel, StringComparison.Ordinal);
}
