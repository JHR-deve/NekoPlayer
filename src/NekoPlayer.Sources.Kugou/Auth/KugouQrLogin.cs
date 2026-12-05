using System.Text.Json;
using NekoPlayer.Sources.Kugou.Crypto;

namespace NekoPlayer.Sources.Kugou.Auth;

public enum KugouQrState
{
    /// <summary>status=1 等待扫码。</summary>
    Waiting,
    /// <summary>status=2 已扫码，等待手机确认。</summary>
    Scanned,
    /// <summary>status=4 授权成功，已获取 userid 与 token。</summary>
    Authorized,
    /// <summary>status=0 二维码过期。</summary>
    Expired,
}

public sealed record KugouQrTicket(string Key, string LoginUrl, string? PngBase64);

public sealed record KugouQrCheckResult(
    KugouQrState State,
    string? UserId = null,
    string? Token = null,
    string? Nickname = null,
    string? AvatarUrl = null);

/// <summary>
/// 酷狗扫码登录（login-user.kugou.com/v2/qrcode 与 /v2/get_userinfo_qrcode）。
/// </summary>
public sealed class KugouQrLogin(KugouClient client)
{
    public async Task<KugouQrTicket> CreateAsync(CancellationToken token = default)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["appid"] = "1001",
            ["type"] = "1",
            ["plat"] = "4",
            ["qrcode_txt"] = $"https://h5.kugou.com/apps/loginQRCode/html/index.html?appid={KugouCrypto.AndroidAppId}&",
            ["srcappid"] = "2919",
            ["clientver"] = "8131",
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
        };

        using var doc = await client.GetWebSignedAsync(
            "https://login-user.kugou.com/v2/qrcode",
            parameters,
            bucket: "login",
            tolerateBusinessCode: false,
            token: token).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            throw new KugouApiException(KugouErrorKind.Business, 0, "二维码响应缺少 data");

        string? key = data.TryGetProperty("qrcode", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
            ? keyEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(key))
            throw new KugouApiException(KugouErrorKind.Business, 0, "二维码响应缺少 qrcode");

        string? img = data.TryGetProperty("qrcode_img", out var imgEl) && imgEl.ValueKind == JsonValueKind.String
            ? imgEl.GetString() : null;
        string url = $"https://h5.kugou.com/apps/loginQRCode/html/index.html?qrcode={Uri.EscapeDataString(key)}";
        return new KugouQrTicket(key, url, img);
    }

    public async Task<KugouQrCheckResult> CheckAsync(string qrKey, CancellationToken token = default)
    {
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["plat"] = "4",
            ["appid"] = KugouCrypto.AndroidAppId,
            ["srcappid"] = "2919",
            ["qrcode"] = qrKey,
            ["clientver"] = "8131",
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
        };

        using var doc = await client.GetWebSignedAsync(
            "https://login-user.kugou.com/v2/get_userinfo_qrcode",
            parameters,
            bucket: "login",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
            return new KugouQrCheckResult(KugouQrState.Waiting);

        int status = data.TryGetProperty("status", out var sEl) && sEl.ValueKind == JsonValueKind.Number
            ? sEl.GetInt32() : 1;

        return status switch
        {
            0 => new KugouQrCheckResult(KugouQrState.Expired),
            1 => new KugouQrCheckResult(KugouQrState.Waiting),
            2 => new KugouQrCheckResult(KugouQrState.Scanned),
            4 => ApplyAuthorized(data),
            _ => new KugouQrCheckResult(KugouQrState.Waiting),
        };
    }

    private KugouQrCheckResult ApplyAuthorized(JsonElement data)
    {
        string userId = ReadStringOrNumber(data, "userid") ?? "0";
        string token = ReadStringOrNumber(data, "token") ?? "";
        string? nickname = ReadStringOrNumber(data, "nickname");
        string? pic = ReadStringOrNumber(data, "pic");
        if (!string.IsNullOrWhiteSpace(pic) && pic.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            pic = "https://" + pic[7..];

        if (userId != "0" && !string.IsNullOrWhiteSpace(token))
            client.Session.ApplyLogin(userId, token, nickname, pic);

        return new KugouQrCheckResult(KugouQrState.Authorized, userId, token, nickname, pic);
    }

    private static string? ReadStringOrNumber(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }
}
