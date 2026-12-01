using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using WinUIMusicPlayer.Helper;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>从已登记的本地缓存文件推导曲目状态，兼容旧版不带音质后缀的文件名。</summary>
internal static class NeteaseCacheMarkers
{
    internal static void Refresh(IReadOnlyList<Music> songs)
    {
        HashSet<long>? cachedTracks = null;
        foreach (var song in songs)
        {
            if (song.IsRemote || !AppPaths.IsNeteaseCacheDirectory(song.FolderPath))
                continue;
            if (!song.IsMissing && !song.IsDetached && TryGetCacheId(song.Path, out long id))
            {
                song.HasNeteaseCache = true;
                (cachedTracks ??= []).Add(id);
            }
            else song.HasNeteaseCache = false;
        }

        foreach (var song in songs)
        {
            if (!song.IsRemote) continue;
            song.HasNeteaseCache = cachedTracks is not null && !song.IsDetached
                && long.TryParse(NeteaseLibraryService.ParseSongId(song.Path), NumberStyles.None, CultureInfo.InvariantCulture, out long id)
                && cachedTracks.Contains(id);
        }
    }

    private static bool TryGetCacheId(string path, out long id)
    {
        var name = Path.GetFileNameWithoutExtension(path.AsSpan());
        int delimiter = name.IndexOf('-');
        if (delimiter >= 0) name = name[..delimiter];
        return long.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
    }
}
