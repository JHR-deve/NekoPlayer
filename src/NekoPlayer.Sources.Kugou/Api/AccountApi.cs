using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>酷狗账号 VIP 状态与个人云歌单接口。</summary>
public sealed class AccountApi(KugouClient client)
{
    public async Task<KugouProfile> GetProfileAndVipAsync(CancellationToken token = default)
    {
        var snap = client.Session.Snapshot();
        bool isVip = snap.IsVip;
        int vipType = snap.VipType;

        if (client.Session.IsLoggedIn)
        {
            var extra = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["busi_type"] = "concept",
                ["producttype"] = "0",
            };
            using var doc = await client.GetAndroidAsync(
                "v1/get_union_vip",
                extra,
                router: "kugouvip.kugou.com",
                bucket: "default",
                tolerateBusinessCode: true,
                token: token).ConfigureAwait(false);

            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                isVip = KugouJson.ReadInt(data, "is_vip") == 1;
                vipType = KugouJson.ReadInt(data, "vip_type");
                if (!isVip && data.TryGetProperty("busi_vip", out var busi) && busi.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in busi.EnumerateArray())
                    {
                        if (KugouJson.ReadInt(item, "is_vip") == 1)
                        {
                            isVip = true;
                            if (vipType == 0) vipType = KugouJson.ReadInt(item, "vip_type", 6);
                            break;
                        }
                    }
                }
                client.Session.IsVip = isVip;
                client.Session.VipType = vipType;
            }
        }

        return new KugouProfile(
            snap.UserId,
            string.IsNullOrWhiteSpace(snap.Nickname) ? $"酷狗用户 {snap.UserId}" : snap.Nickname!,
            snap.AvatarUrl,
            isVip,
            vipType);
    }

    /// <summary>分页拉取登录账号的全部自建与收藏歌单。</summary>
    public async Task<IReadOnlyList<KugouPlaylist>> GetUserPlaylistsAsync(CancellationToken token = default)
    {
        var snap = client.Session.Snapshot();
        if (!client.Session.IsLoggedIn || !long.TryParse(snap.UserId, out long uid))
            throw new KugouApiException(KugouErrorKind.NotLoggedIn, 20018, "酷狗账号未登录");

        var results = new List<KugouPlaylist>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seenPages = new HashSet<string>(StringComparer.Ordinal);
        const int pageSize = 50;
        const int maxPages = 100;

        for (int page = 1; page <= maxPages; page++)
        {
            string body = new JsonObject
            {
                ["userid"] = uid,
                ["token"] = snap.Token,
                ["total_ver"] = 979,
                ["type"] = 2,
                ["page"] = page,
                ["pagesize"] = pageSize,
            }.ToJsonString();

            using var doc = await client.PostAndroidAsync(
                "v7/get_all_list",
                body,
                router: "cloudlist.service.kugou.com",
                bucket: "catalog",
                tolerateBusinessCode: false,
                token: token).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("酷狗歌单分页响应缺少 data 对象");
            }

            if (!data.TryGetProperty("info", out var info) || info.ValueKind == JsonValueKind.Null)
                break;

            if (info.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("酷狗歌单分页响应缺少 data.info 数组");

            int batch = info.GetArrayLength();
            if (batch == 0)
                break;

            var pageKeys = new List<string>(batch);
            foreach (var item in info.EnumerateArray())
            {
                string? gcid = KugouJson.ReadString(item, "global_collection_id");
                string listId = KugouJson.ReadString(item, "listid") ?? "";
                string name = KugouJson.ReadString(item, "name")?.Trim() ?? "";
                pageKeys.Add(!string.IsNullOrWhiteSpace(gcid) ? gcid : (!string.IsNullOrWhiteSpace(listId) ? listId : name));

                // 跳过无云端标识或无名称的本地/系统占位列表
                if (string.IsNullOrWhiteSpace(gcid) || string.IsNullOrWhiteSpace(name))
                    continue;

                int isDef = KugouJson.ReadInt(item, "is_def");
                int count = KugouJson.ReadInt(item, "count");
                if (!seen.Add(gcid)) continue;
                if (isDef == 1 && count == 0 && name is "默认收藏" or "本地列表")
                    continue;

                string? pic = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "pic"));
                string? creator = KugouJson.ReadString(item, "list_create_username");
                long createUid = KugouJson.ReadLong(item, "list_create_userid");
                bool isOwned = createUid == 0 || createUid == uid;
                bool isFavorite = isDef == 2 || name is "我喜欢" or "我喜欢的音乐";

                results.Add(new KugouPlaylist(
                    gcid,
                    listId,
                    name,
                    count,
                    pic,
                    creator,
                    isFavorite,
                    isOwned));
            }

            if (batch < pageSize) break;
            if (!seenPages.Add(string.Join('\n', pageKeys)))
                break;
        }

        // “我喜欢”优先排在最前
        return results
            .OrderByDescending(static p => p.IsDefaultFavorite)
            .ThenByDescending(static p => p.IsOwned)
            .ToList();
    }
}
