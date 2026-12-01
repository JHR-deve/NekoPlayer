using System;

namespace WinUIMusicPlayer.Model;

internal static class NeteaseCacheFormats
{
    private static readonly string[] Ids = ["mp4", "flac", "mp3", "ogg", "opus"];
    internal static readonly string[] Labels = ["MP4 (AAC)", "FLAC", "MP3", "Ogg Vorbis", "Opus"];

    internal static int IndexOf(string? format) => Array.IndexOf(Ids, format);
    internal static string At(int index) => Ids[index];
    internal static bool IsSupported(string? format) => IndexOf(format) >= 0;
    internal static string Label(string format)
    {
        int index = IndexOf(format);
        return index >= 0 ? Labels[index] : format;
    }
}
