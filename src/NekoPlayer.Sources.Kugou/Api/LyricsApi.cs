using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NekoPlayer.Sources.Kugou.Crypto;

namespace NekoPlayer.Sources.Kugou.Api;

/// <summary>酷狗原生歌词检索与 KRC 解码接口（lyrics.kugou.com）。</summary>
public sealed partial class LyricsApi(KugouClient client)
{
    [GeneratedRegex(@"^\[(\d+),(\d+)\](.*)$")]
    private static partial Regex KrcLineRegex();

    [GeneratedRegex(@"<\d+,\d+,\d+>")]
    private static partial Regex KrcWordTagRegex();

    public async Task<KugouLyricsResult?> GetLyricsAsync(
        string? hash,
        string title,
        string? artist,
        int durationMs,
        CancellationToken token = default)
    {
        string keyword = string.IsNullOrWhiteSpace(artist) ? title : $"{artist} - {title}";
        var searchParams = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ver"] = "1",
            ["man"] = "yes",
            ["client"] = "mobi",
            ["keyword"] = keyword,
            ["duration"] = Math.Max(0, durationMs).ToString(),
        };
        if (!string.IsNullOrWhiteSpace(hash))
            searchParams["hash"] = hash.Trim();

        using var searchDoc = await client.GetUnsignedJsonAsync(
            "https://lyrics.kugou.com/search",
            searchParams,
            bucket: "lyric",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        if (!searchDoc.RootElement.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            return null;
        }

        var first = candidates[0];
        string? id = KugouJson.ReadString(first, "id");
        string? accesskey = KugouJson.ReadString(first, "accesskey");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(accesskey))
            return null;

        var dlParams = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ver"] = "1",
            ["client"] = "pc",
            ["id"] = id,
            ["accesskey"] = accesskey,
            ["fmt"] = "krc",
            ["charset"] = "utf8",
        };

        using var dlDoc = await client.GetUnsignedJsonAsync(
            "https://lyrics.kugou.com/download",
            dlParams,
            bucket: "lyric",
            tolerateBusinessCode: true,
            token: token).ConfigureAwait(false);

        string? content = KugouJson.ReadString(dlDoc.RootElement, "content");
        if (string.IsNullOrWhiteSpace(content)) return null;

        string? krcText = KugouCrypto.DecodeKrcBase64(content);
        if (string.IsNullOrWhiteSpace(krcText)) return null;

        string lrc = ConvertKrcToLrc(krcText, out string? translation);
        if (string.IsNullOrWhiteSpace(lrc)) return null;
        return new KugouLyricsResult(lrc, krcText, translation);
    }

    private static string ConvertKrcToLrc(string krcText, out string? translation)
    {
        translation = null;
        var lrcLines = new List<string>();
        var lineTimestamps = new List<long>();
        string? languageBase64 = null;

        using var reader = new StringReader(krcText);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) is not null)
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;

            if (line.StartsWith("[language:", StringComparison.OrdinalIgnoreCase) && line.EndsWith(']'))
            {
                languageBase64 = line[10..^1].Trim();
                continue;
            }

            var match = KrcLineRegex().Match(line);
            if (!match.Success) continue;

            if (!long.TryParse(match.Groups[1].Value, out long startMs)) continue;
            string body = KrcWordTagRegex().Replace(match.Groups[3].Value, "");
            lineTimestamps.Add(startMs);
            lrcLines.Add($"{FormatLrcTimestamp(startMs)}{body}");
        }

        if (!string.IsNullOrWhiteSpace(languageBase64) && lineTimestamps.Count > 0)
            translation = TryExtractTranslationLrc(languageBase64, lineTimestamps);

        return string.Join('\n', lrcLines);
    }

    private static string? TryExtractTranslationLrc(string base64, List<long> timestamps)
    {
        try
        {
            string json = Encoding.UTF8.GetString(Convert.FromBase64String(base64));
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
                return null;

            foreach (var item in content.EnumerateArray())
            {
                // type == 1 表示逐行翻译
                if (KugouJson.ReadInt(item, "type") != 1) continue;
                if (!item.TryGetProperty("lyricContent", out var lyricContent) || lyricContent.ValueKind != JsonValueKind.Array)
                    continue;

                var transLines = new List<string>();
                int idx = 0;
                foreach (var row in lyricContent.EnumerateArray())
                {
                    if (idx >= timestamps.Count) break;
                    string text = "";
                    if (row.ValueKind == JsonValueKind.Array && row.GetArrayLength() > 0 && row[0].ValueKind == JsonValueKind.String)
                        text = row[0].GetString() ?? "";
                    else if (row.ValueKind == JsonValueKind.String)
                        text = row.GetString() ?? "";

                    if (!string.IsNullOrWhiteSpace(text))
                        transLines.Add($"{FormatLrcTimestamp(timestamps[idx])}{text}");
                    idx++;
                }

                if (transLines.Count > 0)
                    return string.Join('\n', transLines);
            }
        }
        catch
        {
            // 忽略非标准翻译块
        }
        return null;
    }

    private static string FormatLrcTimestamp(long ms)
    {
        var ts = TimeSpan.FromMilliseconds(Math.Max(0, ms));
        int minutes = (int)ts.TotalMinutes;
        return $"[{minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}]";
    }
}
