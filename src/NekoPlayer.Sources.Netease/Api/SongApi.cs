using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

/// <summary>曲目详情与播放地址。</summary>
public sealed class SongApi(NeteaseClient client)
{
    /// <summary>音质档位。服务端不支持或账号无权限时会降级，需比对返回值。</summary>
    public static readonly string[] QualityLevels =
        ["standard", "higher", "exhigh", "lossless", "hires", "jyeffect", "dolby", "jymaster"];

    public async Task<IReadOnlyList<NeteaseSongUrl>> GetUrlsAsync(IEnumerable<string> songIds,
        string level = "exhigh", CancellationToken token = default)
    {
        string ids = "[" + string.Join(",", songIds) + "]";
        var payload = new JsonObject { ["ids"] = ids, ["level"] = level, ["encodeType"] = "flac" };
        using var doc = await client.EapiAsync("/api/song/enhance/player/url/v1", payload, "url", token)
            .ConfigureAwait(false);
        var result = new List<NeteaseSongUrl>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return result;
        foreach (var item in data.EnumerateArray()) result.Add(Parse(item));
        return result;
    }

    private static NeteaseSongUrl Parse(JsonElement item)
    {
        string id = item.TryGetProperty("id", out var idv) ? idv.ToString() : "";
        int code = item.TryGetProperty("code", out var cv) && cv.ValueKind == JsonValueKind.Number ? cv.GetInt32() : 0;
        string? url = item.TryGetProperty("url", out var uv) && uv.ValueKind == JsonValueKind.String
            ? uv.GetString() : null;
        int trialSeconds = 0;
        bool isTrial = item.TryGetProperty("freeTrialInfo", out var trial) && trial.ValueKind == JsonValueKind.Object;
        if (isTrial)
        {
            int start = trial.TryGetProperty("start", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
            int end = trial.TryGetProperty("end", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt32() : 0;
            trialSeconds = Math.Max(0, end - start);
        }
        var availability = string.IsNullOrEmpty(url) || code != 200
            ? NeteaseAvailability.Unavailable
            : isTrial ? NeteaseAvailability.Trial : NeteaseAvailability.Playable;
        return new NeteaseSongUrl
        {
            SongId = id,
            Availability = availability,
            Url = url,
            Level = item.TryGetProperty("level", out var lv) && lv.ValueKind == JsonValueKind.String ? lv.GetString() : null,
            Bitrate = ReadLong(item, "br"),
            SizeBytes = ReadLong(item, "size"),
            ExpiresSeconds = (int)ReadLong(item, "expi"),
            Container = item.TryGetProperty("type", out var tv) && tv.ValueKind == JsonValueKind.String ? tv.GetString() : null,
            TrialSeconds = trialSeconds,
            Code = code,
        };
    }

    private static long ReadLong(JsonElement item, string name) =>
        item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
}
