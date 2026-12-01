namespace NekoPlayer.Sources.Netease.Crypto;

/// <summary>
/// eapi 请求体加密：把接口路径、JSON 与校验摘要按固定盐拼成明文，AES-ECB 后取大写 hex。
/// 取址等接口走此通道，且要求 Cookie 内携带设备与版本字段。
/// </summary>
internal static class EapiCrypto
{
    /// <param name="apiPath">形如 /api/song/enhance/player/url/v1 的原始接口路径。</param>
    public static string Encrypt(string apiPath, string json)
    {
        string digest = CryptoPresets.Md5LowerHex("nobody" + apiPath + "use" + json + "md5forencrypt");
        string message = string.Concat(apiPath, "-", CryptoPresets.EapiSalt, "-", json,
            "-", CryptoPresets.EapiSalt, "-", digest);
        return CryptoPresets.AesEcbToUpperHex(message, CryptoPresets.EapiKey);
    }

    public static string Decrypt(string upperHex) =>
        CryptoPresets.AesEcbDecryptUpperHex(upperHex, CryptoPresets.EapiKey);
}
