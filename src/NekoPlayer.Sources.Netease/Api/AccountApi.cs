using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

public sealed record NeteaseProfile(string UserId, string Nickname, string? AvatarUrl, int VipType);

public sealed record NeteasePlaylist(long Id, string Name, string? CoverUrl, int TrackCount, bool IsPrivate, long CreatorUserId,
    long TracksUpdatedAt = 0);

/// <summary>账号信息与用户歌单。</summary>
public sealed class AccountApi(NeteaseClient client)
{
    /// <summary>登录态与账号信息。未登录时 profile 为空。</summary>
    public async Task<NeteaseProfile?> GetProfileAsync(CancellationToken token = default)
    {
        using var doc = await client.EapiAsync("/api/w/nuser/account/get", new JsonObject(), "default", token)
            .ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("profile", out var profile) || profile.ValueKind != JsonValueKind.Object)
            return null;
        string userId = profile.TryGetProperty("userId", out var u) ? u.ToString() : "";
        if (userId.Length == 0) return null;
        return new NeteaseProfile(
            userId,
            profile.TryGetProperty("nickname", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
            profile.TryGetProperty("avatarUrl", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null,
            profile.TryGetProperty("vipType", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0);
    }

    /// <summary>用户歌单。privacy=10 为私密歌单，需要本人登录态才可见。</summary>
    public async Task<IReadOnlyList<NeteasePlaylist>> GetUserPlaylistsAsync(string userId, int limit = 200,
        CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        List<NeteasePlaylist> list = [];
        HashSet<long> seen = [];
        int offset = 0;
        while (true)
        {
            var payload = new JsonObject { ["uid"] = userId, ["limit"] = limit, ["offset"] = offset };
            using var doc = await client.WeapiAsync("user/playlist", payload, "default", token).ConfigureAwait(false);
            if (!doc.RootElement.TryGetProperty("playlist", out var arr) || arr.ValueKind != JsonValueKind.Array)
                throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "响应缺少歌单列表");
            int previousCount = list.Count;
            foreach (var item in arr.EnumerateArray())
            {
                long id = item.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number ? i.GetInt64() : 0;
                if (id <= 0 || !seen.Add(id)) continue;
                list.Add(new NeteasePlaylist(
                    id,
                    item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
                    item.TryGetProperty("coverImgUrl", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null,
                    item.TryGetProperty("trackCount", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt32() : 0,
                    item.TryGetProperty("privacy", out var p) && p.ValueKind == JsonValueKind.Number && p.GetInt32() == 10,
                    GetCreatorId(item),
                    item.TryGetProperty("trackUpdateTime", out var update) && update.ValueKind == JsonValueKind.Number
                        && update.TryGetInt64(out long stamp) ? stamp : 0));
            }
            if (!doc.RootElement.TryGetProperty("more", out var more) || more.ValueKind != JsonValueKind.True) break;
            if (previousCount == list.Count)
                throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "网易云歌单分页未返回新记录");
            offset += arr.GetArrayLength();
        }
        return list;
    }

    private static long GetCreatorId(JsonElement playlist)
    {
        if (playlist.TryGetProperty("userId", out var user) && user.ValueKind == JsonValueKind.Number
            && user.TryGetInt64(out long id) && id > 0) return id;
        return playlist.TryGetProperty("creator", out var creator) && creator.ValueKind == JsonValueKind.Object
            && creator.TryGetProperty("userId", out user) && user.ValueKind == JsonValueKind.Number
            && user.TryGetInt64(out id) ? id : 0;
    }
}
