using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using BassPlayerIpc.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;

namespace WinUIMusicPlayer.Services;

public sealed class RecentPlaybackStore(ILogger<RecentPlaybackStore> logger)
{
    private const int Capacity = 90;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<RecentPlaybackEntry>? _entries;
    private static string FilePath => Path.Combine(AppPaths.LocalData, "RecentPlayback.json");

    internal Task RecordAsync(Music music, DateTime startedAt)
    {
        if (music.Path.Length == 0 || (music.Id <= 0 && !NeteaseLibraryService.IsNeteasePath(music.Path) && !KugouLibraryService.IsKugouPath(music.Path)))
            return Task.CompletedTask;
        return SaveAsync(RecentPlaybackEntry.FromTrack(music, startedAt));
    }

    internal async Task<RecentPlaybackEntry[]> ReadAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await LoadAsync().ConfigureAwait(false);
            return _entries!.ToArray();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "读取最近播放历史失败");
            return [];
        }
        finally { _gate.Release(); }
    }

    private async Task SaveAsync(RecentPlaybackEntry entry)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // AtomicSettingsFile flushes to disk. Even a synchronous write must stay off the UI thread.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            await LoadAsync().ConfigureAwait(false);
            _entries!.RemoveAll(previous => previous.SourceId == entry.SourceId &&
                string.Equals(previous.Path, entry.Path, StringComparison.OrdinalIgnoreCase));
            _entries.Insert(0, entry);
            if (_entries.Count > Capacity) _entries.RemoveAt(Capacity);
            await AtomicSettingsFile.WriteAsync(FilePath,
                JsonSerializer.SerializeToUtf8Bytes(_entries, RecentPlaybackJsonContext.Default.ListRecentPlaybackEntry))
                .ConfigureAwait(false);
        }
        catch (Exception ex) { logger.LogWarning(ex, "保存最近播放历史失败"); }
        finally { _gate.Release(); }
    }

    private async Task LoadAsync()
    {
        if (_entries is not null) return;
        var saved = await AtomicSettingsFile.LoadAsync(FilePath, RecentPlaybackJsonContext.Default.ListRecentPlaybackEntry,
            static () => [], static () => []).ConfigureAwait(false);
        _entries = saved.Where(static entry => entry is { Path.Length: > 0 }).Take(Capacity).ToList();
    }
}

internal sealed record RecentPlaybackEntry(int MusicId, int SourceId, string Path, string Title, string Author,
    string Album, TimeSpan Duration, string CoverUrl, DateTime StartedAt,
    string? KugouMixSongId = null, string? KugouHash128 = null, string? KugouHash320 = null, string? KugouHashFlac = null)
{
    public static RecentPlaybackEntry FromTrack(Music music, DateTime startedAt = default)
    {
        string? mixSongId = null, hash128 = null, hash320 = null, hashFlac = null;
        if (KugouLibraryService.IsKugouPath(music.Path)
            && App.Services.GetService<KugouSourceService>()?.TryGetTransientHashes(music.Path, out var hashes) == true)
            (mixSongId, hash128, hash320, hashFlac) = hashes;
        return new(music.Id, music.SourceId, music.Path, music.Title, music.Author, music.Album, music.Duration,
            music.RemoteCoverUrl, startedAt, mixSongId, hash128, hash320, hashFlac);
    }

    public bool MatchesTrack(Music music) => music.SourceId == SourceId &&
        string.Equals(music.Path, Path, StringComparison.OrdinalIgnoreCase);

    public Music? RestoreTemporaryTrack() => !string.IsNullOrWhiteSpace(Path) &&
        (NeteaseLibraryService.IsNeteasePath(Path) || KugouLibraryService.IsKugouPath(Path) || File.Exists(Path))
        ? ToTemporaryTrack() : null;

    public Music ToTemporaryTrack()
    {
        if (KugouLibraryService.IsKugouPath(Path)
            && (!string.IsNullOrWhiteSpace(KugouHash128) || !string.IsNullOrWhiteSpace(KugouHash320) || !string.IsNullOrWhiteSpace(KugouHashFlac)))
        {
            App.Services.GetService<KugouSourceService>()?.RestoreTransientHashes(
                Path, Title, Author, Album, Duration, CoverUrl, KugouMixSongId, KugouHash128, KugouHash320, KugouHashFlac);
        }
        return new()
        {
            SourceId = SourceId,
            Path = Path,
            Title = Title,
            Author = Author,
            Album = Album,
            Duration = Duration,
            RemoteCoverUrl = CoverUrl,
        };
    }
}

[JsonSerializable(typeof(List<RecentPlaybackEntry>))]
internal sealed partial class RecentPlaybackJsonContext : JsonSerializerContext;
