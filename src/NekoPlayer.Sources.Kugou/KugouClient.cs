using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NekoPlayer.Sources.Kugou.Crypto;

namespace NekoPlayer.Sources.Kugou;

/// <summary>
/// 酷狗接口传输层：负责设备注册（dfid）、Android/Web 参数签名、分桶节流与错误分类。
/// 调用方负责 Dispose 返回的 JsonDocument。
/// </summary>
public sealed class KugouClient : IDisposable
{
    private const string GatewayBase = "https://gateway.kugou.com/";
    private const string AndroidUserAgent = "Android15-1070-11083-46-0-DiscoveryDRMV2-wifi";
    private const string WebUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36";

    private readonly HttpClient _http;
    private readonly RequestThrottle _throttle = new();
    private readonly SemaphoreSlim _dfidLock = new(1, 1);
    private readonly bool _ownsHttp;

    public KugouSession Session { get; }

    public KugouClient(KugouSession session, HttpMessageHandler? handler = null)
    {
        Session = session;
        _ownsHttp = handler is null;
        _http = handler is null
            ? new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All, UseCookies = false })
            : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(20);
    }

    /// <summary>确保会话已注册设备标识 dfid（幂等）。</summary>
    public async Task EnsureDfidAsync(CancellationToken token = default)
    {
        if (Session.HasDfid) return;
        await _dfidLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (Session.HasDfid) return;
            var snap = Session.Snapshot();
            string ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
            string payloadJson = new JsonObject
            {
                ["mid"] = snap.Mid,
                ["uuid"] = snap.Guid,
                ["appid"] = KugouCrypto.AndroidAppId,
                ["userid"] = snap.UserId,
            }.ToJsonString();
            string payloadBase64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(payloadJson));

            var query = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["appid"] = KugouCrypto.RegisterSalt,
                ["clientver"] = KugouCrypto.AndroidClientVer,
                ["mid"] = snap.Mid,
                ["clienttime"] = ts,
                ["userid"] = snap.UserId,
                ["platid"] = "4",
                ["part"] = "1",
                ["p.token"] = "",
                ["dfid"] = "-",
            };
            query["signature"] = KugouCrypto.SignRegister(query);

            using var doc = await SendCoreAsync(
                HttpMethod.Post,
                "https://userservice.kugou.com/risk/v1/r_register_dev",
                query,
                body: payloadBase64,
                contentType: "text/plain",
                userAgent: AndroidUserAgent,
                router: null,
                bucket: "default",
                tolerateBusinessCode: true,
                token: token).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("dfid", out var dfidEl)
                && dfidEl.ValueKind == JsonValueKind.String)
            {
                string? dfid = dfidEl.GetString();
                if (!string.IsNullOrWhiteSpace(dfid))
                    Session.Dfid = dfid;
            }
        }
        finally
        {
            _dfidLock.Release();
        }
    }

    public async Task<JsonDocument> GetAndroidAsync(
        string gatewayPath,
        IDictionary<string, string>? extraParams = null,
        string? router = null,
        string bucket = "default",
        bool tolerateBusinessCode = false,
        CancellationToken token = default)
    {
        await EnsureDfidAsync(token).ConfigureAwait(false);
        var query = BuildAndroidParams(extraParams);
        query["signature"] = KugouCrypto.SignAndroid(query);
        return await SendCoreAsync(
            HttpMethod.Get,
            GatewayBase + gatewayPath.TrimStart('/'),
            query,
            body: null,
            contentType: null,
            userAgent: AndroidUserAgent,
            router: router,
            bucket: bucket,
            tolerateBusinessCode: tolerateBusinessCode,
            token: token).ConfigureAwait(false);
    }

    public async Task<JsonDocument> PostAndroidAsync(
        string gatewayPath,
        string jsonBody,
        IDictionary<string, string>? extraParams = null,
        string? router = null,
        string bucket = "default",
        bool tolerateBusinessCode = false,
        CancellationToken token = default)
    {
        await EnsureDfidAsync(token).ConfigureAwait(false);
        var query = BuildAndroidParams(extraParams);
        query["signature"] = KugouCrypto.SignAndroid(query, jsonBody);
        return await SendCoreAsync(
            HttpMethod.Post,
            GatewayBase + gatewayPath.TrimStart('/'),
            query,
            body: jsonBody,
            contentType: "application/json",
            userAgent: AndroidUserAgent,
            router: router,
            bucket: bucket,
            tolerateBusinessCode: tolerateBusinessCode,
            token: token).ConfigureAwait(false);
    }

    public async Task<JsonDocument> GetWebSignedAsync(
        string fullUrl,
        IDictionary<string, string> parameters,
        string bucket = "default",
        bool tolerateBusinessCode = false,
        CancellationToken token = default)
    {
        await EnsureDfidAsync(token).ConfigureAwait(false);
        var snap = Session.Snapshot();
        var query = new Dictionary<string, string>(parameters, StringComparer.Ordinal);
        query.TryAdd("mid", snap.Mid);
        query.TryAdd("uuid", snap.Guid);
        query.TryAdd("dfid", snap.Dfid);
        query["signature"] = KugouCrypto.SignWeb(query);
        return await SendCoreAsync(
            HttpMethod.Get,
            fullUrl,
            query,
            body: null,
            contentType: null,
            userAgent: WebUserAgent,
            router: null,
            bucket: bucket,
            tolerateBusinessCode: tolerateBusinessCode,
            token: token).ConfigureAwait(false);
    }

    public Task<JsonDocument> GetUnsignedJsonAsync(
        string fullUrl,
        IDictionary<string, string>? parameters = null,
        string bucket = "default",
        bool tolerateBusinessCode = true,
        CancellationToken token = default)
        => SendCoreAsync(
            HttpMethod.Get,
            fullUrl,
            parameters,
            body: null,
            contentType: null,
            userAgent: WebUserAgent,
            router: null,
            bucket: bucket,
            tolerateBusinessCode: tolerateBusinessCode,
            token: token);

    private Dictionary<string, string> BuildAndroidParams(IDictionary<string, string>? extraParams)
    {
        var snap = Session.Snapshot();
        var query = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["appid"] = KugouCrypto.AndroidAppId,
            ["clientver"] = KugouCrypto.AndroidClientVer,
            ["mid"] = snap.Mid,
            ["dfid"] = snap.Dfid,
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(),
            ["userid"] = snap.UserId,
            ["token"] = snap.Token,
            ["uuid"] = snap.Guid,
        };
        if (extraParams is not null)
        {
            foreach (var pair in extraParams)
                query[pair.Key] = pair.Value;
        }
        return query;
    }

    private Task<JsonDocument> SendCoreAsync(
        HttpMethod method,
        string url,
        IDictionary<string, string>? query,
        string? body,
        string? contentType,
        string userAgent,
        string? router,
        string bucket,
        bool tolerateBusinessCode,
        CancellationToken token)
        => _throttle.RunAsync(bucket, async () =>
        {
            string fullUrl = AppendQuery(url, query);
            using var request = new HttpRequestMessage(method, fullUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
            if (!string.IsNullOrWhiteSpace(router))
                request.Headers.TryAddWithoutValidation("x-router", router);
            if (body is not null)
                request.Content = new StringContent(body, Encoding.UTF8, contentType ?? "application/json");

            HttpStatusCode statusCode;
            string text;
            try
            {
                using var response = await _http.SendAsync(request, token).ConfigureAwait(false);
                statusCode = response.StatusCode;
                text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                throw new KugouApiException(KugouErrorKind.Transport, 0, ex.Message);
            }

            if (statusCode == HttpStatusCode.TooManyRequests || statusCode == HttpStatusCode.ServiceUnavailable)
                throw new KugouApiException(KugouErrorKind.RateLimited, (int)statusCode, "服务端限流或暂时不可用");
            if ((int)statusCode >= 500)
                throw new KugouApiException(KugouErrorKind.Transport, (int)statusCode, $"HTTP {(int)statusCode}");

            JsonDocument document = ParseJson(text);
            if (tolerateBusinessCode) return document;

            var (status, errorCode, message) = ReadStatus(document.RootElement);
            // 酷狗接口通常 status == 1 且 error_code == 0 表示成功；部分接口不带 status（如 lyrics.kugou.com）
            if (status == 1 && errorCode == 0) return document;
            if (status == -1 && errorCode == 0) return document;

            KugouErrorKind kind = Classify(errorCode, message);
            document.Dispose();
            throw new KugouApiException(kind, errorCode != 0 ? errorCode : status, message);
        }, token);

    private static string AppendQuery(string url, IDictionary<string, string>? query)
    {
        if (query is null || query.Count == 0) return url;
        var sb = new StringBuilder(url);
        sb.Append(url.Contains('?') ? '&' : '?');
        bool first = true;
        foreach (var pair in query)
        {
            if (!first) sb.Append('&');
            first = false;
            sb.Append(Uri.EscapeDataString(pair.Key));
            sb.Append('=');
            sb.Append(Uri.EscapeDataString(pair.Value));
        }
        return sb.ToString();
    }

    private static JsonDocument ParseJson(string text)
    {
        string trimmed = text.Trim();
        // 兼容可能带 JSONP 外壳的响应（极少数场景）
        if (trimmed.Length > 2 && trimmed[0] != '{' && trimmed[0] != '[')
        {
            int start = trimmed.IndexOf('{');
            int end = trimmed.LastIndexOf('}');
            if (start >= 0 && end > start)
                trimmed = trimmed[start..(end + 1)];
        }
        try
        {
            return JsonDocument.Parse(trimmed);
        }
        catch (JsonException ex)
        {
            throw new KugouApiException(KugouErrorKind.Transport, 0, "响应不是合法 JSON: " + ex.Message);
        }
    }

    private static (int Status, int ErrorCode, string Message) ReadStatus(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return (1, 0, "");
        int status = -1;
        if (root.TryGetProperty("status", out var sEl) && sEl.ValueKind == JsonValueKind.Number)
            status = sEl.GetInt32();

        int errorCode = 0;
        foreach (string key in (string[])["error_code", "err_code", "errcode"])
        {
            if (root.TryGetProperty(key, out var eEl) && eEl.ValueKind == JsonValueKind.Number)
            {
                errorCode = eEl.GetInt32();
                break;
            }
        }

        string msg = "";
        foreach (string key in (string[])["error_msg", "errmsg", "error", "message", "msg"])
        {
            if (root.TryGetProperty(key, out var mEl) && mEl.ValueKind == JsonValueKind.String)
            {
                msg = mEl.GetString() ?? "";
                if (msg.Length > 0) break;
            }
        }
        return (status, errorCode, msg);
    }

    private static KugouErrorKind Classify(int errorCode, string message) => errorCode switch
    {
        20018 or 20019 or 20020 or 301 => KugouErrorKind.NotLoggedIn,
        20006 or 20010 => KugouErrorKind.RiskControl,
        429 or 503 => KugouErrorKind.RateLimited,
        _ when message.Contains("token", StringComparison.OrdinalIgnoreCase)
            || message.Contains("login", StringComparison.OrdinalIgnoreCase)
            => KugouErrorKind.NotLoggedIn,
        _ => KugouErrorKind.Business,
    };

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
        _dfidLock.Dispose();
    }
}
