using Microsoft.Extensions.DependencyInjection;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services;

/// <summary>本地文件走原有播放命令，在线来源通过可报告缓冲与断流的流会话播放。</summary>
internal static class PlaybackRoute
{
    public static bool UsesRemoteStream(Music music) =>
        KindOf(music) is MusicSourceKind.WebDav or MusicSourceKind.Netease;

    public static MusicSourceKind KindOf(Music music)
    {
        if (music.SourceId == 0) return MusicSourceKind.Local;
        return App.Services.GetRequiredService<MusicDatabaseService>().Sources.KindOf(music.SourceId);
    }
}
