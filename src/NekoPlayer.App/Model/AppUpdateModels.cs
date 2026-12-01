using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WinUIMusicPlayer.Model;

public sealed class GitHubReleaseDto
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("body")]
    public string Body { get; set; } = string.Empty;

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = string.Empty;

    [JsonPropertyName("published_at")]
    public DateTimeOffset? PublishedAt { get; set; }

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAssetDto> Assets { get; set; } = [];
}

public sealed class GitHubAssetDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = string.Empty;

    [JsonPropertyName("digest")]
    public string? Digest { get; set; }

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

[JsonSerializable(typeof(GitHubReleaseDto))]
[JsonSerializable(typeof(List<GitHubReleaseDto>))]
internal sealed partial class AppUpdateJsonContext : JsonSerializerContext;

public enum AppUpdateStatus
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    PreparingInstall,
    Error,
}

public sealed record AppReleaseInfo(
    string VersionTag,
    string NormalizedVersion,
    string Title,
    string ReleaseNotes,
    string HtmlUrl,
    DateTimeOffset? PublishedAt,
    string? AssetName,
    string? AssetDownloadUrl,
    long AssetSizeBytes,
    string? AssetDigest,
    bool IsPrerelease);

public sealed record AppUpdateSnapshot(
    AppUpdateStatus Status,
    string CurrentVersion,
    AppReleaseInfo? LatestRelease,
    DateTimeOffset? LastCheckedAt,
    string ErrorMessage,
    bool IsPushBannerVisible,
    double DownloadProgress,
    long DownloadedBytes,
    long TotalBytes,
    bool CanSelfUpdate);

public static class AppVersionComparer
{
    public static string FormatDisplayVersion(Version? version)
    {
        if (version is null) return "1.0.0";
        int minor = Math.Max(0, version.Minor);
        int build = Math.Max(0, version.Build);
        return version.Revision > 0
            ? $"{version.Major}.{minor}.{build}.{version.Revision}"
            : $"{version.Major}.{minor}.{build}";
    }

    public static string NormalizeTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        return TryParse(raw, out var numeric, out var pre)
            ? pre is null ? FormatDisplayVersion(numeric) : $"{FormatDisplayVersion(numeric)}-{pre}"
            : raw.Trim().TrimStart('v', 'V');
    }

    public static bool IsNewer(string? candidate, string? current) => Compare(candidate, current) > 0;

    public static int Compare(string? a, string? b)
    {
        bool parsedA = TryParse(a, out Version verA, out string? preA);
        bool parsedB = TryParse(b, out Version verB, out string? preB);
        if (!parsedA && !parsedB) return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        if (!parsedA) return -1;
        if (!parsedB) return 1;

        int cmp = verA.Major.CompareTo(verB.Major);
        if (cmp != 0) return cmp;
        cmp = Math.Max(0, verA.Minor).CompareTo(Math.Max(0, verB.Minor));
        if (cmp != 0) return cmp;
        cmp = Math.Max(0, verA.Build).CompareTo(Math.Max(0, verB.Build));
        if (cmp != 0) return cmp;
        cmp = Math.Max(0, verA.Revision).CompareTo(Math.Max(0, verB.Revision));
        if (cmp != 0) return cmp;

        if (preA is null && preB is null) return 0;
        if (preA is null) return 1;
        if (preB is null) return -1;

        string[] partsA = preA.Split('.', StringSplitOptions.RemoveEmptyEntries);
        string[] partsB = preB.Split('.', StringSplitOptions.RemoveEmptyEntries);
        int count = Math.Min(partsA.Length, partsB.Length);
        for (int i = 0; i < count; i++)
        {
            bool numA = int.TryParse(partsA[i], out int nA);
            bool numB = int.TryParse(partsB[i], out int nB);
            if (numA && numB)
            {
                cmp = nA.CompareTo(nB);
                if (cmp != 0) return cmp;
            }
            else
            {
                cmp = string.Compare(partsA[i], partsB[i], StringComparison.OrdinalIgnoreCase);
                if (cmp != 0) return cmp;
            }
        }
        return partsA.Length.CompareTo(partsB.Length);
    }

    public static bool TryParse(string? raw, out Version version, out string? prerelease)
    {
        version = new Version(0, 0, 0, 0);
        prerelease = null;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        int plusIdx = s.IndexOf('+');
        if (plusIdx >= 0) s = s[..plusIdx];

        int firstDigit = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsAsciiDigit(s[i]))
            {
                firstDigit = i;
                break;
            }
        }
        if (firstDigit < 0) return false;
        s = s[firstDigit..];

        int dashIdx = s.IndexOf('-');
        if (dashIdx >= 0)
        {
            string pre = s[(dashIdx + 1)..].Trim();
            prerelease = pre.Length > 0 ? pre : null;
            s = s[..dashIdx];
        }

        string[] parts = s.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 4) return false;
        int[] nums = [0, 0, 0, 0];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out int n) || n < 0) return false;
            nums[i] = n;
        }
        version = new Version(nums[0], nums[1], nums[2], nums[3]);
        return true;
    }
}
