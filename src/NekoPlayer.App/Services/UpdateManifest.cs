using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services;

/// <summary>Pages publishes the same release fields as GitHub, with only the Windows x64 update ZIP.</summary>
internal static class UpdateManifest
{
    internal const string Repository = "https://github.com/JHR-deve/NekoPlayer";
    private const string ManifestUrl = "https://jhr-deve.github.io/NekoPlayer/update.json";
    private const int MaxBytes = 512 * 1024;

    internal static async Task<AppReleaseInfo?> FetchAsync(HttpClient client, bool manual, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        string url = manual ? $"{ManifestUrl}?minute={DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60}" : ManifestUrl;
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes)
            return null;
        await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token).ConfigureAwait(false);
        byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
        var dto = JsonSerializer.Deserialize(bytes, AppUpdateJsonContext.Default.GitHubReleaseDto);
        if (dto is null || !IsStable(dto) || dto.PublishedAt is null ||
            dto.HtmlUrl != $"{Repository}/releases/tag/{dto.TagName}" || dto.Assets is not [{ }]) return null;
        var release = MapRelease(dto);
        return HasTrustedPackage(release) ? release : null;
    }

    internal static bool IsStable(GitHubReleaseDto release) =>
        !release.Draft && !release.Prerelease && IsStableTag(release.TagName);

    private static bool IsStableTag(string? tag) =>
        tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag.AsSpan(1), out var version) &&
        version.Build >= 0 && version.Revision < 0 && tag == $"v{version}";

    internal static AppReleaseInfo MapRelease(GitHubReleaseDto dto)
    {
        string tag = dto.TagName;
        string name = $"NekoPlayer-{tag}-win-x64.zip";
        var zip = dto.Assets?.Find(a => a?.Name == name);
        return new AppReleaseInfo(tag, tag[1..], string.IsNullOrWhiteSpace(dto.Name) ? $"NekoPlayer {tag}" : dto.Name.Trim(),
            dto.Body ?? string.Empty, $"{Repository}/releases/tag/{tag}", dto.PublishedAt,
            zip?.Name, zip?.BrowserDownloadUrl, zip?.Size ?? 0, zip?.Digest, dto.Prerelease);
    }

    internal static bool HasTrustedPackage(AppReleaseInfo? release)
    {
        if (release is not { IsPrerelease: false, AssetSizeBytes: > 0, AssetDigest: { Length: 71 } digest } ||
            !digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) return false;
        foreach (char value in digest.AsSpan(7))
            if (!char.IsAsciiHexDigit(value)) return false;

        string tag = release.VersionTag;
        string name = $"NekoPlayer-{tag}-win-x64.zip";
        return IsStableTag(tag) && release.AssetName == name &&
            release.AssetDownloadUrl == $"{Repository}/releases/download/{tag}/{name}";
    }
}
