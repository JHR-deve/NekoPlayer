using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoPlayer.Sources.Netease.Crypto;

namespace NekoPlayer.Sources.Netease;

/// <summary>
/// 网易云私有接口的请求通道。只负责加密、请求头、节流与错误分类，
/// 不含业务语义；业务端点封装在 Api/ 下。
/// 调用方负责 Dispose 返回的 JsonDocument。
/// </summary>
public sealed class NeteaseClient : IDisposable
{
    private const string WeapiBase = "https://music.163.com/weapi/";
    private const string EapiBase = "https://interface.music.163.com/eapi/";
    private const string PcUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";
    private const string MobileUserAgent = "NeteaseMusic 9.0.90/5038 (iPhone; iOS 16.2; zh_CN)";

    private readonly HttpClient _http;
    private readonly RequestThrottle _throttle = new();
    private readonly bool _ownsHttp;

    public NeteaseSession Session { get; }

    public NeteaseClient(NeteaseSession session, HttpMessageHandler? handler = null)
    {
        Session = session;
        _ownsHttp = handler is null;
        _http = handler is null
            ? new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(20);
    }

    /// <param name="path">weapi 路径，不含 /weapi/ 前缀，如 v1/album/123。</param>
    /// <param name="tolerateBusinessCode">扫码轮询等接口用 801/802 表达正常中间态，需放行普通业务码。</param>
    public Task<JsonDocument> WeapiAsync(string path, JsonObject payload, string bucket = "default",
        CancellationToken token = default, bool tolerateBusinessCode = false)
    {
        payload["csrf_token"] = Session.GetCookie("__csrf") ?? "";
        string json = payload.ToJsonString();
        var (paramsValue, encSecKey) = WeapiCrypto.Encrypt(json);
        string body = $"params={Uri.EscapeDataString(paramsValue)}&encSecKey={encSecKey}";
        return SendAsync(WeapiBase + path, body, eapi: false, bucket, token, tolerateBusinessCode);
    }

    /// <param name="apiPath">原始接口路径，形如 /api/song/enhance/player/url/v1。</param>
    public Task<JsonDocument> EapiAsync(string apiPath, JsonObject payload, string bucket = "default",
        CancellationToken token = default)
    {
        const string prefix = "/api/";
        if (!apiPath.StartsWith(prefix, StringComparison.Ordinal))
            throw new ArgumentException("eapi 需要 /api/ 开头的原始路径", nameof(apiPath));
        string encrypted = EapiCrypto.Encrypt(apiPath, payload.ToJsonString());
        string body = "params=" + encrypted;
        return SendAsync(EapiBase + apiPath[prefix.Length..], body, eapi: true, bucket, token, false);
    }

    /// <summary>播放日志走独立 clientlog 域名，设备头同时参与 eapi 加密。</summary>
    internal Task<JsonDocument> PlaybackLogAsync(JsonObject payload, string credential, CancellationToken token)
    {
        var header = new JsonObject
        {
            ["os"] = "osx", ["appver"] = "3.1.10.5100", ["osver"] = "15.5",
            ["deviceId"] = Session.DeviceId, ["versioncode"] = "140",
            ["mobilename"] = "", ["resolution"] = "1920x1080", ["channel"] = "netease",
            ["buildver"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["requestId"] = $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}_{Random.Shared.Next(1000):D4}",
            ["__csrf"] = Session.GetCookie("__csrf") ?? "",
            ["MUSIC_U"] = credential,
        };
        string cookie = string.Join("; ", header.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value!.GetValue<string>())));
        payload["header"] = header;
        payload["e_r"] = false;
        string body = "params=" + EapiCrypto.Encrypt("/api/feedback/weblog", payload.ToJsonString());
        return SendAsync("https://clientlog.music.163.com/eapi/feedback/weblog", body,
            true, "playback", token, false, cookie,
            "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36",
            credential);
    }

    private Task<JsonDocument> SendAsync(string url, string body, bool eapi, string bucket, CancellationToken token,
        bool tolerateBusinessCode, string? cookie = null, string? userAgent = null, string? playbackCredential = null)
        => _throttle.RunAsync(bucket, async () =>
        {
            if (playbackCredential is not null && Session.GetCookie("MUSIC_U") != playbackCredential)
                throw new NeteaseApiException(NeteaseErrorKind.NotLoggedIn, 301, "播放会话登录状态已改变");
            using var request = new HttpRequestMessage(HttpMethod.Post, url);
            request.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent ?? (eapi ? MobileUserAgent : PcUserAgent));
            request.Headers.TryAddWithoutValidation("Referer", "https://music.163.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://music.163.com");
            request.Headers.TryAddWithoutValidation("Cookie", cookie ?? Session.BuildCookieHeader(eapi));

            HttpResponseMessage response;
            string text;
            try
            {
                response = await _http.SendAsync(request, token).ConfigureAwait(false);
                using (response)
                {
                    if (playbackCredential is null) CaptureCookies(response);
                    text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                throw new NeteaseApiException(NeteaseErrorKind.Transport, 0, ex.Message);
            }

            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw new NeteaseApiException(NeteaseErrorKind.RateLimited, 503, "服务端提示调用过频");

            if (playbackCredential is not null && response.StatusCode == HttpStatusCode.TooManyRequests)
                throw new NeteaseApiException(NeteaseErrorKind.RateLimited, 429, "服务端提示调用过频");
            if (playbackCredential is not null && response.StatusCode == HttpStatusCode.Forbidden)
                throw new NeteaseApiException(NeteaseErrorKind.RiskControl, 403, "服务端拒绝播放上报");

            JsonDocument document = ParseBody(text, eapi);
            int code = ReadCode(document.RootElement);
            if (code is 200 or 0) return document;

            string message = ReadMessage(document.RootElement);
            NeteaseErrorKind kind = playbackCredential is not null && code == 403
                ? NeteaseErrorKind.RiskControl : Classify(code);
            if (tolerateBusinessCode && kind == NeteaseErrorKind.Business) return document;
            document.Dispose();
            throw new NeteaseApiException(kind, code, message);
        }, token);

    /// <summary>
    /// 登录与匿名注册通过 Set-Cookie 下发凭证（MUSIC_U / __csrf / MUSIC_A）。
    /// 这里手工接管 Cookie，因此必须显式回写会话，否则登录态永远拿不到。
    /// </summary>
    private void CaptureCookies(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var values)) return;
        foreach (string raw in values)
        {
            int eq = raw.IndexOf('=');
            if (eq <= 0) continue;
            string name = raw[..eq].Trim();
            int end = raw.IndexOf(';', eq);
            string value = (end < 0 ? raw[(eq + 1)..] : raw[(eq + 1)..end]).Trim();
            if (name.Length == 0 || value.Length == 0 || value == "deleted") continue;
            Session.SetCookie(name, value);
        }
    }

    /// <summary>eapi 可能返回加密回包（大写 hex），非 JSON 时按同密钥解一次。</summary>
    private static JsonDocument ParseBody(string text, bool eapi)
    {
        string trimmed = text.TrimStart();
        if (trimmed.Length > 0 && trimmed[0] == '{')
        {
            try { return JsonDocument.Parse(trimmed); }
            catch (JsonException ex) { throw new NeteaseApiException(NeteaseErrorKind.Transport, 0, "响应不是合法 JSON: " + ex.Message); }
        }
        if (eapi && trimmed.Length > 0 && IsHex(trimmed))
        {
            try { return JsonDocument.Parse(EapiCrypto.Decrypt(trimmed)); }
            catch (Exception ex) { throw new NeteaseApiException(NeteaseErrorKind.Transport, 0, "eapi 回包解密失败: " + ex.Message); }
        }
        throw new NeteaseApiException(NeteaseErrorKind.Transport, 0,
            "无法识别的响应: " + trimmed[..Math.Min(120, trimmed.Length)]);
    }

    private static bool IsHex(string text)
    {
        foreach (char c in text)
            if (!Uri.IsHexDigit(c)) return false;
        return text.Length % 32 == 0;
    }

    private static int ReadCode(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return 200;
        if (root.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number)
            return code.GetInt32();
        // 部分接口不带 code，有结果即视为成功。
        return 200;
    }

    private static string ReadMessage(JsonElement root)
    {
        foreach (string key in (string[])["message", "msg", "error"])
            if (root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? "";
        return "";
    }

    private static NeteaseErrorKind Classify(int code) => code switch
    {
        301 => NeteaseErrorKind.NotLoggedIn,
        -460 or 460 => NeteaseErrorKind.RiskControl,
        429 or 503 => NeteaseErrorKind.RateLimited,
        _ => NeteaseErrorKind.Business,
    };

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
