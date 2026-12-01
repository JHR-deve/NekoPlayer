using SQLite;
using System;

namespace WinUIMusicPlayer.Model;

/// <summary>
/// 网易云账号。登录凭证以 DPAPI（当前用户作用域）加密后存 BLOB，
/// 明文 Cookie 不落库、不写日志。
/// </summary>
public sealed class NeteaseAccount
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    /// <summary>网易云 userId，登录成功后回填。</summary>
    public string ProfileUserId { get; set; } = "";

    public string Nickname { get; set; } = "";

    public string AvatarUrl { get; set; } = "";

    public int VipType { get; set; }

    /// <summary>DPAPI 密文：整条会话 Cookie 的 JSON。为空表示未登录。</summary>
    public byte[]? CookieBlob { get; set; }

    /// <summary>设备标识，按账号固定。匿名注册会把它写进账号标识，不能每次随机。</summary>
    public string DeviceId { get; set; } = "";

    /// <summary>最近一次确认登录态有效的时间（UTC ticks）。</summary>
    public long LastValidatedTicks { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 主账号：所有取址（VIP 权限）与云端写操作都用它，其他账号仅用于同步各自歌单。
    /// 全表最多一个为真，由 <see cref="Services.Netease.NeteaseAccountStore.SetPrimaryAsync"/> 维护。
    /// </summary>
    public bool IsPrimary { get; set; }

    /// <summary>VipType 非 0 即有会员权益，用于列表角标。</summary>
    [Ignore]
    public bool IsVip => VipType != 0;

    [Ignore]
    public bool IsLoggedIn => CookieBlob is { Length: > 0 };

    [Ignore]
    public DateTimeOffset? LastValidated =>
        LastValidatedTicks > 0 ? new DateTimeOffset(LastValidatedTicks, TimeSpan.Zero) : null;
}
