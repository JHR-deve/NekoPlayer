using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

public sealed record DiscoveryPlaylist(NeteasePlaylist Playlist, long PlayCount);
public sealed record DiscoveryBanner(string ImageUrl, string Title, string TargetId, int TargetType);

/// <summary>Home discovery reads. Account-only endpoints are called explicitly by the host.</summary>
public sealed class DiscoveryApi(NeteaseClient client)
{
    public async Task<IReadOnlyList<DiscoveryBanner>> GetBannersAsync(CancellationToken token = default)
    {
        using var doc = await client.WeapiAsync("v2/banner/get", new JsonObject { ["clientType"] = "pc" }, "discovery", token).ConfigureAwait(false);
        List<DiscoveryBanner> result = [];
        foreach (var row in Rows(doc.RootElement, "banners"))
        {
            string image = Text(row, "imageUrl", "pic");
            string id = Text(row, "targetId");
            int kind = (int)Number(row, "targetType");
            // External promotions have no in-app media target; do not open arbitrary URLs.
            if (image.Length > 0 && id.Length > 0 && kind == 1)
                result.Add(new(image, Text(row, "typeTitle", "title"), id, kind));
        }
        return result.Take(6).ToArray();
    }

    public async Task<IReadOnlyList<DiscoveryPlaylist>> GetRecommendedAsync(bool personal, CancellationToken token = default, int limit = 12)
    {
        using var doc = await client.WeapiAsync(personal ? "v1/discovery/recommend/resource" : "personalized/playlist",
            new JsonObject { ["limit"] = limit, ["total"] = true, ["n"] = 1000 }, "discovery", token).ConfigureAwait(false);
        return Playlists(doc.RootElement, personal ? "recommend" : "result").Take(limit).ToArray();
    }

    public async Task<IReadOnlyList<string>> GetHotTagsAsync(CancellationToken token = default)
    {
        using var doc = await client.WeapiAsync("playlist/hottags", new(), "discovery", token).ConfigureAwait(false);
        return Rows(doc.RootElement, "tags").Select(row => Text(row, "name")).Where(name => name.Length > 0).Distinct().Take(10).ToArray();
    }

    public async Task<IReadOnlyList<DiscoveryPlaylist>> SearchPlaylistsAsync(string query, int offset, CancellationToken token = default)
    {
        using var doc = await client.EapiAsync("/api/cloudsearch/pc", new JsonObject
        { ["s"] = query, ["type"] = 1000, ["limit"] = 24, ["offset"] = offset, ["total"] = true }, "search", token).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("result", out var result) ? Playlists(result, "playlists") : [];
    }

    public async Task<IReadOnlyList<NeteaseTrack>> GetDailyTracksAsync(CancellationToken token = default)
    {
        using var doc = await client.WeapiAsync("v3/discovery/recommend/songs", new(), "discovery", token).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("data", out var data)
            ? Rows(data, "dailySongs").Select(CatalogApi.Project).ToArray() : [];
    }

    public async Task<NeteasePlaylist?> GetPlaylistAsync(string id, CancellationToken token = default)
    {
        using var doc = await client.WeapiAsync("v6/playlist/detail", new JsonObject { ["id"] = id, ["n"] = 0, ["s"] = 0 }, "catalog", token).ConfigureAwait(false);
        return doc.RootElement.TryGetProperty("playlist", out var row) ? ProjectPlaylist(row).Playlist : null;
    }

    public async Task<IReadOnlyList<NeteaseTrack>> GetLikedTracksAsync(string userId, CancellationToken token = default)
    {
        using var doc = await client.WeapiAsync("song/like/get", new JsonObject { ["uid"] = userId }, "discovery", token).ConfigureAwait(false);
        var ids = Rows(doc.RootElement, "ids").Select(id => id.ToString()).Take(200).ToArray();
        return await new CatalogApi(client).GetTracksAsync(ids, token).ConfigureAwait(false);
    }

    private static IReadOnlyList<DiscoveryPlaylist> Playlists(JsonElement root, string field) =>
        Rows(root, field).Select(ProjectPlaylist).Where(row => row.Playlist.Id > 0).ToArray();

    private static DiscoveryPlaylist ProjectPlaylist(JsonElement row)
    {
        long creator = row.TryGetProperty("creator", out var user) ? Number(user, "userId") : 0;
        return new(new(Number(row, "id"), Text(row, "name"), Text(row, "picUrl", "coverImgUrl"),
            (int)Number(row, "trackCount"), false, creator, Number(row, "trackUpdateTime")), Number(row, "playCount", "playcount"));
    }

    private static IEnumerable<JsonElement> Rows(JsonElement root, string field) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    private static string Text(JsonElement row, params string[] keys)
    {
        foreach (string key in keys)
            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                return value.ToString();
        return "";
    }
    private static long Number(JsonElement row, params string[] keys)
    {
        foreach (string key in keys)
            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number)) return number;
        return 0;
    }
}
