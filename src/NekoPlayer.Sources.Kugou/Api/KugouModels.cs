using System.Text.Json;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>酷狗曲目播放可用性三态。</summary>
public enum KugouAvailability
{
    Playable,
    Trial,
    Unavailable,
}

public sealed record KugouProfile(
    string UserId,
    string Nickname,
    string? AvatarUrl,
    bool IsVip,
    int VipType);

public sealed record KugouPlaylist(
    string GlobalCollectionId,
    string ListId,
    string Name,
    int TrackCount,
    string? CoverUrl,
    string? CreatorName,
    bool IsDefaultFavorite,
    bool IsOwned);

public sealed record KugouTrack(
    string MixSongId,
    string Title,
    string Artist,
    string Album,
    TimeSpan Duration,
    string Hash128,
    string? Hash320,
    string? HashFlac,
    string? CoverUrl,
    int Privilege)
{
    /// <summary>优先返回无损/高品/标准中最合适的 hash。</summary>
    public string BestHash => !string.IsNullOrWhiteSpace(Hash128)
        ? Hash128
        : !string.IsNullOrWhiteSpace(Hash320) ? Hash320 : (HashFlac ?? string.Empty);

    public string Id => !string.IsNullOrWhiteSpace(MixSongId) && MixSongId != "0"
        ? MixSongId
        : BestHash.ToLowerInvariant();
}

public sealed record KugouSongUrl(
    string Hash,
    string? Url,
    string Quality,
    string Extension,
    int BitRateKbps,
    long SizeBytes,
    TimeSpan Duration,
    KugouAvailability Availability,
    long? TrialStartMs,
    long? TrialEndMs);

public sealed record KugouBanner(
    string Title,
    string ImageUrl,
    string? Subtitle,
    int RankId);

public sealed record KugouLyricsResult(
    string Lrc,
    string? Krc,
    string? Translation);

internal static class KugouJson
{
    public static string? NormalizeImageUrl(string? url, int size = 400)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        string clean = url.Trim().Replace("{size}", size.ToString(), StringComparison.OrdinalIgnoreCase);
        if (clean.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            clean = "https://" + clean[7..];
        return clean;
    }

    public static string? ReadString(JsonElement obj, string name)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el)) return null;
        return el.ValueKind switch
        {
            JsonValueKind.String => el.GetString(),
            JsonValueKind.Number => el.GetRawText(),
            _ => null,
        };
    }

    public static int ReadInt(JsonElement obj, string name, int fallback = 0)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int v)) return v;
        if (el.ValueKind == JsonValueKind.String && int.TryParse(el.GetString(), out int sv)) return sv;
        return fallback;
    }

    public static long ReadLong(JsonElement obj, string name, long fallback = 0)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(name, out var el)) return fallback;
        if (el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out long v)) return v;
        if (el.ValueKind == JsonValueKind.String && long.TryParse(el.GetString(), out long sv)) return sv;
        return fallback;
    }

    public static (string Title, string Artist) SplitArtistAndTitle(string rawName, string? knownArtist)
    {
        string cleaned = StripHtmlEm(rawName).Trim();
        string artist = StripHtmlEm(knownArtist ?? "").Trim();

        int sep = cleaned.IndexOf(" - ", StringComparison.Ordinal);
        if (sep > 0 && sep + 3 < cleaned.Length)
        {
            string left = cleaned[..sep].Trim();
            string right = cleaned[(sep + 3)..].Trim();
            if (string.IsNullOrWhiteSpace(artist))
                artist = left;
            return (right, artist);
        }
        return (cleaned, artist);
    }

    public static string StripHtmlEm(string text)
        => string.IsNullOrEmpty(text)
            ? string.Empty
            : text.Replace("<em>", "", StringComparison.OrdinalIgnoreCase)
                  .Replace("</em>", "", StringComparison.OrdinalIgnoreCase);
}
