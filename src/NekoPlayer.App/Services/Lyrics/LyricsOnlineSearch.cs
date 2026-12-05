using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.WebService;

namespace WinUIMusicPlayer.Services.Lyrics;

/// <summary>Automatic and explicit searches share cancellation, provider state and validated results.</summary>
public sealed class LyricsOnlineSearch(MusicDatabaseService database, LrcService service, LyricsParser parser, ILogger<LyricsOnlineSearch> logger) : IDisposable
{
    private readonly object _automaticLock = new();
    private CancellationTokenSource _automatic = new();
    private bool _disposed;
    public void CancelAutomaticSearch()
    {
        lock (_automaticLock)
        {
            if (_disposed) return;
            _automatic.Cancel();
            _automatic.Dispose();
            _automatic = new();
        }
    }
    public void Dispose()
    {
        lock (_automaticLock)
        {
            if (_disposed) return;
            _disposed = true;
            _automatic.Cancel();
            _automatic.Dispose();
        }
        _gate.Dispose(); // Host disposal follows ApplicationTasks.DrainAsync.
    }

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LyricsSearchCircuitBreaker[] _circuits =
        [new(3, 600000), new(3, 600000), new(3, 600000), new(3, 600000), new(3, 600000)];
    private readonly Dictionary<string, LyricsSearchStateRecord> _external = new(StringComparer.OrdinalIgnoreCase);

    private const int ChannelNeteaseWord = 0;
    private const int ChannelQqWord = 1;
    private const int ChannelKugouWord = 2;
    private const int ChannelNeteaseLine = 3;
    private const int ChannelQqLine = 4;
    private static readonly string[] Channels = ["netease-word", "qq-word", "kugou-word", "netease-line", "qq-line"];

    public Task<LyricsDocument?> SearchAsync(Music music, bool force, CancellationToken token) => SearchCoreAsync(music, force, token, wordUpgradeOnly: false);
    public Task<LyricsDocument?> SearchNeteaseWordAsync(Music music, CancellationToken token) => SearchCoreAsync(music, false, token, wordUpgradeOnly: true);

    private static bool IsKugouOrigin(Music music)
        => KugouLibraryService.IsKugouPath(music.Path)
            || NeteaseCacheMarkers.DetectCachePlatform(music.Path) == MusicSourceKind.Kugou;

    private static int[] BuildChannelOrder(Music music, bool wordUpgradeOnly)
    {
        bool kugouFirst = IsKugouOrigin(music);
        if (wordUpgradeOnly)
            return kugouFirst ? [ChannelKugouWord, ChannelNeteaseWord] : [ChannelNeteaseWord, ChannelKugouWord];
        return kugouFirst
            ? [ChannelKugouWord, ChannelNeteaseWord, ChannelQqWord, ChannelNeteaseLine, ChannelQqLine]
            : [ChannelNeteaseWord, ChannelQqWord, ChannelKugouWord, ChannelNeteaseLine, ChannelQqLine];
    }

    private async Task<LyricsDocument?> SearchCoreAsync(Music music, bool force, CancellationToken token, bool wordUpgradeOnly)
    {
        music = new Music { Id = music.Id, SourceId = music.SourceId, Path = music.Path, Title = music.Title ?? "", Author = music.Author ?? "",
            Album = music.Album ?? "", Duration = music.Duration, IsLrcSearched = music.IsLrcSearched, IsKrcSearched = music.IsKrcSearched };
        CancellationToken callerToken = token;
        CancellationTokenSource linked;
        lock (_automaticLock)
        {
            if (_disposed || (!force && !AppSettings.IsAutoLyricsEnabled)) return null;
            linked = CancellationTokenSource.CreateLinkedTokenSource(token, force ? CancellationToken.None : _automatic.Token);
        }
        using var searchLifetime = linked;
        token = linked.Token;
        bool acquired = false;
        try
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            acquired = true;
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{music.Title.Length}:{music.Title}{music.Author.Length}:{music.Author}{music.Album.Length}:{music.Album}:{music.Duration.Ticks}")));
            string neteaseHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash + "|netease-yrc-v1|" + music.Path)));
            string kugouHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(hash + "|kugou-krc-v1|" + music.Path)));
            foreach (int i in BuildChannelOrder(music, wordUpgradeOnly))
            {
                token.ThrowIfCancellationRequested();
                string channel = Channels[i];
                string queryHash = i switch
                {
                    ChannelNeteaseWord => neteaseHash,
                    ChannelKugouWord => kugouHash,
                    _ => hash,
                };
                string key = music.Path + "|" + channel;
                var search = music.Id > 0 ? await database.Lyrics.GetSearchAsync(music.Id, channel).ConfigureAwait(false)
                    : _external.GetValueOrDefault(key);
                if (i is ChannelQqWord or ChannelNeteaseLine or ChannelQqLine && search is null
                    && (i == ChannelQqWord ? music.IsKrcSearched : music.IsLrcSearched))
                {
                    await RecordAsync(music.Id, key, channel, queryHash, "LegacyCompleted").ConfigureAwait(false);
                    if (!force) continue;
                }
                if (!force && search?.QueryHash == queryHash && search.Status is "NoResult" or "LegacyCompleted") continue;
                int generation = 0;
                if (!force && !_circuits[i].TryBegin(Environment.TickCount64, out generation)) continue;
                LyricsSearchStatus? outcome = null;
                try
                {
                    (string Lyrics, string Trans, LyricsSearchStatus Status, string? Pronunciation) response;
                    if (i == ChannelNeteaseWord)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        response = await service.GetNeteaseWordLyricsAsync(music, timeout.Token).ConfigureAwait(false);
                    }
                    else if (i == ChannelKugouWord)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        var krc = await service.GetKugouWordLyricsAsync(music, timeout.Token).ConfigureAwait(false);
                        response = (krc.Lyrics, krc.Trans, krc.Status, null);
                    }
                    else
                    {
                        var legacy = i switch
                        {
                            ChannelQqWord => await service.GetWordLyricsAsync(music, token).ConfigureAwait(false),
                            ChannelNeteaseLine => await service.GetLyricsAsync(music, Lyricify.Lyrics.Searchers.Searchers.Netease, token).ConfigureAwait(false),
                            _ => await service.GetLyricsAsync(music, Lyricify.Lyrics.Searchers.Searchers.QQMusic, token).ConfigureAwait(false)
                        };
                        response = (legacy.Lyrics, legacy.Trans, legacy.Status, null);
                    }
                    token.ThrowIfCancellationRequested();
                    outcome = response.Status;
                    if (response.Status == LyricsSearchStatus.Found)
                    {
                        LyricsDocument document;
                        try { document = parser.Import(response.Lyrics, response.Trans, token, pronunciation: response.Pronunciation); }
                        catch (FormatException ex)
                        {
                            logger.LogWarning(ex, "Invalid provider translation: {Channel}", channel);
                            document = parser.Import(response.Lyrics, null, token, extractEmbeddedTranslation: false);
                        }
                        if (!parser.HasLyrics(document, token))
                        { outcome = LyricsSearchStatus.NetworkError; continue; }

                        if (i == ChannelNeteaseWord &&
                            (document.Original.Format != LyricsFormat.Yrc ||
                             !parser.Parse(document, music.Duration.TotalMilliseconds, token).Any(line => line.Words.Any(word => word.EndMs > word.StartMs))))
                        { outcome = LyricsSearchStatus.NoResult; await RecordAsync(music.Id, key, channel, queryHash, "NoResult").ConfigureAwait(false); continue; }

                        if (i == ChannelKugouWord &&
                            (document.Original.Format != LyricsFormat.Krc ||
                             !parser.Parse(document, music.Duration.TotalMilliseconds, token).Any(line => line.Words.Any(word => word.EndMs > word.StartMs))))
                        { outcome = LyricsSearchStatus.NoResult; await RecordAsync(music.Id, key, channel, queryHash, "NoResult").ConfigureAwait(false); continue; }

                        await RecordAsync(music.Id, key, channel, queryHash, "Found").ConfigureAwait(false);
                        return document;
                    }
                    if (response.Status == LyricsSearchStatus.NoResult)
                        await RecordAsync(music.Id, key, channel, queryHash, "NoResult").ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    outcome = LyricsSearchStatus.NetworkError;
                    logger.LogWarning(ex, "Lyrics provider failed: {Channel}", channel);
                }
                finally { if (!force) _circuits[i].Complete(generation, outcome, Environment.TickCount64); }
            }
            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !callerToken.IsCancellationRequested) { return null; }
        finally { if (acquired) _gate.Release(); }
    }

    private Task RecordAsync(int id, string key, string channel, string hash, string status)
    {
        if (id > 0) return database.Lyrics.SetSearchAsync(id, channel, hash, status);
        if (_external.Count >= 900) _external.Clear();
        _external[key] = new() { Channel = channel, QueryHash = hash, Status = status };
        return Task.CompletedTask;
    }
}
