using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NekoPlayer.Sources.Netease.Api;

public sealed record NeteaseWordLyrics(string Lyrics, string? Translation, string? Pronunciation);

/// <summary>Read-only word timing; absence of YRC is a normal result.</summary>
public sealed class LyricsApi(NeteaseClient client)
{
    public async Task<NeteaseWordLyrics?> GetWordLyricsAsync(string songId, CancellationToken token = default)
    {
        if (!long.TryParse(songId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            throw new ArgumentException("Invalid song id", nameof(songId));
        using var response = await client.EapiAsync("/api/song/lyric/v1", new JsonObject
        {
            ["id"] = id, ["cp"] = false, ["tv"] = 0, ["lv"] = 0, ["rv"] = 0,
            ["kv"] = 0, ["yv"] = 0, ["ytv"] = 0, ["yrv"] = 0,
        }, "lyrics", token).ConfigureAwait(false);
        JsonElement root = response.RootElement;
        string? original = Read(root, "yrc");
        if (string.IsNullOrWhiteSpace(original)) return null;
        return new(original, Read(root, "ytlrc") ?? Read(root, "tlyric"),
            Read(root, "yromalrc") ?? Read(root, "romalrc"));
    }

    private static string? Read(JsonElement root, string field)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(field, out var value) ||
            value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("lyric", out var lyric) ||
            lyric.ValueKind != JsonValueKind.String) return null;
        string? text = lyric.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
