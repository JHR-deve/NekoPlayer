using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

/// <summary>歌曲详情、歌单曲目与在线搜索。返回的曲目统一投影为 NeteaseTrack。</summary>
public sealed class CatalogApi(NeteaseClient client)
{
    /// <summary>批量取歌曲详情。上游单次上限约 1000，调用方自行分批。</summary>
    public async Task<IReadOnlyList<NeteaseTrack>> GetTracksAsync(IReadOnlyList<string> songIds,
        CancellationToken token = default)
    {
        var result = new List<NeteaseTrack>();
        if (songIds.Count == 0) return result;
        var items = new JsonArray();
        foreach (string id in songIds) items.Add((JsonNode)new JsonObject { ["id"] = JsonValue.Create(id) });
        var payload = new JsonObject { ["c"] = items.ToJsonString(), ["ids"] = "[" + string.Join(",", songIds) + "]" };
        using var doc = await client.WeapiAsync("v3/song/detail", payload, "catalog", token).ConfigureAwait(false);
        if (!doc.RootElement.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
            throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "响应缺少曲目详情");
        foreach (var song in songs.EnumerateArray()) result.Add(Project(song));
        return result;
    }

    /// <summary>
    /// 歌单全部曲目 Id。未登录时 playlist/detail 的 tracks 只给约 10 首，
    /// 但 trackIds 始终完整，因此统一走 trackIds + 详情补全。
    /// </summary>
    public async Task<IReadOnlyList<string>> GetPlaylistTrackIdsAsync(string playlistId,
        CancellationToken token = default)
    {
        var payload = new JsonObject { ["id"] = playlistId, ["n"] = 100000, ["s"] = 0 };
        using var doc = await client.WeapiAsync("v6/playlist/detail", payload, "catalog", token).ConfigureAwait(false);
        var ids = new List<string>();
        if (!doc.RootElement.TryGetProperty("playlist", out var playlist) || playlist.ValueKind != JsonValueKind.Object
            || !playlist.TryGetProperty("trackIds", out var arr) || arr.ValueKind != JsonValueKind.Array)
            throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "响应缺少歌单曲目列表");
        foreach (var item in arr.EnumerateArray())
            if (item.TryGetProperty("id", out var id)) ids.Add(id.ToString());
        return ids;
    }

    public Task AddSongToPlaylistAsync(long playlistId, long songId, CancellationToken token = default)
        => ChangePlaylistTrackAsync(playlistId, songId, add: true, token);

    public Task RemoveSongFromPlaylistAsync(long playlistId, long songId, CancellationToken token = default)
        => ChangePlaylistTrackAsync(playlistId, songId, add: false, token);

    private async Task ChangePlaylistTrackAsync(long playlistId, long songId, bool add, CancellationToken token)
    {
        var payload = new JsonObject
        {
            ["op"] = add ? "add" : "del",
            ["pid"] = playlistId,
            ["trackIds"] = new JsonArray(JsonValue.Create(songId)).ToJsonString(),
            ["imme"] = "true",
        };
        using var doc = await client.WeapiAsync("playlist/manipulate/tracks", payload, "playlist-write", token).ConfigureAwait(false);
        var response = doc.RootElement;
        if (response.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("code", out _))
            response = body;
        int status = response.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number
            && code.TryGetInt32(out int value) ? value : 0;
        if (status != 200)
            throw new NeteaseApiException(NeteaseErrorKind.Business, status, "网易云未确认歌单修改");
    }

    /// <summary>在线搜索单曲。type=1 单曲；结果不入库，由上层决定是否导入。</summary>
    public async Task<IReadOnlyList<NeteaseTrack>> SearchSongsAsync(string keyword, int limit = 30, int offset = 0,
        CancellationToken token = default)
    {
        var payload = new JsonObject
        {
            ["s"] = keyword,
            ["type"] = 1,
            ["limit"] = limit,
            ["offset"] = offset,
            ["total"] = true,
        };
        using var doc = await client.EapiAsync("/api/cloudsearch/pc", payload, "search", token).ConfigureAwait(false);
        var result = new List<NeteaseTrack>();
        if (!doc.RootElement.TryGetProperty("result", out var resultNode)) return result;
        if (!resultNode.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array) return result;
        foreach (var song in songs.EnumerateArray()) result.Add(Project(song));
        return result;
    }

    /// <summary>兼容两种命名：搜索结果的专辑在 al，详情的专辑在 album。</summary>
    internal static NeteaseTrack Project(JsonElement song)
    {
        string artists = "";
        foreach (string key in (string[])["ar", "artists"])
        {
            if (!song.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
            foreach (var a in arr.EnumerateArray())
                if (a.TryGetProperty("name", out var an) && an.ValueKind == JsonValueKind.String)
                    artists += (artists.Length > 0 ? " / " : "") + an.GetString();
            if (artists.Length > 0) break;
        }
        string album = "", albumId = "", cover = "";
        foreach (string key in (string[])["al", "album"])
        {
            if (!song.TryGetProperty(key, out var al) || al.ValueKind != JsonValueKind.Object) continue;
            if (al.TryGetProperty("name", out var aln) && aln.ValueKind == JsonValueKind.String) album = aln.GetString() ?? "";
            if (al.TryGetProperty("id", out var ali)) albumId = ali.ToString();
            if (al.TryGetProperty("picUrl", out var pic) && pic.ValueKind == JsonValueKind.String) cover = pic.GetString() ?? "";
            if (album.Length > 0) break;
        }
        int fee = song.TryGetProperty("fee", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32() : 0;
        // privilege.st < 0 或 noCopyrightRcmd 非空表示无版权；仅用于置灰标注。
        bool noCopyright = song.TryGetProperty("noCopyrightRcmd", out var nc) && nc.ValueKind == JsonValueKind.Object;
        if (song.TryGetProperty("privilege", out var priv) && priv.ValueKind == JsonValueKind.Object
            && priv.TryGetProperty("st", out var st) && st.ValueKind == JsonValueKind.Number && st.GetInt32() < 0)
            noCopyright = true;
        // 音质档位：hr 最高，其次 sq(无损)、h、m、l。取最高可用档的 sr/br 作为展示元数据。
        int sampleRate = 0, bitRate = 0, bitDepth = 0;
        string container = "";
        foreach (string tier in (string[])["hr", "sq", "h", "m", "l"])
        {
            if (!song.TryGetProperty(tier, out var q) || q.ValueKind != JsonValueKind.Object) continue;
            if (q.TryGetProperty("sr", out var sr) && sr.ValueKind == JsonValueKind.Number) sampleRate = sr.GetInt32();
            if (q.TryGetProperty("br", out var br) && br.ValueKind == JsonValueKind.Number) bitRate = br.GetInt32();
            if (tier is "hr" or "sq") { container = "flac"; bitDepth = tier == "hr" ? 24 : 16; }
            else container = "mp3";
            break;
        }
        return new NeteaseTrack
        {
            Id = song.TryGetProperty("id", out var id) ? id.ToString() : "",
            Title = song.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "",
            Artists = artists,
            Album = album,
            AlbumId = albumId,
            DurationMs = song.TryGetProperty("dt", out var dt) && dt.ValueKind == JsonValueKind.Number ? dt.GetInt64()
                : song.TryGetProperty("duration", out var du) && du.ValueKind == JsonValueKind.Number ? du.GetInt64() : 0,
            CoverUrl = cover.Length > 0 ? cover : null,
            Fee = fee,
            NoCopyright = noCopyright,
            SampleRate = sampleRate,
            BitRate = bitRate,
            BitDepth = bitDepth,
            Container = container,
        };
    }
}
