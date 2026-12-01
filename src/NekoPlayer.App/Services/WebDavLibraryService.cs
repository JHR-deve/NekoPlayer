using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using WinUIMusicPlayer.Services.Lyrics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Security.Credentials;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Reader;
using WinUIMusicPlayer.Services.WebDav;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services;

/// <summary>提供已入库远程曲目的播放、封面和歌词兼容。</summary>
public sealed partial class WebDavLibraryService(MusicDatabaseService database, WebDavTransport transport,
    RemoteAudioCache cache, ILogger<WebDavLibraryService> logger)
{
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _coverSlot = new(1, 1);
    // Older readers cached DSF as coverless. Recheck these misses once per bounded working set.
    // Access is serialized by _coverSlot; never retain artwork or Music instances here.
    private readonly HashSet<string> _checkedDsfCoverMisses = [];
    private readonly SemaphoreSlim _lyricsSlot = new(1, 1);
    private readonly object _gate = new();
    private Task _cacheStatusRefresh = Task.CompletedTask;
    private bool _cacheStatusDirty;
    private AppViewModel? _library;
    private WebDavCacheSettings _cacheSettings = new();
    public CancellationToken StoppingToken => _stop.Token;

    public async Task StartAsync(AppViewModel library)
    {
        _library = library;
        cache.ContentsChanged += OnCacheContentsChanged;
        library.SongsSourceChanged += OnCacheContentsChanged;
        library.PropertyChanged += OnLibraryPropertyChanged;
        _cacheSettings = await database.GetWebDavCacheSettingsAsync();
        _cacheSettings.LimitGiB = Math.Clamp(_cacheSettings.LimitGiB, 1, 1024);
        ConfigureCache();
        if (!_stop.IsCancellationRequested) library.State.Preferences.PropertyChanged += OnPreferencesChanged;
    }

    private void OnPreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_stop.IsCancellationRequested && e.PropertyName == nameof(AppSettings.MusicCoverCache)) ConfigureCache();
    }

    private void ConfigureCache() => cache.Configure(_cacheSettings.Enabled, AppSettings.MusicCoverCache,
        _cacheSettings.LimitGiB * 1024L * 1024 * 1024);

    private void OnLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppViewModel.CurrentPlayingMusic) or nameof(AppViewModel.CurrentPlayingList))
            OnCacheContentsChanged();
    }

    private void OnCacheContentsChanged()
    {
        App.MainWindow?.DispatcherQueue.TryEnqueue(() =>
        {
            if (_stop.IsCancellationRequested) return;
            _cacheStatusDirty = true;
            if (_cacheStatusRefresh.IsCompleted) _cacheStatusRefresh = RefreshCacheStatusAsync();
        });
    }

    private async Task RefreshCacheStatusAsync()
    {
        await Task.Yield(); // 先登记任务，再合并启动加载、队列恢复和缓存事件。
        while (_cacheStatusDirty && !_stop.IsCancellationRequested)
        {
            _cacheStatusDirty = false;
            try
            {
                var complete = await Task.Run(cache.GetCompleteFiles);
                var cachedIds = new HashSet<int>();
                if (complete.Count != 0)
                {
                    var tracks = await database.GetVisibleRemoteTracksAsync();
                    await Task.Run(() =>
                    {
                        foreach (var track in tracks)
                        {
                            _stop.Token.ThrowIfCancellationRequested();
                            string key = RemoteAudioCache.GetKey($"webdav://{track.SourceId}{track.Href}", ToEntry(track));
                            if (track.Length > 0 && complete.TryGetValue(key, out long length) && length == track.Length)
                                cachedIds.Add(track.MusicId);
                        }
                    });
                }
                if (_stop.IsCancellationRequested) return;
                if (_cacheStatusDirty || _library is null) continue;
                // 所有绑定对象都在 UI 线程发布，队列可包含不同于曲库的 Music 实例。
                foreach (var music in _library.SongsSource) RefreshRuntimeAvailability(music, cachedIds);
                foreach (var music in _library.CurrentPlayingList) RefreshRuntimeAvailability(music, cachedIds);
                if (_library.CurrentPlayingMusic is { } current) RefreshRuntimeAvailability(current, cachedIds);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogWarning(ex, "刷新 WebDAV 音频缓存状态失败"); }
        }
    }
    private void RefreshRuntimeAvailability(Music music, HashSet<int> cachedIds)
    {
        music.IsRemoteCached = music.IsRemote && cachedIds.Contains(music.Id);
        music.IsRemoteOffline = music.IsRemote && IsSourceOffline(music.SourceId);
    }
    public WebDavConnection Connect(WebDavSource source)
    {
        string password = "";
        if (source.UserName.Length != 0)
        {
            try
            {
                var credential = new PasswordVault().Retrieve("OriginalSoundPlayer.WebDav", source.CredentialKey);
                credential.RetrievePassword();
                password = credential.Password;
            }
            catch { throw new WebDavException("AuthenticationRequired"); }
        }
        var trust = string.IsNullOrEmpty(source.TrustedCertificateSha256) ? null
            : new WebDavCertificateTrust(source.TrustedCertificateOrigin, source.TrustedCertificateSha256);
        return new(WebDavTransport.NormalizeRoot(source.BaseUri), source.UserName, password, trust);
    }
    public static WebDavEntry ToEntry(RemoteTrack track) => new(track.Href, Uri.UnescapeDataString(Path.GetFileName(track.Href)), false,
        track.Length, track.ETag, DateTimeOffset.TryParse(track.Modified, out var date) ? date : null);

    public async Task<(WebDavSource Source, RemoteTrack Track)> ResolveAsync(Music music)
    {
        var track = await database.GetRemoteTrackAsync(music.Id) ?? throw new WebDavException("ResourceMissing");
        foreach (var source in await database.GetWebDavSourcesAsync())
            if (source.Id == track.SourceId && source.Enabled) return (source, track);
        throw new WebDavException("SourceUnavailable");
    }

    public async Task<byte[]> ReadCoverAsync(Music music, CancellationToken token = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        await _coverSlot.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            var (source, track) = await ResolveAsync(music).ConfigureAwait(false);
            string cacheRoot = AppSettings.MusicCoverCache;
            string folder = WebDavCachePaths.Covers(cacheRoot);
            string file = WebDavCachePaths.Cover(cacheRoot, music.ImageHash);
            bool dsf = music.Extension.Equals(".dsf", StringComparison.OrdinalIgnoreCase);
            long cachedLength = File.Exists(file) ? new FileInfo(file).Length : -1;
            if (cachedLength is >= 0 and <= 8 * 1024 * 1024 &&
                (cachedLength > 0 || !dsf || _checkedDsfCoverMisses.Contains(music.ImageHash)))
                return await File.ReadAllBytesAsync(file, linked.Token).ConfigureAwait(false);
            var connection = Connect(source);
            byte[] bytes = await Task.Run(() =>
            {
                using var input = new HttpRangeReadStream(transport, connection, ToEntry(track), linked.Token, 8 * 1024 * 1024, 64, 20);
                return AudioCoverReader.ReadCover(input, music.Extension);
            }, linked.Token).ConfigureAwait(false);
            if (bytes.Length == 0)
            {
                await foreach (var entry in transport.ListAsync(connection, track.ParentHref, linked.Token).ConfigureAwait(false))
                {
                    if (!entry.Name.Equals("cover.jpg", StringComparison.OrdinalIgnoreCase) && !entry.Name.Equals("folder.jpg", StringComparison.OrdinalIgnoreCase)) continue;
                    if (entry.Length <= 0 || entry.Length > 8 * 1024 * 1024) continue;
                    await using var response = await transport.OpenAsync(connection, entry.Href, null, null, false, linked.Token).ConfigureAwait(false);
                    bytes = new byte[(int)entry.Length];
                    linked.CancelAfter(TimeSpan.FromSeconds(15));
                    await response.Stream.ReadExactlyAsync(bytes, linked.Token).ConfigureAwait(false);
                    break;
                }
            }
            try
            {
                // 与详情页按同一个 ImageHash 读写同一文件，发布完整文件后才返回字节。
                // 空文件记录该版本没有封面，避免每次展示都重复发起网络请求。
                await PlaybackCoverCache.StoreAsync(file, bytes, linked.Token).ConfigureAwait(false);
                TrimCovers(folder, file);
                if (dsf && bytes.Length == 0)
                {
                    if (_checkedDsfCoverMisses.Count >= 256) _checkedDsfCoverMisses.Clear();
                    _checkedDsfCoverMisses.Add(music.ImageHash);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { logger.LogWarning(ex, "写入 WebDAV 封面缓存失败"); }
            return bytes;
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return []; }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ArgumentException) { return []; }
        finally { _coverSlot.Release(); }
    }
    private static void TrimCovers(string folder, string currentFile)
    {
        var files = new DirectoryInfo(folder).GetFiles();
        Array.Sort(files, static (a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
        long size = 0;
        foreach (var file in files)
            if (IsCoverCacheFile(file.Name)) size += file.Length;
        string currentDisplay = PlaybackCoverImage.GetCachePath(currentFile);
        foreach (var file in files)
        {
            if (size <= 256L * 1024 * 1024) break;
            if (!IsCoverCacheFile(file.Name) || file.FullName.Equals(currentFile, StringComparison.OrdinalIgnoreCase) ||
                file.FullName.Equals(currentDisplay, StringComparison.OrdinalIgnoreCase)) continue;
            long bytes = file.Length;
            file.Delete();
            size -= bytes;
        }
    }

    private static bool IsCoverCacheFile(string path)
        => path.EndsWith("_raw.bin", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(PlaybackCoverImage.CacheSuffix, StringComparison.OrdinalIgnoreCase);

    // 新生成的展示图也计入远程封面容量；热命中不重复扫描目录。
    internal async Task TrimCoverCacheAsync(string rawPath, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        await _coverSlot.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await Task.Run(() => TrimCovers(Path.GetDirectoryName(rawPath)!, rawPath), linked.Token)
                .ConfigureAwait(false);
        }
        finally { _coverSlot.Release(); }
    }

    private sealed record CachedLyrics(long CheckedAt, string Order, string Signature, LyricsDocument? Document);
    private readonly Dictionary<int, CachedLyrics> _lyricsCache = [];

    public async Task<LyricsDocument?> ReadLyricsDocumentAsync(Music music, string order, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, token);
        await _lyricsSlot.WaitAsync(linked.Token).ConfigureAwait(false);
        _lyricsCache.TryGetValue(music.Id, out var previous);
        try
        {
            if (previous is not null && previous.Order == order && Environment.TickCount64 - previous.CheckedAt < 300000)
                return previous.Document;
            var (source, track) = await ResolveAsync(music).ConfigureAwait(false);
            var connection = Connect(source);
            string stem = Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(track.Href));
            linked.CancelAfter(TimeSpan.FromSeconds(15));
            var entries = new Dictionary<string, WebDavEntry>(StringComparer.OrdinalIgnoreCase);
            await foreach (var entry in transport.ListAsync(connection, track.ParentHref, linked.Token).ConfigureAwait(false))
                if (!entry.IsDirectory && entry.Length is > 0 and <= LyricsParser.MaxContentLength &&
                    (Path.GetFileNameWithoutExtension(entry.Name).Equals(stem, StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileNameWithoutExtension(entry.Name).Equals(stem + "_Translated", StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileNameWithoutExtension(entry.Name).Equals(stem + "_Pronunciation", StringComparison.OrdinalIgnoreCase)))
                    entries[entry.Name] = entry;
            string signature = string.Join("|", entries.Values.OrderBy(entry => entry.Name).Select(entry => $"{entry.Href}:{entry.ETag}:{entry.Modified}:{entry.Length}"));
            if (previous is not null && previous.Order == order && previous.Signature == signature)
            {
                _lyricsCache[music.Id] = previous with { CheckedAt = Environment.TickCount64 };
                return previous.Document;
            }
            var parser = new LyricsParser();
            LyricsDocument? document = null;
            foreach (string ext in LyricsFilePolicy.Extensions(order))
            {
                if (!entries.TryGetValue(stem + "." + ext, out var entry)) continue;
                try
                {
                    string content = await ReadEntry(entry);
                    try { document = parser.Import(content, token: linked.Token, preferredLanguage: AppData.SystemLanguage); }
                    catch (FormatException ex)
                    {
                        logger.LogWarning(ex, "Could not split remote embedded translation");
                        document = parser.Import(content, token: linked.Token, extractEmbeddedTranslation: false);
                    }
                    if (!parser.HasLyrics(document, linked.Token)) { document = null; continue; }
                    foreach (string name in LyricsFilePolicy.TranslationNames(stem, ext, order))
                    {
                        if (!entries.TryGetValue(name, out var translation)) continue;
                        try
                        {
                            string normalized = parser.NormalizeTranslation(await ReadEntry(translation), linked.Token);
                            if (string.IsNullOrWhiteSpace(normalized)) continue;
                            document = document with { TranslationLrc = normalized };
                            break;
                        }
                        catch (Exception ex) when (ex is FormatException or System.Xml.XmlException or IOException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                        { logger.LogWarning(ex, "Could not import remote translation"); }
                    }
                    foreach (string name in LyricsFilePolicy.PronunciationNames(stem, ext, order))
                    {
                        if (!entries.TryGetValue(name, out var pronunciation)) continue;
                        try
                        {
                            string normalized = parser.NormalizeTranslation(await ReadEntry(pronunciation), linked.Token);
                            if (string.IsNullOrWhiteSpace(normalized)) continue;
                            document = document with { PronunciationLrc = normalized };
                            break;
                        }
                        catch (Exception ex) when (ex is FormatException or System.Xml.XmlException or IOException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                        { logger.LogWarning(ex, "Could not import remote pronunciation"); }
                    }
                    break;
                }
                catch (Exception ex) when (ex is FormatException or System.Xml.XmlException or IOException or OverflowException or System.Text.RegularExpressions.RegexMatchTimeoutException)
                { document = null; logger.LogWarning(ex, "Could not import remote lyrics"); }
            }
            if (_lyricsCache.Count >= 128) _lyricsCache.Clear();
            _lyricsCache[music.Id] = new(Environment.TickCount64, order, signature, document);
            return document;

            async Task<string> ReadEntry(WebDavEntry entry)
            {
                await using var response = await transport.OpenAsync(connection, entry.Href, null, null, false, linked.Token).ConfigureAwait(false);
                byte[] bytes = new byte[(int)entry.Length];
                await response.Stream.ReadExactlyAsync(bytes, linked.Token).ConfigureAwait(false);
                return LyricsFilePolicy.ReadText(bytes);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _stop.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or System.Net.Http.HttpRequestException or OperationCanceledException or WebDavException)
        { return previous?.Document; }
        finally { _lyricsSlot.Release(); }
    }
    public async Task StopAsync()
    {
        _stop.Cancel();
        cache.ContentsChanged -= OnCacheContentsChanged;
        if (_library is not null)
        {
            _library.SongsSourceChanged -= OnCacheContentsChanged;
            _library.PropertyChanged -= OnLibraryPropertyChanged;
        }
        await _cacheStatusRefresh;
        if (_library is not null) _library.State.Preferences.PropertyChanged -= OnPreferencesChanged;
        Task[] probes;
        lock (_gate) probes = [.. _probeWork];
        await Task.WhenAll(probes);
        await _coverSlot.WaitAsync();
        _coverSlot.Release();
        await _lyricsSlot.WaitAsync();
        _lyricsSlot.Release();
        lock (_gate)
        {
            _probes.Clear();
        }
    }
}
