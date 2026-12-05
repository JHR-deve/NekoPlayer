using System.Text.Json;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>酷狗曲目搜索、歌单搜索与歌单详情分页接口。</summary>
public sealed class CatalogApi(KugouClient client)
{
    public async Task<IReadOnlyList<KugouTrack>> SearchSongsAsync(
        string keyword, int page = 1, int pageSize = 30, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return [];

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["callback"] = "",
            ["keyword"] = keyword.Trim(),
            ["page"] = Math.Max(1, page).ToString(),
            ["pagesize"] = Math.Clamp(pageSize, 1, 50).ToString(),
            ["bitrate"] = "0",
            ["isfuzzy"] = "0",
            ["inputtype"] = "0",
            ["platform"] = "WebFilter",
            ["userid"] = "0",
            ["clientver"] = "2000",
            ["iscorrection"] = "1",
            ["privilege_filter"] = "0",
            ["token"] = "",
            ["srcappid"] = "2919",
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
        };

        using var doc = await client.GetWebSignedAsync(
            "https://complexsearch.kugou.com/v2/search/song",
            parameters,
            bucket: "search",
            tolerateBusinessCode: false,
            token: token).ConfigureAwait(false);

        var result = new List<KugouTrack>();
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("lists", out var lists)
            || lists.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in lists.EnumerateArray())
        {
            var track = ParseSearchTrack(item);
            if (track is not null)
                result.Add(track);
        }
        return result;
    }

    public async Task<IReadOnlyList<KugouPlaylist>> SearchPlaylistsAsync(
        string keyword, int page = 1, int pageSize = 20, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(keyword)) return [];

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["callback"] = "",
            ["keyword"] = keyword.Trim(),
            ["page"] = Math.Max(1, page).ToString(),
            ["pagesize"] = Math.Clamp(pageSize, 1, 30).ToString(),
            ["platform"] = "WebFilter",
            ["userid"] = "0",
            ["clientver"] = "2000",
            ["iscorrection"] = "1",
            ["privilege_filter"] = "0",
            ["token"] = "",
            ["srcappid"] = "2919",
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(),
        };

        using var doc = await client.GetWebSignedAsync(
            "https://complexsearch.kugou.com/v1/search/special",
            parameters,
            bucket: "search",
            tolerateBusinessCode: false,
            token: token).ConfigureAwait(false);

        var result = new List<KugouPlaylist>();
        if (!doc.RootElement.TryGetProperty("data", out var data)
            || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("lists", out var lists)
            || lists.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in lists.EnumerateArray())
        {
            string? gid = KugouJson.ReadString(item, "gid");
            string name = KugouJson.StripHtmlEm(KugouJson.ReadString(item, "specialname") ?? "").Trim();
            if (string.IsNullOrWhiteSpace(gid) || string.IsNullOrWhiteSpace(name))
                continue;
            string listId = KugouJson.ReadString(item, "specialid") ?? "";
            int count = KugouJson.ReadInt(item, "song_count");
            string? img = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "img"));
            if (!string.IsNullOrWhiteSpace(img))
                img = img.Replace("/150/", "/400/", StringComparison.OrdinalIgnoreCase);
            string? creator = KugouJson.ReadString(item, "nickname");
            result.Add(new KugouPlaylist(gid, listId, name, count, img, creator, false, false));
        }
        return result;
    }

    public Task<IReadOnlyList<KugouTrack>> GetAllPlaylistTracksAsync(
        KugouPlaylist playlist, CancellationToken token = default)
        => ReadPlaylistTracksAsync(playlist.GlobalCollectionId, int.MaxValue, token);

    public Task<IReadOnlyList<KugouTrack>> GetPlaylistTracksAsync(
        string globalCollectionId, int maxTracks = 500, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(globalCollectionId)) return Task.FromResult<IReadOnlyList<KugouTrack>>([]);
        return ReadPlaylistTracksAsync(globalCollectionId, maxTracks, token);
    }

    private async Task<IReadOnlyList<KugouTrack>> ReadPlaylistTracksAsync(
        string globalCollectionId, int maxTracks, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(globalCollectionId)) throw new ArgumentException("歌单标识不能为空", nameof(globalCollectionId));
        var seenPages = new HashSet<string>(StringComparer.Ordinal);

        var result = new List<KugouTrack>();
        const int pageSize = 100;
        const int maxPages = 500;
        int beginIdx = 0;

        for (int page = 0; page < maxPages && result.Count < maxTracks; page++)
        {
            var extra = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["area_code"] = "1",
                ["begin_idx"] = beginIdx.ToString(),
                ["plat"] = "1",
                ["type"] = "1",
                ["mode"] = "1",
                ["personal_switch"] = "1",
                ["extend_fields"] = "abtags,hot,copyright",
                ["pagesize"] = pageSize.ToString(),
                ["global_collection_id"] = globalCollectionId,
            };

            using var doc = await client.GetAndroidAsync(
                "v2/get_other_list_file_nofilt",
                extra,
                router: "pubsongs.kugou.com",
                bucket: "catalog",
                tolerateBusinessCode: false,
                token: token).ConfigureAwait(false);

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("酷狗曲目分页响应缺少 data 对象");
            }

            if (!data.TryGetProperty("songs", out var songs) || songs.ValueKind == JsonValueKind.Null)
                break;

            if (songs.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("酷狗曲目分页响应缺少 data.songs 数组");

            int batch = songs.GetArrayLength();
            if (batch == 0)
                break;

            var pageKeys = new List<string>(batch);
            foreach (var item in songs.EnumerateArray())
            {
                var track = ParsePlaylistTrack(item);
                pageKeys.Add(ReadTrackPaginationKey(item, track));
                if (track is not null)
                    result.Add(track);
                if (result.Count >= maxTracks) break;
            }

            string pageSignature = string.Join('\n', pageKeys);
            if (!seenPages.Add(pageSignature))
                throw new InvalidDataException("酷狗曲目分页未前进");

            beginIdx = checked(beginIdx + batch);
            if (batch < pageSize)
                break;
        }

        return result;
    }

    private static string ReadTrackPaginationKey(JsonElement item, KugouTrack? track)
    {
        string? fileId = KugouJson.ReadString(item, "fileid");
        if (!string.IsNullOrWhiteSpace(fileId) && fileId != "0")
            return "f:" + fileId;
        if (track is not null && !string.IsNullOrWhiteSpace(track.Id) && track.Id != "0")
            return "t:" + track.Id;
        string? mixSongId = KugouJson.ReadString(item, "mixsongid");
        if (!string.IsNullOrWhiteSpace(mixSongId) && mixSongId != "0")
            return "m:" + mixSongId;
        string? audioId = KugouJson.ReadString(item, "audio_id") ?? KugouJson.ReadString(item, "album_audio_id");
        if (!string.IsNullOrWhiteSpace(audioId) && audioId != "0")
            return "a:" + audioId;
        string? hash = KugouJson.ReadString(item, "hash");
        if (!string.IsNullOrWhiteSpace(hash))
            return "h:" + hash;
        return "r:" + item.GetRawText();
    }

    internal static KugouTrack? ParseSearchTrack(JsonElement item)
    {
        string hash128 = KugouJson.ReadString(item, "FileHash") ?? "";
        string? hash320 = KugouJson.ReadString(item, "HQFileHash");
        string? hashFlac = KugouJson.ReadString(item, "SQFileHash");
        if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320) && string.IsNullOrWhiteSpace(hashFlac))
            return null;

        string mixSongId = KugouJson.ReadString(item, "MixSongID")
            ?? KugouJson.ReadString(item, "Scid")
            ?? "0";
        string songName = KugouJson.StripHtmlEm(KugouJson.ReadString(item, "SongName") ?? "").Trim();
        string singerName = KugouJson.StripHtmlEm(KugouJson.ReadString(item, "SingerName") ?? "").Trim();
        string albumName = KugouJson.StripHtmlEm(KugouJson.ReadString(item, "AlbumName") ?? "").Trim();
        int durationSec = KugouJson.ReadInt(item, "Duration");
        int privilege = KugouJson.ReadInt(item, "Privilege");
        string? cover = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "Image"));

        return new KugouTrack(
            mixSongId,
            string.IsNullOrWhiteSpace(songName) ? "未知曲目" : songName,
            singerName,
            albumName,
            TimeSpan.FromSeconds(Math.Max(0, durationSec)),
            hash128,
            string.IsNullOrWhiteSpace(hash320) ? null : hash320,
            string.IsNullOrWhiteSpace(hashFlac) ? null : hashFlac,
            cover,
            privilege);
    }

    internal static KugouTrack? ParsePlaylistTrack(JsonElement item)
    {
        string hash128 = KugouJson.ReadString(item, "hash") ?? "";
        string? hash320 = null;
        string? hashFlac = null;
        string? fallbackHash = null;

        if (item.TryGetProperty("relate_goods", out var goods) && goods.ValueKind == JsonValueKind.Array)
        {
            foreach (var g in goods.EnumerateArray())
            {
                string? gHash = KugouJson.ReadString(g, "hash");
                if (string.IsNullOrWhiteSpace(gHash)) continue;
                int level = KugouJson.ReadInt(g, "level");
                int br = KugouJson.ReadInt(g, "bitrate");
                if (level == 2 || br == 128)
                {
                    if (string.IsNullOrWhiteSpace(hash128)) hash128 = gHash;
                }
                else if (level == 4 || br == 320)
                {
                    hash320 ??= gHash;
                }
                else if (level == 5 || (br > 320 && level != 6))
                {
                    hashFlac ??= gHash;
                }
                else if (level != 6)
                {
                    fallbackHash ??= gHash;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320) && string.IsNullOrWhiteSpace(hashFlac))
        {
            if (!string.IsNullOrWhiteSpace(fallbackHash))
                hash128 = fallbackHash;
            else
                return null;
        }

        string mixSongId = KugouJson.ReadString(item, "mixsongid") ?? "0";
        string rawName = KugouJson.ReadString(item, "name") ?? "";

        string? artistFromInfo = null;
        if (item.TryGetProperty("singerinfo", out var singers) && singers.ValueKind == JsonValueKind.Array)
        {
            var names = new List<string>();
            foreach (var s in singers.EnumerateArray())
            {
                string? n = KugouJson.ReadString(s, "name");
                if (!string.IsNullOrWhiteSpace(n)) names.Add(n.Trim());
            }
            if (names.Count > 0) artistFromInfo = string.Join(" / ", names);
        }

        var (title, artist) = KugouJson.SplitArtistAndTitle(rawName, artistFromInfo);

        string album = "";
        if (item.TryGetProperty("albuminfo", out var albumInfo) && albumInfo.ValueKind == JsonValueKind.Object)
            album = KugouJson.ReadString(albumInfo, "name")?.Trim() ?? "";

        long timeMs = KugouJson.ReadLong(item, "timelen");
        int privilege = KugouJson.ReadInt(item, "privilege");
        string? cover = KugouJson.NormalizeImageUrl(KugouJson.ReadString(item, "cover"));

        return new KugouTrack(
            mixSongId,
            string.IsNullOrWhiteSpace(title) ? "未知曲目" : title,
            artist,
            album,
            TimeSpan.FromMilliseconds(Math.Max(0, timeMs)),
            hash128,
            hash320,
            hashFlac,
            cover,
            privilege);
    }
}
