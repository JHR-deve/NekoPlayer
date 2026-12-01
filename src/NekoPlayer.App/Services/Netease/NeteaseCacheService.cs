using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.AudioConverters;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Netease;

internal enum NeteaseCacheStage { Resolving, Downloading, Encoding, Registering }

internal readonly record struct NeteaseCacheProgress(NeteaseCacheStage Stage, double? Percent = null,
    long Transferred = 0, long Total = 0, string? SourceQuality = null, string? OutputFormat = null);

/// <summary>把获准完整播放的音频流按用户选择转码为本地文件。</summary>
internal sealed class NeteaseCacheService(
    NeteaseSourceService source, MusicDatabaseService database, ILogger<NeteaseCacheService> logger) : IDisposable
{
    internal const string VerifiedLosslessSuffix = "-verified";

    // CDN 不接收登录会话凭证。
    private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false });
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal static bool CanCache(Music? music) => music is { IsRemote: true, IsDetached: false }
        && long.TryParse(NeteaseLibraryService.ParseSongId(music.Path), NumberStyles.None,
            CultureInfo.InvariantCulture, out long songId) && songId > 0;

    internal async Task<Music?> CacheAsync(Music music, string format, string quality,
        IProgress<NeteaseCacheProgress> progress, CancellationToken token)
    {
        if (!CanCache(music) || !NeteaseCacheFormats.IsSupported(format)) return null;
        string songId = NeteaseLibraryService.ParseSongId(music.Path)!;

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await source.RefreshOnLoadAsync(token).ConfigureAwait(false);
            if (!source.IsLoggedIn || source.SourceId != music.SourceId) return null;
            bool preferLossless = format == "flac";
            var resolved = await ResolveCacheUrlAsync(songId, quality, preferLossless, token).ConfigureAwait(false);
            if (resolved?.Url is null || !Uri.TryCreate(resolved.Url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https")) return null;

            // 按实际获准的音质区分文件。平台降级的旧缓存不覆盖较高音质的后续缓存。
            string level = Array.IndexOf(SongApi.QualityLevels, resolved.Level) >= 0 ? resolved.Level!
                : resolved.Bitrate > 0 ? resolved.Bitrate.ToString(CultureInfo.InvariantCulture) : "unknown";
            string folder = AppPaths.NeteaseCache;
            string outputFormat = format;
            string baseName = Path.Combine(folder, $"{songId}-{level}");
            string file = baseName + "." + format;
            // 旧的 .flac 可能由有损源转码。通过校验的新文件独立保存，避免覆盖已有缓存。
            if (preferLossless) file = baseName + VerifiedLosslessSuffix + ".flac";
            bool canReuse = File.Exists(file) && (!preferLossless || IsPotentiallyLossless(resolved, SongApi.QualityLevels.Length));
            if (!canReuse)
            {
                Directory.CreateDirectory(folder);
                string staging = Path.Combine(folder, Guid.NewGuid().ToString("N"));
                string input = staging + ".download";
                string output = staging + ".encoding";
                try
                {
                    await DownloadAsync(uri, input, resolved.SizeBytes, level, progress, token).ConfigureAwait(false);
                    if (preferLossless)
                    {
                        if (!FFmpegMetadataProbe.TryProbe(input, out var inputInfo, validateDownloadedInput: true))
                            throw new InvalidDataException("无法确认缓存音源编码");
                        if (!inputInfo.IsLossless)
                        {
                            outputFormat = "mp3";
                            file = baseName + ".mp3";
                            logger.LogInformation("网易云缓存从 FLAC 回退 MP3: MusicId={MusicId}, SourceQuality={SourceQuality}",
                                music.Id, resolved.Level);
                        }
                    }
                    if (!source.IsLoggedIn || source.SourceId != music.SourceId) return null;
                    if (File.Exists(file))
                    {
                        progress.Report(new(NeteaseCacheStage.Registering, SourceQuality: level, OutputFormat: outputFormat));
                        return await database.AddNeteaseCacheFileAsync(file).ConfigureAwait(false);
                    }
                    logger.LogInformation("网易云缓存转码: MusicId={MusicId}, RequestedQuality={RequestedQuality}, SourceQuality={SourceQuality}, Format={Format}",
                        music.Id, quality, resolved.Level, outputFormat);
                    progress.Report(new(NeteaseCacheStage.Encoding, 0, OutputFormat: outputFormat));
                    var metadata = new ConversionMetadata { Title = music.Title, Artist = music.Author, Album = music.Album };
                    await Task.Run(() =>
                    {
                        var converter = new FFmpegAudioConverter();
                        double reported = 0;
                        converter.progressEvent += (_, percent) =>
                        {
                            if (percent < reported + 4 && percent < 100) return;
                            reported = percent;
                            progress.Report(new(NeteaseCacheStage.Encoding, percent));
                        };
                        converter.Convert(input, output, outputFormat, metadata: metadata,
                            cancellationToken: token, validateDownloadedInput: true);
                    }, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (!FFmpegMetadataProbe.TryProbe(output, out var info) || info.DurationMs <= 0 ||
                        info.DurationMs + 3000 < music.Duration.TotalMilliseconds)
                        throw new InvalidDataException("缓存文件没有完整音轨");
                    token.ThrowIfCancellationRequested();
                    if (!source.IsLoggedIn || source.SourceId != music.SourceId) return null;
                    File.Move(output, file);
                }
                finally
                {
                    DeleteTemporaryFile(input);
                    DeleteTemporaryFile(output);
                }
            }
            // 文件一旦原子发布，完成登记。若登记失败，重试会复用完整文件。
            progress.Report(new(NeteaseCacheStage.Registering, SourceQuality: level, OutputFormat: outputFormat));
            return await database.AddNeteaseCacheFileAsync(file).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<NeteaseSongUrl?> ResolveCacheUrlAsync(string songId, string quality, bool preferLossless, CancellationToken token)
    {
        var levels = SongApi.QualityLevels;
        int highestRequested = Array.IndexOf(levels, quality);
        if (highestRequested < 0) highestRequested = levels.Length - 1;
        // FLAC 在允许的音质范围内优先寻找可能无损的音源，较高的有损档位留作回退。
        int losslessTier = preferLossless ? Array.IndexOf(levels, "lossless") : levels.Length;
        NeteaseSongUrl? best = null;
        NeteaseSongUrl? bestLossless = null;
        int bestRank = -1;
        int bestLosslessRank = -1;
        for (int rank = highestRequested; rank > bestRank || rank >= losslessTier; rank--)
        {
            if (bestLossless is not null && rank <= bestLosslessRank) break;
            var candidate = await source.ResolveUrlAsync(songId, levels[rank], token).ConfigureAwait(false);
            if (candidate is not { Availability: NeteaseAvailability.Playable, Url.Length: > 0 }) continue;

            if (preferLossless && candidate.Container?.ToLowerInvariant() is "mflac" or "ncm") continue;
            int actualRank = Array.IndexOf(levels, candidate.Level);
            if (actualRank > highestRequested) continue;
            if (rank >= losslessTier && IsPotentiallyLossless(candidate, losslessTier))
            {
                if (actualRank < 0 || actualRank >= rank) return candidate;
                if (actualRank > bestLosslessRank)
                {
                    bestLossless = candidate;
                    bestLosslessRank = actualRank;
                }
            }
            if (rank < losslessTier && ((actualRank < 0 && best is null) || actualRank >= rank))
                return candidate;
            if (actualRank > bestRank || best is null)
            {
                best = candidate;
                bestRank = actualRank;
            }
        }
        return bestLossless ?? best;
    }

    private static bool IsPotentiallyLossless(NeteaseSongUrl source, int minimumTier)
        => source.Container?.ToLowerInvariant() switch
        {
            "flac" or "alac" or "wav" => true,
            "mp3" or "aac" or "opus" or "mflac" or "ncm" => false,
            _ => Array.IndexOf(SongApi.QualityLevels, source.Level) >= minimumTier
        };

    private async Task DownloadAsync(Uri uri, string path, long expectedBytes, string level,
        IProgress<NeteaseCacheProgress> progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        using var response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidDataException("CDN 未返回完整音频");

        await using var dest = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize: 65536, useAsync: true);
        await using var content = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        long expected = response.Content.Headers.ContentLength ?? expectedBytes;
        long size = 0;
        long lastProgress = Stopwatch.GetTimestamp();
        const int bufferLength = 65536;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(bufferLength);
        try
        {
            ReportDownload();
            int read;
            while ((read = await content.ReadAsync(buffer.AsMemory(0, bufferLength), timeout.Token).ConfigureAwait(false)) != 0)
            {
                await dest.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                size += read;
                if (Stopwatch.GetElapsedTime(lastProgress).TotalMilliseconds < 200) continue;
                ReportDownload();
                lastProgress = Stopwatch.GetTimestamp();
            }
            if (size == 0 || (expected > 0 && size != expected))
                throw new InvalidDataException("音频下载不完整");
            ReportDownload();
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }

        void ReportDownload() => progress.Report(new(NeteaseCacheStage.Downloading,
            expected > 0 ? Math.Min(100, 100.0 * size / expected) : null, size, expected, level));
    }

    private void DeleteTemporaryFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "删除网易云缓存临时文件失败");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
