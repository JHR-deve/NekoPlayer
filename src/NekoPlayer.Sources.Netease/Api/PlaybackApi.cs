using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

/// <summary>Reports one confirmed start or one measured completion. Delivery is never retried.</summary>
public static class PlaybackApi
{
    public static async Task<bool> ReportAsync(NeteaseClient client, string songId, long? playedSeconds,
        string credential, CancellationToken token = default)
    {
        if (!long.TryParse(songId, out long id) || id <= 0)
            throw new ArgumentOutOfRangeException(nameof(songId));
        if (playedSeconds is < 1)
            throw new ArgumentOutOfRangeException(nameof(playedSeconds));
        if (client.Session.GetCookie("MUSIC_U") != credential) return false;
        var data = new JsonObject
        {
            ["id"] = songId, ["type"] = "song", ["mainsite"] = "1",
            ["mainsiteWeb"] = "1", ["content"] = "id=0",
        };
        if (playedSeconds is { } seconds)
        {
            data["download"] = 0;
            data["end"] = "playend";
            data["sourceId"] = "0";
            data["time"] = seconds;
            data["wifi"] = 0;
            data["source"] = "list";
        }

        var logs = new JsonArray(new JsonObject
        {
            ["action"] = playedSeconds.HasValue ? "play" : "startplay",
            ["json"] = data,
        });
        using var response = await client.PlaybackLogAsync(new JsonObject { ["logs"] = logs.ToJsonString() }, credential, token)
            .ConfigureAwait(false);
        if (!response.RootElement.TryGetProperty("code", out var code) || !code.TryGetInt32(out int value) || value != 200)
            throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "播放日志未确认接收");
        return true;
    }
}
