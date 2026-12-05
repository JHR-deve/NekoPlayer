using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Kugou;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>从已登记的本地缓存文件推导跨平台（网易云/酷狗）曲目缓存状态与平台角标。</summary>
internal static class NeteaseCacheMarkers
{
    internal const string KugouFilePrefix = "kugou-";

    internal static void Refresh(IReadOnlyList<Music> songs)
    {
        HashSet<long>? cachedNeteaseTracks = null;
        HashSet<string>? cachedKugouTracks = null;

        foreach (var song in songs)
        {
            if (song.IsRemote || !AppPaths.IsNeteaseCacheDirectory(song.FolderPath))
            {
                song.CachePlatform = null;
                continue;
            }
            if (!song.IsMissing && !song.IsDetached)
            {
                if (TryGetKugouCacheId(song.Path, out string kugouId))
                {
                    song.HasNeteaseCache = true;
                    song.CachePlatform = MusicSourceKind.Kugou;
                    (cachedKugouTracks ??= new(StringComparer.OrdinalIgnoreCase)).Add(kugouId);
                    continue;
                }
                if (TryGetNeteaseCacheId(song.Path, out long neteaseId))
                {
                    song.HasNeteaseCache = true;
                    song.CachePlatform = MusicSourceKind.Netease;
                    (cachedNeteaseTracks ??= []).Add(neteaseId);
                    continue;
                }
            }
            song.HasNeteaseCache = false;
            song.CachePlatform = null;
        }

        foreach (var song in songs)
        {
            if (!song.IsRemote) continue;
            if (song.IsDetached)
            {
                song.HasNeteaseCache = false;
                continue;
            }
            if (KugouLibraryService.IsKugouPath(song.Path))
            {
                string? trackId = KugouLibraryService.ParseTrackId(song.Path);
                song.HasNeteaseCache = cachedKugouTracks is not null
                    && !string.IsNullOrWhiteSpace(trackId)
                    && cachedKugouTracks.Contains(SanitizeTrackId(trackId));
            }
            else
            {
                song.HasNeteaseCache = cachedNeteaseTracks is not null
                    && long.TryParse(NeteaseLibraryService.ParseSongId(song.Path), NumberStyles.None,
                        CultureInfo.InvariantCulture, out long id)
                    && cachedNeteaseTracks.Contains(id);
            }
        }
    }

    internal static MusicSourceKind? DetectCachePlatform(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (TryGetKugouCacheId(path, out _)) return MusicSourceKind.Kugou;
        if (TryGetNeteaseCacheId(path, out _)) return MusicSourceKind.Netease;
        return null;
    }

    internal static string SanitizeTrackId(string trackId)
    {
        Span<char> buffer = stackalloc char[Math.Min(trackId.Length, 64)];
        int len = 0;
        foreach (char c in trackId)
        {
            if (len >= buffer.Length) break;
            if (char.IsAsciiLetterOrDigit(c) || c == '_')
                buffer[len++] = char.ToLowerInvariant(c);
        }
        return len > 0 ? new string(buffer[..len]) : "track";
    }

    internal static bool TryGetKugouCacheId(string path, out string id)
    {
        id = "";
        var name = Path.GetFileNameWithoutExtension(path.AsSpan());
        if (!name.StartsWith(KugouFilePrefix.AsSpan(), StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = name[KugouFilePrefix.Length..];
        int delimiter = rest.IndexOf('-');
        if (delimiter >= 0) rest = rest[..delimiter];
        if (rest.Length == 0) return false;
        id = rest.ToString();
        return true;
    }

    private static bool TryGetNeteaseCacheId(string path, out long id)
    {
        var name = Path.GetFileNameWithoutExtension(path.AsSpan());
        int delimiter = name.IndexOf('-');
        if (delimiter >= 0) name = name[..delimiter];
        return long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
    }
}
