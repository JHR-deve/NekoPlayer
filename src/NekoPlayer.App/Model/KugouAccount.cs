using SQLite;
using System;

namespace WinUIMusicPlayer.Model;

/// <summary>
/// 酷狗音乐账号。登录凭证（token / mid / dfid / guid）以 DPAPI（当前用户作用域）加密存 BLOB，
/// 明文凭证不落库、不写日志。
/// </summary>
public sealed class KugouAccount
{
    [PrimaryKey, AutoIncrement]
    public int Id { get; set; }

    /// <summary>酷狗 userid，登录成功后回填。</summary>
    public string ProfileUserId { get; set; } = "";

    public string Nickname { get; set; } = "";

    public string AvatarUrl { get; set; } = "";

    public int VipType { get; set; }

    public bool IsVip { get; set; }

    /// <summary>DPAPI 密文：会话 JSON（guid/mid/dfid/userid/token）。为空表示未登录。</summary>
    public byte[]? SessionBlob { get; set; }

    /// <summary>设备 guid，按账号固定生成并持久化。</summary>
    public string DeviceGuid { get; set; } = "";

    /// <summary>最近一次确认登录态有效的时间（UTC ticks）。</summary>
    public long LastValidatedTicks { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 酷狗平台主账号：全表最多一个为真，负责酷狗曲目取址（VIP 权限）与首页发现内容。
    /// 与网易云主账号完全独立，互不影响。
    /// </summary>
    public bool IsPrimary { get; set; }

    [Ignore]
    public bool IsLoggedIn => SessionBlob is { Length: > 0 };

    [Ignore]
    public DateTimeOffset? LastValidated =>
        LastValidatedTicks > 0 ? new DateTimeOffset(LastValidatedTicks, TimeSpan.Zero) : null;
}
