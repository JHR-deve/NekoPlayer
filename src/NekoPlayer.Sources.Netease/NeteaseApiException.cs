namespace NekoPlayer.Sources.Netease;

/// <summary>接口返回的错误。Kind 决定上层是引导登录、退避重试，还是标记曲目不可播。</summary>
public enum NeteaseErrorKind
{
    /// <summary>业务失败，未细分。</summary>
    Business,
    /// <summary>登录态缺失或失效（如 code 301）。</summary>
    NotLoggedIn,
    /// <summary>风控拦截（-460 / 460），需退避并提示，不可立即重试。</summary>
    RiskControl,
    /// <summary>调用过频（503 / IP 高频）。</summary>
    RateLimited,
    /// <summary>网络或解析失败。</summary>
    Transport,
}

public sealed class NeteaseApiException : Exception
{
    public NeteaseApiException(NeteaseErrorKind kind, int code, string message)
        : base($"网易云接口失败 [{kind}] code={code}: {message}")
    {
        Kind = kind;
        Code = code;
    }

    public NeteaseErrorKind Kind { get; }
    public int Code { get; }
}
