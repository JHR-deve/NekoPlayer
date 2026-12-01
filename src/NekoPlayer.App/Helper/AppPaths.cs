using System;
using System.IO;

namespace WinUIMusicPlayer.Helper;

/// <summary>
/// 非打包应用没有 ApplicationData 容器，数据统一落在 %LOCALAPPDATA%\NekoPlayer。
/// 安装目录可能只读（Program Files），因此数据与程序目录必须分开。
/// </summary>
internal static class AppPaths
{
    public static string LocalData { get; } = CreateRoot();

    public static string DefaultNeteaseCache { get; } = Path.Combine(LocalData, "NeteaseCache");
    public static string NeteaseCache { get; private set; } = DefaultNeteaseCache;
    public static string[] NeteaseCacheDirectories { get; private set; } = [DefaultNeteaseCache];

    public static string NormalizeCacheDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return DefaultNeteaseCache;
        try
        {
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(full)!), StringComparison.OrdinalIgnoreCase)
                ? DefaultNeteaseCache : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return DefaultNeteaseCache; }
    }

    public static void SetNeteaseCacheDirectories(string current, string[]? history)
    {
        var paths = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { NormalizeCacheDirectory(current), DefaultNeteaseCache };
        if (history is not null)
            foreach (string path in history) paths.Add(NormalizeCacheDirectory(path));
        var snapshot = new string[paths.Count];
        paths.CopyTo(snapshot);
        NeteaseCacheDirectories = snapshot;
        NeteaseCache = NormalizeCacheDirectory(current);
    }

    public static bool IsNeteaseCacheDirectory(string path)
    {
        foreach (string directory in NeteaseCacheDirectories)
            if (string.Equals(Path.TrimEndingDirectorySeparator(path), directory, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>随程序分发的只读资源目录。</summary>
    public static string Assets => Path.Combine(AppContext.BaseDirectory, "Assets");

    /// <summary>用户外置字体目录（文档\NekoPlayer\Fonts），程序启动及导入时自动扫描识别。</summary>
    public static string UserFonts
    {
        get
        {
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                if (!string.IsNullOrWhiteSpace(docs))
                {
                    string path = Path.Combine(docs, "NekoPlayer", "Fonts");
                    Directory.CreateDirectory(path);
                    return path;
                }
            }
            catch { }
            string fallback = Path.Combine(LocalData, "Fonts");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    private static string CreateRoot()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NekoPlayer");
        Directory.CreateDirectory(path);
        return path;
    }
}
