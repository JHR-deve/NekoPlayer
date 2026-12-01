using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>网易云封面 CDN 下载。图片是公开资源，不需要登录态与加密通道。</summary>
internal static class NeteaseCoverDownloader
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Referer", "https://music.163.com/");
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        return client;
    }

    public static string NormalizeCoverUrl(string url, int size = 500)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string trimmed = url.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
            && uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase))
        {
            var builder = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 };
            trimmed = builder.Uri.AbsoluteUri;
        }
        if (size > 0 && !trimmed.Contains("param=", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed.Contains('?') ? $"{trimmed}&param={size}y{size}" : $"{trimmed}?param={size}y{size}";
        }
        return trimmed;
    }

    public static async Task<byte[]> GetAsync(string url, CancellationToken token)
    {
        // CDN 原图可能很大，统一取 500px 缩略图，够封面与取色使用；并将 music.126.net 统一升级为 HTTPS。
        string sized = NormalizeCoverUrl(url, 500);
        if (string.IsNullOrEmpty(sized)) return [];

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var response = await Http.GetAsync(sized, token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                if ((int)response.StatusCode < 500 && response.StatusCode != System.Net.HttpStatusCode.RequestTimeout)
                    return [];
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch when (attempt == 0)
            {
                // 首次冷缓存并发下载偶发连接抖动，短暂退避后重试一次。
            }
            if (attempt == 0)
                await Task.Delay(250, token).ConfigureAwait(false);
        }
        return [];
    }
}
