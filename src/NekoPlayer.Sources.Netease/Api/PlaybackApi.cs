using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

/// <summary>一次实际收听仅提交一次；超时可能已送达，不自动重试以免重复计数。</summary>
public static class PlaybackApi
{
    public static async Task<bool> ReportAsync(NeteaseClient client, string songId, long playedSeconds,
        string credential, CancellationToken token = default)
    {
        if (!long.TryParse(songId, out long id) || id <= 0 || playedSeconds < 1)
            throw new ArgumentOutOfRangeException(nameof(songId));
        foreach (string action in new[] { "startplay", "play" })
        {
            // 账号退出或重新登录后，旧会话不得写入新的凭证环境。
            if (client.Session.GetCookie("MUSIC_U") != credential) return false;
            var data = new JsonObject
            {
                ["id"] = songId, ["type"] = "song", ["mainsite"] = "1",
                ["mainsiteWeb"] = "1", ["content"] = "id=0",
            };
            if (action == "play")
            {
                data["download"] = 0;
                data["end"] = "playend";
                data["sourceId"] = "0";
                data["time"] = playedSeconds;
                data["wifi"] = 0;
                data["source"] = "list";
            }
            var logs = new JsonArray(new JsonObject { ["action"] = action, ["json"] = data });
            using var response = await client.PlaybackLogAsync(new JsonObject { ["logs"] = logs.ToJsonString() }, token)
                .ConfigureAwait(false);
            if (!response.RootElement.TryGetProperty("code", out var code) || !code.TryGetInt32(out int value) || value != 200)
                throw new NeteaseApiException(NeteaseErrorKind.Business, 0, "播放日志未确认接收");
        }
        return true;
    }
}
