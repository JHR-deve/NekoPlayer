using System.Globalization;
using System.Numerics;
using System.Text;

namespace NekoPlayer.Sources.Netease.Crypto;

/// <summary>
/// weapi 请求体加密：JSON 先经固定密钥 AES-CBC，再经随机密钥 AES-CBC 得到 params；
/// 随机密钥反序后做裸 RSA（modPow）得到 encSecKey。
/// 登录类与多数业务接口走此通道。
/// </summary>
internal static class WeapiCrypto
{
    public static (string Params, string EncSecKey) Encrypt(string json)
    {
        string secret = CryptoPresets.RandomBase62(16);
        string first = CryptoPresets.AesCbcToBase64(json, CryptoPresets.WeapiPresetKey);
        string second = CryptoPresets.AesCbcToBase64(first, secret);
        return (second, EncryptSecret(secret));
    }

    /// <summary>上游是 bigInt.modPow 后补零到 256 位 hex，不是标准 RSA 封装，因此直接用 BigInteger。</summary>
    private static string EncryptSecret(string secret)
    {
        char[] reversed = secret.ToCharArray();
        Array.Reverse(reversed);
        // 前导 0 保证按无符号解析，避免最高位为 1 时被当成负数。
        string textHex = "0" + Convert.ToHexString(Encoding.ASCII.GetBytes(new string(reversed)));
        var value = BigInteger.Parse(textHex, NumberStyles.HexNumber);
        var exponent = BigInteger.Parse("0" + CryptoPresets.WeapiPublicExponent, NumberStyles.HexNumber);
        var modulus = BigInteger.Parse(CryptoPresets.WeapiModulus, NumberStyles.HexNumber);
        var result = BigInteger.ModPow(value, exponent, modulus);
        return result.ToString("x").TrimStart('0').PadLeft(256, '0');
    }
}
