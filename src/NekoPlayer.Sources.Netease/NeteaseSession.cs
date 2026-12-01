using System.Security.Cryptography;

namespace NekoPlayer.Sources.Netease;

/// <summary>
/// 一个账号的会话状态。Cookie 以字典保存，便于登录写入、失效清除与整体导出。
/// 本类不做持久化，凭证的加密落盘由宿主负责。
/// </summary>
public sealed class NeteaseSession
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    /// <summary>
    /// 设备标识：52 位大写 hex。匿名注册会把它写进账号标识，
    /// 因此必须按账号生成一次并持久化，不能每次随机。
    /// </summary>
    public string DeviceId { get; set; } = NewDeviceId();

    public static string NewDeviceId() => Convert.ToHexString(RandomNumberGenerator.GetBytes(26));

    public bool IsLoggedIn
    {
        get { lock (_gate) return _cookies.TryGetValue("MUSIC_U", out var v) && v.Length > 0; }
    }

    public string? ProfileUserId { get; set; }
    public string? Nickname { get; set; }
    public string? AvatarUrl { get; set; }

    public void SetCookie(string name, string value)
    {
        lock (_gate) _cookies[name] = value;
    }

    public string? GetCookie(string name)
    {
        lock (_gate) return _cookies.GetValueOrDefault(name);
    }

    public void ClearLogin()
    {
        lock (_gate)
        {
            _cookies.Remove("MUSIC_U");
            _cookies.Remove("__csrf");
        }
        ProfileUserId = null;
        Nickname = null;
        AvatarUrl = null;
    }

    /// <summary>导出整条会话（含 MUSIC_U），仅供宿主加密保存。</summary>
    public IReadOnlyDictionary<string, string> ExportCookies()
    {
        lock (_gate) return new Dictionary<string, string>(_cookies, StringComparer.Ordinal);
    }

    public void ImportCookies(IEnumerable<KeyValuePair<string, string>> cookies)
    {
        lock (_gate)
        {
            _cookies.Clear();
            foreach (var pair in cookies) _cookies[pair.Key] = pair.Value;
        }
    }

    /// <summary>
    /// 构造 Cookie 头。eapi 通道要求设备与版本字段随 Cookie 一起发送，
    /// 且 os=pc 才能保证取到的码率正常。
    /// </summary>
    internal string BuildCookieHeader(bool eapi)
    {
        var parts = new List<string>();
        lock (_gate)
        {
            foreach (var pair in _cookies)
                if (pair.Value.Length > 0) parts.Add($"{pair.Key}={pair.Value}");
        }
        parts.Add("os=pc");
        parts.Add("appver=8.20.20.1000000");
        parts.Add("osver=16.2");
        parts.Add($"deviceId={DeviceId}");
        parts.Add($"NMTID={Convert.ToHexString(RandomNumberGenerator.GetBytes(8))}");
        if (eapi)
        {
            parts.Add("versioncode=140");
            parts.Add("buildver=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            parts.Add("resolution=1920x1080");
            parts.Add("channel=netease");
            parts.Add($"requestId={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Random.Shared.Next(1000):D4}");
        }
        return string.Join("; ", parts);
    }
}
