using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace WinUIMusicPlayer.Services.Kugou;

/// <summary>酷狗封面 CDN 下载（公开图片资源，统一替换 {size} 并走 HTTPS）。</summary>
internal static class KugouCoverDownloader
{
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        return client;
    }

    public static string NormalizeCoverUrl(string? url, int size = 400)
    {
        if (string.IsNullOrWhiteSpace(url)) return string.Empty;
        string trimmed = url.Trim().Replace("{size}", size.ToString(), StringComparison.OrdinalIgnoreCase);
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            trimmed = "https://" + trimmed[7..];
        return trimmed;
    }

    public static async Task<byte[]> GetAsync(string? url, CancellationToken token)
    {
        string normalized = NormalizeCoverUrl(url, 400);
        if (string.IsNullOrEmpty(normalized)) return [];

        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var response = await Http.GetAsync(normalized, token).ConfigureAwait(false);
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
            }
            if (attempt == 0)
                await Task.Delay(250, token).ConfigureAwait(false);
        }
        return [];
    }
}
