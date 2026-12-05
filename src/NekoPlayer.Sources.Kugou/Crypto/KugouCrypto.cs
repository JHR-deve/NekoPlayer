using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace NekoPlayer.Sources.Kugou.Crypto;

/// <summary>
/// 酷狗公开协议签名与 KRC 歌词文本解码（仅用于公开请求签名与歌词解压，不涉及任何音频 DRM 解密）。
/// </summary>
public static class KugouCrypto
{
    public const string AndroidAppId = "1005";
    public const string AndroidClientVer = "12569";
    public const string AndroidSalt = "OIlwieks28dk2k092lksi2UIkp";
    public const string AndroidUrlSecret = "57ae12eb6890223e355ccfcb74edf70d";
    public const string AndroidPid = "2";
    public const string AndroidPidVersion = "3001";

    public const string WebSalt = "NVPh5oo715z5DIWAeQlhMDsWXXQV4hwt";
    public const string RegisterSalt = "1014";

    private static readonly byte[] KrcKey =
    [
        64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105
    ];

    public static string GenerateGuid() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    /// <summary>由 guid 计算十进制无符号 mid（与官方客户端保持一致）。</summary>
    public static string ComputeMidFromGuid(string guid)
    {
        byte[] hash = MD5.HashData(Encoding.UTF8.GetBytes(guid));
        var value = new BigInteger(hash, isUnsigned: true, isBigEndian: true);
        return value.ToString();
    }

    public static string Md5HexLower(string input)
        => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(input)));

    public static string SignAndroid(IReadOnlyDictionary<string, string> parameters, string body = "")
        => SignWithSalt(parameters, AndroidSalt, body);

    public static string SignWeb(IReadOnlyDictionary<string, string> parameters, string body = "")
        => SignWithSalt(parameters, WebSalt, body);

    public static string SignRegister(IReadOnlyDictionary<string, string> parameters)
    {
        var values = parameters.Values
            .OrderBy(static v => v, StringComparer.Ordinal);
        var sb = new StringBuilder(RegisterSalt);
        foreach (string v in values)
            sb.Append(v);
        sb.Append(RegisterSalt);
        return Md5HexLower(sb.ToString());
    }

    public static string BuildPlaybackKey(string hash, string mid, string userId)
        => Md5HexLower($"{hash.ToLowerInvariant()}{AndroidUrlSecret}{AndroidAppId}{mid}{userId}");

    private static string SignWithSalt(IReadOnlyDictionary<string, string> parameters, string salt, string body)
    {
        var sb = new StringBuilder(salt);
        foreach (var pair in parameters.OrderBy(static kv => kv.Key, StringComparer.Ordinal))
            sb.Append(pair.Key).Append('=').Append(pair.Value);
        if (!string.IsNullOrEmpty(body))
            sb.Append(body);
        sb.Append(salt);
        return Md5HexLower(sb.ToString());
    }

    /// <summary>
    /// 解码酷狗歌词下载接口返回的 KRC（Base64 -> 4 字节头 "krc1" + XOR + Zlib -> UTF-8 KRC 文本）。
    /// </summary>
    public static string? DecodeKrcBase64(string base64Content)
    {
        if (string.IsNullOrWhiteSpace(base64Content)) return null;
        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(base64Content);
        }
        catch (FormatException)
        {
            return null;
        }

        // 检查 "krc1" 头
        if (raw.Length <= 4 || raw[0] != (byte)'k' || raw[1] != (byte)'r' || raw[2] != (byte)'c' || raw[3] != (byte)'1')
        {
            // 部分情况下可能是明文 LRC 的 Base64
            string plain = Encoding.UTF8.GetString(raw);
            return plain.Contains('[') ? plain : null;
        }

        byte[] payload = new byte[raw.Length - 4];
        for (int i = 0; i < payload.Length; i++)
            payload[i] = (byte)(raw[i + 4] ^ KrcKey[i & 15]);

        try
        {
            using var input = new MemoryStream(payload);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            zlib.CopyTo(output);
            string text = Encoding.UTF8.GetString(output.ToArray());
            return text.TrimStart('\uFEFF');
        }
        catch
        {
            return null;
        }
    }
}
