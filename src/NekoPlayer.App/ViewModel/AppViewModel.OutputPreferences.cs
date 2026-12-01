using BassPlayerIpc.Shared;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.ViewModel;

public partial class AppViewModel
{
    /// <summary>恢复磁盘中的高级输出偏好。</summary>
    /// <param name="saved">已加载的音频偏好。</param>
    internal void RestoreOutputPreferences(AudioPreferences saved)
    {
        var audio = State.Preferences.Audio;
        audio.IsDopEnabled = saved.IsDopEnabled;
        audio.ExperimentalSurround51 = saved.ExperimentalSurround51;
        audio.ExperimentalAtmosPassthrough = saved.ExperimentalAtmosPassthrough;
    }

    public string DsdCardDescription => ToolUtils.GetString("DsdDopDescription");
    public string Surround51CardDescription => ToolUtils.GetString("ExperimentalSurround51Description");
    public string AtmosCardDescription => ToolUtils.GetString("ExperimentalAtmosDescription");

    /// <summary>DSD 位流输出偏好。</summary>
    public bool IsDopEnabled
    {
        get => State.Preferences.Audio.IsDopEnabled;
        set => State.Preferences.Audio.IsDopEnabled = value;
    }

    /// <summary>5.1 多声道输出偏好。</summary>
    public bool ExperimentalSurround51
    {
        get => State.Preferences.Audio.ExperimentalSurround51;
        set => State.Preferences.Audio.ExperimentalSurround51 = value;
    }

    /// <summary>Atmos 位流直通偏好。</summary>
    public bool ExperimentalAtmosPassthrough
    {
        get => State.Preferences.Audio.ExperimentalAtmosPassthrough;
        set => State.Preferences.Audio.ExperimentalAtmosPassthrough = value;
    }
}
