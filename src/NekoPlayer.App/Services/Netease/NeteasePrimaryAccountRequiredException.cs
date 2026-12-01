using System;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>
/// 云端写操作（收藏、取消收藏、增删歌单成员）只允许主账号执行。
/// 非主账号的歌单可以浏览与播放（取址统一走主账号权限），但改动必须落到主账号，
/// 否则会写进错误的账号。UI 捕获此异常给出切换主账号的提示。
/// </summary>
public sealed class NeteasePrimaryAccountRequiredException(string primaryNickname)
    : Exception("云端改动只能由主账号执行")
{
    public string PrimaryNickname { get; } = primaryNickname;
}
