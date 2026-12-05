using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>酷狗首页发现接口：每日推荐、风格随心听、榜单横幅与热门歌单。</summary>
public sealed class DiscoveryApi(KugouClient client)
{
    public async Task<IReadOnlyList<KugouTrack>> GetDailyRecommendAsync(CancellationToken token = default)
    {
        if (!client.Session.IsLoggedIn)
            return await GetRankTracksAsync(8888, 20, token).ConfigureAwait(false);

        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["platform"] = "android",
        };
        using var doc = await client.GetAndroidAsync(
            "everydayrec.service/everyday_song_recommend",
            extra,
            bucket: "default",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        var result = ParseEverydaySongList(doc.RootElement);
        if (result.Count > 0) return result;
        return await GetRankTracksAsync(8888, 20, token).ConfigureAwait(false);
    }

    /// <summary>随心听/风格电台曲目（对应首页私人漫游入口）。</summary>
    public async Task<IReadOnlyList<KugouTrack>> GetStyleRadioTracksAsync(CancellationToken token = default)
    {
        var snap = client.Session.Snapshot();
        long.TryParse(snap.UserId, out long uid);
        string body = new JsonObject
        {
            ["tagids"] = "",
            ["userid"] = uid,
        }.ToJsonString();
        using var doc = await client.PostAndroidAsync(
            "everydayrec.service/everyday_style_recommend",
            body,
            bucket: "default",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        var result = ParseEverydaySongList(doc.RootElement);
        if (result.Count > 0) return result;
        return await GetRankTracksAsync(6666, 20, token).ConfigureAwait(false);
    }

    /// <summary>首页轮播横幅（源自酷狗精选官方榜单 Banner，点击可进入对应榜单/播放）。</summary>
    public async Task<IReadOnlyList<KugouBanner>> GetBannersAsync(CancellationToken token = default)
    {
        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "9108",
            ["plat"] = "0",
            ["showtype"] = "2",
            ["parentid"] = "0",
            ["apiver"] = "6",
            ["area_code"] = "1",
            ["withsong"] = "0",
        };
        using var doc = await client.GetAndroidAsync(
            "api/v3/rank/list",
            extra,
            router: "mobilecdnbj.kugou.com",
            bucket: "default",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        var banners = new List<KugouBanner>();
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("info", out var info)
            || info.ValueKind != JsonValueKind.Array)
        {
            return banners;
        }

        foreach (var item in info.EnumerateArray())
        {
            int rankId = KugouJson.ReadInt(item, "rankid");
            string name = KugouJson.ReadString(item, "rankname")?.Trim() ?? "";
            string? bannerUrl = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "bannerurl"));
            if (string.IsNullOrWhiteSpace(bannerUrl))
                bannerUrl = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "banner7url"));
            if (rankId <= 0 || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(bannerUrl))
                continue;

            string? intro = KugouJson.ReadString(item, "update_frequency");
            banners.Add(new KugouBanner(name, bannerUrl, intro, rankId));
            if (banners.Count >= 6) break;
        }
        return banners;
    }

    public async Task<IReadOnlyList<KugouTrack>> GetRankTracksAsync(int rankId = 8888, int pageSize = 20, CancellationToken token = default)
    {
        var extra = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["version"] = "9108",
            ["ranktype"] = "1",
            ["plat"] = "0",
            ["pagesize"] = Math.Clamp(pageSize, 1, 50).ToString(),
            ["area_code"] = "1",
            ["page"] = "1",
            ["rankid"] = rankId.ToString(),
        };
        using var doc = await client.GetAndroidAsync(
            "api/v3/rank/song",
            extra,
            router: "mobilecdnbj.kugou.com",
            bucket: "catalog",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        var result = new List<KugouTrack>();
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("info", out var info)
            || info.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in info.EnumerateArray())
        {
            string hash128 = KugouJson.ReadString(item, "hash") ?? "";
            string? hash320 = KugouJson.ReadString(item, "320hash");
            string? hashFlac = KugouJson.ReadString(item, "sqhash");
            if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320))
                continue;
            string filename = KugouJson.ReadString(item, "filename") ?? "";
            var (title, artist) = KugouJson.SplitArtistAndTitle(filename, null);
            string mixSongId = KugouJson.ReadString(item, "album_audio_id") ?? "0";
            int durationSec = KugouJson.ReadInt(item, "duration");
            int privilege = KugouJson.ReadInt(item, "privilege");
            string? cover = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "trans_param"));
            if (item.TryGetProperty("album_sizable_cover", out var covEl) && covEl.ValueKind == JsonValueKind.String)
                cover = KugouJson.NormalizeImageUrl(covEl.GetString());
            else
                cover = null;

            result.Add(new KugouTrack(
                mixSongId,
                string.IsNullOrWhiteSpace(title) ? "未知曲目" : title,
                artist,
                KugouJson.ReadString(item, "remark") ?? "",
                TimeSpan.FromSeconds(Math.Max(0, durationSec)),
                hash128,
                string.IsNullOrWhiteSpace(hash320) ? null : hash320,
                string.IsNullOrWhiteSpace(hashFlac) ? null : hashFlac,
                cover,
                privilege));
        }
        return result;
    }

    public Task<IReadOnlyList<KugouPlaylist>> GetRecommendedPlaylistsAsync(int limit = 10, CancellationToken token = default)
        => new CatalogApi(client).SearchPlaylistsAsync("热门精选", page: 1, pageSize: limit, token: token);

    private static List<KugouTrack> ParseEverydaySongList(JsonElement root)
    {
        var result = new List<KugouTrack>();
        if (!root.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("song_list", out var list)
            || list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in list.EnumerateArray())
        {
            string hash128 = KugouJson.ReadString(item, "hash") ?? "";
            string? hash320 = KugouJson.ReadString(item, "hash_320");
            string? hashFlac = KugouJson.ReadString(item, "hash_flac");
            if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320) && string.IsNullOrWhiteSpace(hashFlac))
                continue;

            string title = KugouJson.ReadString(item, "songname")?.Trim() ?? "未知曲目";
            string artist = KugouJson.ReadString(item, "author_name")?.Trim() ?? "";
            string album = KugouJson.ReadString(item, "album_name")?.Trim() ?? "";
            string mixSongId = KugouJson.ReadString(item, "album_audio_id")
                ?? KugouJson.ReadString(item, "mixsongid")
                ?? "0";
            int durationSec = KugouJson.ReadInt(item, "time_length");
            int privilege = KugouJson.ReadInt(item, "privilege");
            string? cover = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "sizable_cover"));

            result.Add(new KugouTrack(
                mixSongId,
                title,
                artist,
                album,
                TimeSpan.FromSeconds(Math.Max(0, durationSec)),
                hash128,
                string.IsNullOrWhiteSpace(hash320) ? null : hash320,
                string.IsNullOrWhiteSpace(hashFlac) ? null : hashFlac,
                cover,
                privilege));
        }
        return result;
    }
}
