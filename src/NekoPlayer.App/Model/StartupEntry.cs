using System;
using System.Collections.Generic;

namespace WinUIMusicPlayer.Model;

/// <summary>侧栏页面的启动顺序与持久化标识。</summary>
public static class StartupEntry
{
    public sealed record Option(string Tag, string LabelKey);
    public static IReadOnlyList<Option> Options { get; } = Array.AsReadOnly<Option>(
    [
        new("Home", "HomeTitleLabel"),
        new("MusicBrowse", "StartupMusicLibrary"),
        new("Folders", "FolderBrowserTitle"),
        new("CacheQueue", "CacheQueueTitle"),
        new("Stats", "StartupStatistics"),
        new("AddFolder", "StartupSources"),
    ]);

    public static int IndexOf(string? value)
    {
        for (int i = 0; i < Options.Count; i++)
            if (string.Equals(Options[i].Tag, value, StringComparison.OrdinalIgnoreCase)) return i;
        return 0;
    }

    public static string Normalize(string? value) => Options[IndexOf(value)].Tag;
}
