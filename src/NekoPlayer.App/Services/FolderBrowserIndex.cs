using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Netease;

namespace WinUIMusicPlayer.Services;

/// <summary>从曲库和扫描根重建目录层级，不枚举文件系统或触发远程请求。</summary>
public sealed class FolderBrowserIndex
{
    internal readonly record struct TrackDirectory(int SourceId, string Path, string DisplayPath);
    private readonly record struct FolderKey(int SourceId, string Path);
    private sealed class FolderKeyComparer : IEqualityComparer<FolderKey>
    {
        private static StringComparer PathComparer(int sourceId) => sourceId == 0 ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        public bool Equals(FolderKey x, FolderKey y) => x.SourceId == y.SourceId && PathComparer(x.SourceId).Equals(x.Path, y.Path);
        public int GetHashCode(FolderKey key) => HashCode.Combine(key.SourceId, PathComparer(key.SourceId).GetHashCode(key.Path));
    }
    private readonly Dictionary<FolderKey, FolderBrowserNode> _nodes = new(new FolderKeyComparer());
    public List<FolderBrowserNode> Roots { get; } = [];
    private readonly List<FolderLocation> _pending = [];

    public List<FolderLocation> GetExpandedLocations()
    {
        List<FolderLocation> result = [];
        foreach (var node in _nodes.Values)
            if (node.IsExpanded) result.Add(node.Location);
        return result;
    }
    public FolderBrowserNode? Find(FolderLocation? location)
        => location is not null && _nodes.TryGetValue(new(location.SourceId, location.Path), out var node) ? node : null;

    internal void Rebuild(IReadOnlyList<TrackDirectory> songs, List<Folder> folders, int sourceFilter,
        IReadOnlyList<FolderLocation> playlists, FolderLocation cacheFolder,
        IReadOnlyDictionary<int, string> cloudSourceNames, int primarySourceId, CancellationToken token)
    {
        _nodes.Clear();
        Roots.Clear();
        folders.Sort(static (a, b) => (a.Path?.Length ?? 0).CompareTo(b.Path?.Length ?? 0));
        var cacheRoot = Add(cacheFolder, null);
        if (cacheFolder.CacheDirectories is not null)
        {
            var usedCacheDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var song in songs)
            {
                token.ThrowIfCancellationRequested();
                if (song.SourceId == 0 && IsCacheDirectory(cacheFolder, song.Path)) usedCacheDirectories.Add(song.Path);
            }
            foreach (string directory in cacheFolder.CacheDirectories)
                if (!string.Equals(directory, cacheFolder.Path, StringComparison.OrdinalIgnoreCase) && usedCacheDirectories.Contains(directory))
                    Add(new(0, directory, directory) { DisplayPath = directory }, cacheRoot);
        }
        if (sourceFilter is -1 or 0)
        {
            foreach (var folder in folders)
                if (!folder.IsExternalImport && !string.IsNullOrWhiteSpace(folder.Path)) AddLocalRoot(folder);
        }
        foreach (var playlist in playlists)
        {
            if (sourceFilter is not (-1 or -2) && sourceFilter != playlist.SourceId) continue;
            string root = NeteaseLibraryService.GetPlaylistRootPath(playlist.SourceId);
            // 每个云端来源用自己的账号昵称，多账号时才能区分；缺名时退回来源号。
            string name = cloudSourceNames.TryGetValue(playlist.SourceId, out var named) && named.Length > 0
                ? named : $"来源 {playlist.SourceId}";
            var parent = Add(new(playlist.SourceId, root, name) { DisplayPath = "" }, null);
            parent.IsPrimarySource = primarySourceId != 0 && playlist.SourceId == primarySourceId;
            var node = Add(playlist, parent);
            node.DirectSongCount = playlist.PlaylistOrder?.Count ?? 0;
        }

        // Resolve directory names and walk ancestors once per distinct directory.
        var counts = new Dictionary<FolderKey, (int Count, string DisplayPath)>(_nodes.Count, new FolderKeyComparer());
        foreach (var song in songs)
        {
            token.ThrowIfCancellationRequested();
            if (sourceFilter != -1 && (sourceFilter == -2 ? song.SourceId == 0 : song.SourceId != sourceFilter) &&
                (song.SourceId != 0 || !IsCacheDirectory(cacheFolder, song.Path))) continue;
            var id = new FolderKey(song.SourceId, song.Path);
            ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(counts, id, out bool exists);
            if (!exists) count.DisplayPath = song.DisplayPath;
            count.Count++;
        }
        foreach (var (key, value) in counts)
        {
            token.ThrowIfCancellationRequested();
            var path = FolderLocation.Normalize(key.Path, key.SourceId);
            if (path.Length == 0) continue;
            var node = EnsureDirectory(key.SourceId, path, value.DisplayPath);
            node.DirectSongCount += value.Count;
            for (var ancestor = node; ancestor is not null; ancestor = ancestor.Parent) ancestor.SongCount += value.Count;
        }
        Roots.Sort(CompareNodes);
        foreach (var node in _nodes.Values) FinishNode(node);
    }

    private static bool IsCacheDirectory(FolderLocation cacheFolder, string path)
    {
        if (cacheFolder.CacheDirectories is not { } directories) return false;
        foreach (string directory in directories)
            if (string.Equals(directory, path, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void AddLocalRoot(Folder folder)
    {
        var path = FolderLocation.Normalize(folder.Path, 0);
        FolderBrowserNode? parent = null;
        var ancestorPath = Directory.GetParent(path)?.FullName;
        while (ancestorPath is not null)
        {
            if (_nodes.TryGetValue(new(0, ancestorPath), out parent)) break;
            ancestorPath = Directory.GetParent(ancestorPath)?.FullName;
        }
        if (parent is not null) EnsureDirectory(0, path, string.Empty);
        else Add(new(0, path, string.IsNullOrEmpty(folder.Name) ? path : folder.Name), null);
    }

    private FolderBrowserNode EnsureDirectory(int sourceId, string path, string displayPath)
    {
        FolderBrowserNode? parent = null;
        _pending.Clear();
        while (!_nodes.TryGetValue(new(sourceId, path), out parent))
        {
            string? parentPath;
            string name;
            if (sourceId == 0)
            {
                parentPath = Directory.GetParent(path)?.FullName;
                name = System.IO.Path.GetFileName(path);
                if (name.Length == 0) name = path;
            }
            else
            {
                int authorityEnd = path.IndexOf('/', "webdav://".Length);
                int slash = path.LastIndexOf('/');
                parentPath = authorityEnd >= 0 && slash >= authorityEnd ? path[..slash] : null;
                name = parentPath is null ? RemoteName(displayPath, sourceId) : Uri.UnescapeDataString(path[(slash + 1)..]);
            }
            _pending.Add(new(sourceId, path, name));
            if (parentPath is null) break;
            path = parentPath;
        }
        // 用迭代回填任意深度的远程目录，避免路径层级消耗调用栈。
        for (int i = _pending.Count - 1; i >= 0; i--) parent = Add(_pending[i], parent);
        _pending.Clear();
        return parent!;
    }

    private FolderBrowserNode Add(FolderLocation location, FolderBrowserNode? parent)
    {
        if (_nodes.TryGetValue(new(location.SourceId, location.Path), out var existing)) return existing;
        var node = new FolderBrowserNode(location, parent);
        _nodes.Add(new(location.SourceId, location.Path), node);
        if (parent is null) Roots.Add(node);
        else parent.Children.Add(node);
        return node;
    }

    private static string RemoteName(string displayPath, int sourceId)
    {
        int separator = displayPath.IndexOf(" / ", StringComparison.Ordinal);
        return separator > 0 ? displayPath[..separator] : "WebDAV " + sourceId;
    }
    private static void FinishNode(FolderBrowserNode node) => node.Children.Sort(CompareNodes);
    private static int CompareNodes(FolderBrowserNode a, FolderBrowserNode b)
        => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
}
