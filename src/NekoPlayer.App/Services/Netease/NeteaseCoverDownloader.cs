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

    public static async Task<byte[]> GetAsync(string url, CancellationToken token)
    {
        // CDN 原图可能很大，统一取 500px 缩略图，够封面与取色使用。
        string sized = url.Contains('?') ? url + "&param=500y500" : url + "?param=500y500";
        using var response = await Http.GetAsync(sized, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }
}
