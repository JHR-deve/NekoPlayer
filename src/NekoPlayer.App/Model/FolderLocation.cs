using System;
using System.Collections.Generic;

namespace WinUIMusicPlayer.Model;

/// <summary>目录的稳定身份；本地路径忽略大小写，WebDAV 保留服务器大小写语义。</summary>
public sealed record FolderLocation(int SourceId, string Path, string Name)
{
    public string Identity { get; } = string.Concat(SourceId.ToString(System.Globalization.CultureInfo.InvariantCulture), ":", Path);
    public string DisplayPath { get; init; } = Path;
    internal IReadOnlyDictionary<int, int>? PlaylistOrder { get; init; }
    internal long? NeteasePlaylistId { get; init; }
    internal string? CloudPlaylistId { get; init; }
    internal MusicSourceKind CloudSourceKind { get; init; }
    internal IReadOnlyList<string>? CacheDirectories { get; init; }
    private bool MatchesCache(Music music)
    {
        if (CacheDirectories is null) return false;
        foreach (string directory in CacheDirectories)
            if (string.Equals(music.FolderPath, directory, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public bool Matches(Music music) => music.SourceId == SourceId &&
        (CacheDirectories is not null ? MatchesCache(music) : PlaylistOrder is not null
            ? PlaylistOrder.ContainsKey(music.Id)
            : string.Equals(Normalize(music.FolderPath, SourceId), Path,
                SourceId == 0 ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    public static string Normalize(string? path, int sourceId)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        if (sourceId != 0) return path.TrimEnd('/');
        var local = System.IO.Path.TrimEndingDirectorySeparator(path.Replace('/', '\\'));
        return local.StartsWith("\\\\", StringComparison.Ordinal) ? local.TrimEnd('\\') : local;
    }
}
