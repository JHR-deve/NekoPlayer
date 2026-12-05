namespace NekoPlayer.Sources.Kugou;

/// <summary>酷狗接口错误分类，供上层决定重试、提示重新登录或标记曲目状态。</summary>
public enum KugouErrorKind
{
    Business,
    NotLoggedIn,
    RiskControl,
    RateLimited,
    Transport,
}

public sealed class KugouApiException : Exception
{
    public KugouApiException(KugouErrorKind kind, int code, string message)
        : base($"酷狗接口失败 [{kind}] code={code}: {message}")
    {
        Kind = kind;
        Code = code;
    }

    public KugouErrorKind Kind { get; }
    public int Code { get; }
}
