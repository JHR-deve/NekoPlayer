using System.Text.Json;
using NekoPlayer.Sources.Kugou.Crypto;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>
/// 酷狗明文音频流取址（gateway.kugou.com/v5/url）。
/// 仅返回普通明文音频流（MP3/FLAC/M4A），严格拒绝任何加密 DRM 格式，按可用音质优雅降级。
/// </summary>
public sealed class PlaybackApi(KugouClient client)
{
    private static readonly HashSet<string> BlockedEncryptedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "kgm", "kgg", "vpr", "kgma",
    };

    /// <summary>
    /// 按偏好音质依次降级取址（flac -> 320 -> 128），返回三态可用性结果。
    /// </summary>
    public async Task<KugouSongUrl> ResolveBestUrlAsync(
        string? hash128,
        string? hash320,
        string? hashFlac,
        string? mixSongId,
        string preferredQuality = "320",
        CancellationToken token = default)
    {
        var candidates = BuildQualityPlan(hash128, hash320, hashFlac, preferredQuality);
        if (candidates.Count == 0)
            return Unavailable("", preferredQuality);

        KugouSongUrl? bestTrial = null;
        foreach (var (quality, hash) in candidates)
        {
            var result = await TryGetSingleUrlAsync(hash, quality, mixSongId, token).ConfigureAwait(false);
            if (result.Availability == KugouAvailability.Playable && !string.IsNullOrWhiteSpace(result.Url))
                return result;
            if (result.Availability == KugouAvailability.Trial && bestTrial is null)
                bestTrial = result;
        }

        return bestTrial ?? Unavailable(candidates[^1].Hash, candidates[^1].Quality);
    }

    public async Task<KugouSongUrl> TryGetSingleUrlAsync(
        string hash,
        string quality,
        string? mixSongId,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(hash))
            return Unavailable("", quality);

        await client.EnsureDfidAsync(token).ConfigureAwait(false);
        var snap = client.Session.Snapshot();
        string lowerHash = hash.Trim().ToLowerInvariant();
        string key = KugouCrypto.BuildPlaybackKey(lowerHash, snap.Mid, snap.UserId);
        string vipType = snap.VipType > 0 ? snap.VipType.ToString() : (client.Session.IsLoggedIn ? "6" : "0");

        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["album_audio_id"] = string.IsNullOrWhiteSpace(mixSongId) ? "0" : mixSongId.Trim(),
            ["area_code"] = "1",
            ["behavior"] = "play",
            ["cmd"] = "26",
            ["hash"] = lowerHash,
            ["key"] = key,
            ["module"] = "",
            ["mtype"] = "0",
            ["pid"] = KugouCrypto.AndroidPid,
            ["pidversion"] = KugouCrypto.AndroidPidVersion,
            ["ptype"] = "0",
            ["quality"] = quality,
            ["version"] = KugouCrypto.AndroidClientVer,
            ["vipType"] = vipType,
            ["free_part"] = "1",
        };

        using var doc = await client.GetAndroidAsync(
            "v5/url",
            extra,
            router: "tracker.kugou.com",
            bucket: "url",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        var root = doc.RootElement;
        string? url = ExtractFirstUrl(root);
        string ext = (KugouJson.ReadString(root, "extName") ?? "mp3").TrimStart('.').ToLowerInvariant();

        // 合规红线：严禁任何加密容器流
        if (BlockedEncryptedExtensions.Contains(ext) || IsBlockedEncryptedUrl(url))
            return Unavailable(lowerHash, quality);

        int bitRateRaw = KugouJson.ReadInt(root, "bitRate");
        int bitRateKbps = bitRateRaw > 10000 ? bitRateRaw / 1000 : bitRateRaw;
        long size = KugouJson.ReadLong(root, "fileSize");
        int timeLengthSec = KugouJson.ReadInt(root, "timeLength");
        int privStatus = KugouJson.ReadInt(root, "priv_status", -1);

        long? trialStart = null;
        long? trialEnd = null;
        bool isTrialClip = false;
        if (root.TryGetProperty("hash_offset", out var offsetEl) && offsetEl.ValueKind == JsonValueKind.Object)
        {
            long s = KugouJson.ReadLong(offsetEl, "start_ms", -1);
            long e = KugouJson.ReadLong(offsetEl, "end_ms", -1);
            if (e > 0 && e > s)
            {
                trialStart = Math.Max(0, s);
                trialEnd = e;
                // 若返回的实际片段时长明显短于完整曲目（如 60 秒试听片段）且 priv_status == 0
                if (privStatus == 0 || (timeLengthSec > 0 && timeLengthSec <= 65 && (e - Math.Max(0, s)) <= 65000))
                    isTrialClip = true;
            }
        }

        if (string.IsNullOrWhiteSpace(url))
        {
            return new KugouSongUrl(
                lowerHash,
                null,
                quality,
                ext,
                bitRateKbps,
                size,
                TimeSpan.FromSeconds(Math.Max(0, timeLengthSec)),
                trialEnd.HasValue ? KugouAvailability.Trial : KugouAvailability.Unavailable,
                trialStart,
                trialEnd);
        }

        // 部分情况下即使返回 url，但处于试听限制（如 priv_status == 0 且带 hash_offset 或 fail_process）
        bool hasPayRestriction = privStatus == 0 && isTrialClip;
        var availability = hasPayRestriction ? KugouAvailability.Trial : KugouAvailability.Playable;

        return new KugouSongUrl(
            lowerHash,
            url,
            quality,
            ext,
            bitRateKbps,
            size,
            TimeSpan.FromSeconds(Math.Max(0, timeLengthSec)),
            availability,
            trialStart,
            trialEnd);
    }

    private static List<(string Quality, string Hash)> BuildQualityPlan(
        string? hash128, string? hash320, string? hashFlac, string preferredQuality)
    {
        var list = new List<(string Quality, string Hash)>();
        bool wantFlac = preferredQuality.Equals("flac", StringComparison.OrdinalIgnoreCase)
            || preferredQuality.Equals("lossless", StringComparison.OrdinalIgnoreCase);
        bool want320 = wantFlac
            || preferredQuality.Equals("320", StringComparison.OrdinalIgnoreCase)
            || preferredQuality.Equals("exhigh", StringComparison.OrdinalIgnoreCase)
            || preferredQuality.Equals("high", StringComparison.OrdinalIgnoreCase);

        if (wantFlac && !string.IsNullOrWhiteSpace(hashFlac))
            list.Add(("flac", hashFlac));
        if (want320 && !string.IsNullOrWhiteSpace(hash320))
            list.Add(("320", hash320));
        if (!string.IsNullOrWhiteSpace(hash128))
            list.Add(("128", hash128));
        // 若主 hash 缺失则兜底使用高码率 hash
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(hash320))
            list.Add(("320", hash320));
        if (list.Count == 0 && !string.IsNullOrWhiteSpace(hashFlac))
            list.Add(("flac", hashFlac));
        return list;
    }

    private static string? ExtractFirstUrl(JsonElement root)
    {
        if (root.TryGetProperty("url", out var urlEl))
        {
            if (urlEl.ValueKind == JsonValueKind.String)
                return urlEl.GetString();
            if (urlEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in urlEl.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        string? s = item.GetString();
                        if (!string.IsNullOrWhiteSpace(s)) return s;
                    }
                }
            }
        }
        return null;
    }

    private static bool IsBlockedEncryptedUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        return url.Contains(".kgm", StringComparison.OrdinalIgnoreCase)
            || url.Contains(".kgg", StringComparison.OrdinalIgnoreCase)
            || url.Contains(".vpr", StringComparison.OrdinalIgnoreCase);
    }

    private static KugouSongUrl Unavailable(string hash, string quality)
        => new(hash, null, quality, "", 0, 0, TimeSpan.Zero, KugouAvailability.Unavailable, null, null);
}
