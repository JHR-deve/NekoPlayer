using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Auth;

public enum QrLoginState
{
    /// <summary>801 等待扫码。</summary>
    Waiting,
    /// <summary>802 已扫码，等待手机确认。</summary>
    Scanned,
    /// <summary>803 授权成功，凭证已写入会话。</summary>
    Authorized,
    /// <summary>800 二维码过期，需要重新生成。</summary>
    Expired,
}

/// <summary>
/// 扫码登录。二维码由宿主自行渲染（本库不引入图形依赖），
/// 内容为 <see cref="BuildLoginUrl"/> 返回的链接。
/// </summary>
public sealed class QrLogin(NeteaseClient client)
{
    /// <summary>取得 unikey。type=3 对应移动端扫码登录。</summary>
    public async Task<string> CreateKeyAsync(CancellationToken token = default)
    {
        var payload = new JsonObject { ["type"] = 3 };
        using var doc = await client.WeapiAsync("login/qrcode/unikey", payload, "login", token).ConfigureAwait(false);
        if (doc.RootElement.TryGetProperty("unikey", out var key) && key.ValueKind == JsonValueKind.String)
            return key.GetString() ?? throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "unikey 为空");
        throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "响应缺少 unikey");
    }

    public static string BuildLoginUrl(string unikey) => "https://music.163.com/login?codekey=" + unikey;

    /// <summary>轮询扫码状态。授权成功时服务端经 Set-Cookie 下发 MUSIC_U，已由客户端写入会话。</summary>
    public async Task<QrLoginState> CheckAsync(string unikey, CancellationToken token = default)
    {
        var payload = new JsonObject { ["key"] = unikey, ["type"] = 3 };
        using var doc = await client.WeapiAsync("login/qrcode/client/login", payload, "login", token,
            tolerateBusinessCode: true).ConfigureAwait(false);
        int code = doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number
            ? c.GetInt32() : 0;
        return code switch
        {
            800 => QrLoginState.Expired,
            801 => QrLoginState.Waiting,
            802 => QrLoginState.Scanned,
            803 => QrLoginState.Authorized,
            _ => throw new NeteaseApiException(NeteaseErrorKind.Business, code, "未知的扫码状态"),
        };
    }
}
