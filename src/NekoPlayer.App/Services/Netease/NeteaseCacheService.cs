using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou.Api;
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
using WinUIMusicPlayer.Services.Kugou;

namespace WinUIMusicPlayer.Services.Netease;

internal enum NeteaseCacheStage { Resolving, Downloading, Encoding, Registering }

internal readonly record struct NeteaseCacheProgress(NeteaseCacheStage Stage, double? Percent = null,
    long Transferred = 0, long Total = 0, string? SourceQuality = null, string? OutputFormat = null);

/// <summary>跨平台统一缓存服务：将网易云或酷狗获准完整播放的明文音频流转码并登记到「我的缓存」。</summary>
internal sealed class NeteaseCacheService(
    NeteaseSourceService source,
    KugouSourceService kugou,
    MusicDatabaseService database,
    ILogger<NeteaseCacheService> logger) : IDisposable
{
    internal const string VerifiedLosslessSuffix = "-verified";

    // CDN 不接收登录会话凭证。
    private readonly HttpClient _http = new(new HttpClientHandler { UseCookies = false });
    private readonly SemaphoreSlim _gate = new(1, 1);

    internal static bool CanCache(Music? music) => music is { IsRemote: true, IsDetached: false }
        && (IsCacheableNetease(music) || IsCacheableKugou(music));

    private static bool IsCacheableNetease(Music music)
        => long.TryParse(NeteaseLibraryService.ParseSongId(music.Path), NumberStyles.None,
            CultureInfo.InvariantCulture, out long songId) && songId > 0;

    private static bool IsCacheableKugou(Music music)
        => KugouLibraryService.IsKugouPath(music.Path)
            && !string.IsNullOrWhiteSpace(KugouLibraryService.ParseTrackId(music.Path));

    internal async Task<Music?> CacheAsync(Music music, string format, string quality,
        IProgress<NeteaseCacheProgress> progress, CancellationToken token)
    {
        if (!CanCache(music) || !NeteaseCacheFormats.IsSupported(format)) return null;

        if (IsCacheableKugou(music))
            return await CacheKugouAsync(music, format, quality, progress, token).ConfigureAwait(false);

        return await CacheNeteaseAsync(music, format, quality, progress, token).ConfigureAwait(false);
    }

    private async Task<Music?> CacheNeteaseAsync(Music music, string format, string quality,
        IProgress<NeteaseCacheProgress> progress, CancellationToken token)
    {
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

            string level = Array.IndexOf(SongApi.QualityLevels, resolved.Level) >= 0 ? resolved.Level!
                : resolved.Bitrate > 0 ? resolved.Bitrate.ToString(CultureInfo.InvariantCulture) : "unknown";
            string folder = AppPaths.NeteaseCache;
            string outputFormat = format;
            string baseName = Path.Combine(folder, $"{songId}-{level}");
            string file = preferLossless ? baseName + VerifiedLosslessSuffix + ".flac" : baseName + "." + format;
            bool canReuse = File.Exists(file) && (!preferLossless || IsPotentiallyLossless(resolved, SongApi.QualityLevels.Length));
            if (!canReuse)
            {
                (file, outputFormat) = await DownloadAndEncodeAsync(
                    uri, resolved.SizeBytes, level, folder, baseName, file, outputFormat, preferLossless,
                    music, () => source.IsLoggedIn && source.SourceId == music.SourceId, progress, token).ConfigureAwait(false);
                if (file.Length == 0) return null;
            }
            progress.Report(new(NeteaseCacheStage.Registering, SourceQuality: level, OutputFormat: outputFormat));
            var registered = await database.AddNeteaseCacheFileAsync(file).ConfigureAwait(false);
            registered.CachePlatform = MusicSourceKind.Netease;
            registered.HasNeteaseCache = true;
            return registered;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Music?> CacheKugouAsync(Music music, string format, string quality,
        IProgress<NeteaseCacheProgress> progress, CancellationToken token)
    {
        string rawTrackId = KugouLibraryService.ParseTrackId(music.Path)!;
        string safeTrackId = NeteaseCacheMarkers.SanitizeTrackId(rawTrackId);

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await kugou.RefreshOnLoadAsync(token).ConfigureAwait(false);
            bool preferLossless = format == "flac";
            string kugouQuality = MapKugouQuality(quality, preferLossless);
            var resolved = await kugou.ResolveForMusicAsync(music, kugouQuality, token).ConfigureAwait(false);
            if (resolved is not { Availability: KugouAvailability.Playable, Url.Length: > 0 }
                || !Uri.TryCreate(resolved.Url, UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                return null;
            }

            string level = string.IsNullOrWhiteSpace(resolved.Quality) ? "128" : resolved.Quality.ToLowerInvariant();
            string folder = AppPaths.NeteaseCache;
            string outputFormat = format;
            string baseName = Path.Combine(folder, $"{NeteaseCacheMarkers.KugouFilePrefix}{safeTrackId}-{level}");
            string file = preferLossless ? baseName + VerifiedLosslessSuffix + ".flac" : baseName + "." + format;
            bool isLosslessSource = resolved.Extension.Equals("flac", StringComparison.OrdinalIgnoreCase)
                || resolved.Quality.Equals("flac", StringComparison.OrdinalIgnoreCase);
            bool canReuse = File.Exists(file) && (!preferLossless || isLosslessSource);
            if (!canReuse)
            {
                (file, outputFormat) = await DownloadAndEncodeAsync(
                    uri, resolved.SizeBytes, level, folder, baseName, file, outputFormat, preferLossless,
                    music, () => true, progress, token).ConfigureAwait(false);
                if (file.Length == 0) return null;
            }
            progress.Report(new(NeteaseCacheStage.Registering, SourceQuality: level, OutputFormat: outputFormat));
            var registered = await database.AddNeteaseCacheFileAsync(file).ConfigureAwait(false);
            registered.CachePlatform = MusicSourceKind.Kugou;
            registered.HasNeteaseCache = true;
            return registered;
        }
        finally
        {
            _gate.Release();
        }
    }

    private static string MapKugouQuality(string settingQuality, bool preferLossless)
    {
        if (preferLossless) return "flac";
        return settingQuality switch
        {
            "highest" or "hires" or "lossless" => "flac",
            "exhigh" or "higher" => "320",
            "standard" => "128",
            _ => "320",
        };
    }

    private async Task<(string FilePath, string OutputFormat)> DownloadAndEncodeAsync(
        Uri uri,
        long expectedBytes,
        string level,
        string folder,
        string baseName,
        string file,
        string outputFormat,
        bool preferLossless,
        Music music,
        Func<bool> stillAuthorized,
        IProgress<NeteaseCacheProgress> progress,
        CancellationToken token)
    {
        Directory.CreateDirectory(folder);
        string staging = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        string input = staging + ".download";
        string output = staging + ".encoding";
        try
        {
            await DownloadAsync(uri, input, expectedBytes, level, progress, token).ConfigureAwait(false);
            if (preferLossless)
            {
                if (!FFmpegMetadataProbe.TryProbe(input, out var inputInfo, validateDownloadedInput: true))
                    throw new InvalidDataException("无法确认缓存音源编码");
                if (!inputInfo.IsLossless)
                {
                    outputFormat = "mp3";
                    file = baseName + ".mp3";
                    logger.LogInformation("缓存从 FLAC 回退 MP3: MusicId={MusicId}, SourceQuality={SourceQuality}",
                        music.Id, level);
                }
            }
            if (!stillAuthorized()) return ("", outputFormat);
            if (File.Exists(file))
                return (file, outputFormat);

            logger.LogInformation("缓存转码: MusicId={MusicId}, SourceQuality={SourceQuality}, Format={Format}",
                music.Id, level, outputFormat);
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
                (music.Duration > TimeSpan.Zero && info.DurationMs + 3000 < music.Duration.TotalMilliseconds))
                throw new InvalidDataException("缓存文件没有完整音轨");
            token.ThrowIfCancellationRequested();
            if (!stillAuthorized()) return ("", outputFormat);
            await TryEmbedCoverAsync(music, output, token).ConfigureAwait(false);
            File.Move(output, file);
            return (file, outputFormat);
        }
        finally
        {
            DeleteTemporaryFile(input);
            DeleteTemporaryFile(output);
        }
    }

    private async Task TryEmbedCoverAsync(Music music, string audioFilePath, CancellationToken token)
    {
        try
        {
            byte[] coverBytes = [];
            if (KugouLibraryService.IsKugouPath(music.Path))
            {
                string coverUrl = music.RemoteCoverUrl;
                if (string.IsNullOrWhiteSpace(coverUrl))
                    coverUrl = (await kugou.GetTrackInfoAsync(music).ConfigureAwait(false))?.CoverUrl ?? "";
                if (!string.IsNullOrWhiteSpace(coverUrl))
                    coverBytes = await KugouCoverDownloader.GetAsync(coverUrl, token).ConfigureAwait(false);
            }
            else
            {
                string coverUrl = music.RemoteCoverUrl;
                if (string.IsNullOrWhiteSpace(coverUrl) && music.Id > 0)
                {
                    var info = await database.GetDbConnection().Table<NeteaseTrackInfo>()
                        .Where(t => t.MusicId == music.Id).FirstOrDefaultAsync().ConfigureAwait(false);
                    coverUrl = info?.CoverUrl ?? "";
                }
                if (!string.IsNullOrWhiteSpace(coverUrl))
                    coverBytes = await NeteaseCoverDownloader.GetAsync(coverUrl, token).ConfigureAwait(false);
            }
            if (coverBytes.Length <= 64) return;

            await Task.Run(() =>
            {
                var track = new ATL.Track(audioFilePath);
                track.EmbeddedPictures.Clear();
                track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(coverBytes, ATL.PictureInfo.PIC_TYPE.Front));
                track.Save();
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "缓存文件内嵌封面跳过: MusicId={MusicId}", music.Id);
        }
    }

    private async Task<NeteaseSongUrl?> ResolveCacheUrlAsync(string songId, string quality, bool preferLossless, CancellationToken token)
    {
        var levels = SongApi.QualityLevels;
        int highestRequested = Array.IndexOf(levels, quality);
        if (highestRequested < 0) highestRequested = levels.Length - 1;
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
            logger.LogWarning(exception, "删除缓存临时文件失败");
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
