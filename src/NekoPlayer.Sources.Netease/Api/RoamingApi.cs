using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

/// <summary>漫游模式。场景模式需要额外的 subMode。</summary>
public enum RoamingMode
{
    Default,
    /// <summary>熟悉模式。</summary>
    Familiar,
    /// <summary>探索模式。</summary>
    Explore,
}

public sealed record RoamingTrack(string SongId, string Title, string Artists, string? Album, long DurationMs, string? Reason);

/// <summary>
/// 私人漫游。复用 FM 端点并带模式参数，需要登录态；
/// 无游标，重复调用即取下一批。响应不含播放地址，需另调取址接口。
/// </summary>
public sealed class RoamingApi(NeteaseClient client)
{
    public async Task<IReadOnlyList<RoamingTrack>> GetBatchAsync(RoamingMode mode = RoamingMode.Default,
        int limit = 3, CancellationToken token = default)
    {
        var payload = new JsonObject
        {
            ["mode"] = mode switch
            {
                RoamingMode.Familiar => "FAMILIAR",
                RoamingMode.Explore => "EXPLORE",
                _ => "DEFAULT",
            },
            ["subMode"] = "",
            ["limit"] = limit,
        };
        using var doc = await client.EapiAsync("/api/v1/radio/get", payload, "default", token).ConfigureAwait(false);
        var list = new List<RoamingTrack>();
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return list;
        foreach (var item in data.EnumerateArray())
        {
            string id = item.TryGetProperty("id", out var i) ? i.ToString() : "";
            if (id.Length == 0) continue;
            string artists = "";
            if (item.TryGetProperty("artists", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var a in arr.EnumerateArray())
                    if (a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String)
                        artists += (artists.Length > 0 ? " / " : "") + an.GetString();
            string? album = item.TryGetProperty("album", out var al) && al.ValueKind == JsonValueKind.Object
                && al.TryGetProperty("name", out var aln) && aln.ValueKind == JsonValueKind.String
                ? aln.GetString() : null;
            string? reason = null;
            if (item.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String) reason = r.GetString();
            list.Add(new RoamingTrack(
                id,
                item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
                artists,
                album,
                item.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetInt64() : 0,
                reason));
        }
        return list;
    }
}
