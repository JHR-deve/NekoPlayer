using System.Security.Cryptography;
using System.Text;

namespace NekoPlayer.Sources.Netease.Crypto;

/// <summary>
/// 网易云私有接口的协议常量与对称加密原语。
/// 常量取自公开开源实现（api-enhanced / Restored 版 util/crypto.js，MIT），属协议事实参数；
/// 服务端变更时只需改这里。集中放置便于对照与排查。
/// </summary>
internal static class CryptoPresets
{
    /// <summary>weapi 第一层 AES 的固定密钥。</summary>
    public const string WeapiPresetKey = "0CoJUm6Qyw8W8jud";

    /// <summary>weapi 两层 AES 共用的 IV。</summary>
    public const string WeapiIv = "0102030405060708";

    /// <summary>weapi 用于加密随机密钥的 RSA 模数（1024 bit，hex）。</summary>
    public const string WeapiModulus =
        "00e0b509f6259df8642dbc35662901477df22677ec152b5ff68ace615bb7b725152b3ab17a876aea8a5aa76d2e417629ec4ee341f56135fccf695280104e0312ecbda92557c93870114af6c9d05c4f7f0c3685b7a46bee255932575cce10b424d813cfe4875d3e82047b97ddef52741d546b8e289dc6935b3ece0462db0a22b8e7";

    public const string WeapiPublicExponent = "010001";

    /// <summary>eapi 的 AES-ECB 密钥。</summary>
    public const string EapiKey = "e82ckenh8dichen8";

    /// <summary>eapi 明文拼接用的分隔盐。</summary>
    public const string EapiSalt = "36cd479b6b5";

    /// <summary>随机密钥字符集，与上游 base62 一致。</summary>
    public const string Base62 = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    public static string AesCbcToBase64(string plain, string key)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.ASCII.GetBytes(key);
        aes.IV = Encoding.ASCII.GetBytes(WeapiIv);
        using var encryptor = aes.CreateEncryptor();
        byte[] input = Encoding.UTF8.GetBytes(plain);
        return Convert.ToBase64String(encryptor.TransformFinalBlock(input, 0, input.Length));
    }

    public static string AesEcbToUpperHex(string plain, string key)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.ASCII.GetBytes(key);
        using var encryptor = aes.CreateEncryptor();
        byte[] input = Encoding.UTF8.GetBytes(plain);
        return Convert.ToHexString(encryptor.TransformFinalBlock(input, 0, input.Length));
    }

    public static string AesEcbDecryptUpperHex(string hex, string key)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = Encoding.ASCII.GetBytes(key);
        using var decryptor = aes.CreateDecryptor();
        byte[] input = Convert.FromHexString(hex);
        return Encoding.UTF8.GetString(decryptor.TransformFinalBlock(input, 0, input.Length));
    }

    public static string Md5LowerHex(string text) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public static string RandomBase62(int length)
    {
        var buffer = new char[length];
        for (int i = 0; i < length; i++)
            buffer[i] = Base62[RandomNumberGenerator.GetInt32(Base62.Length)];
        return new string(buffer);
    }
}
