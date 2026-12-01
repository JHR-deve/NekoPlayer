using Microsoft.Extensions.Logging;
using SQLite;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>
/// 账号持久化。Cookie 用 DPAPI 当前用户作用域加密，换机器或换用户即无法解开，
/// 因此不需要额外密钥管理，也不会出现明文凭证落盘。
/// </summary>
public sealed class NeteaseAccountStore(SQLiteAsyncConnection database, ILogger<NeteaseAccountStore> logger)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NekoPlayer.Netease.Session.v1");

    public Task<List<NeteaseAccount>> ListAsync() => database.Table<NeteaseAccount>().ToListAsync();

    public Task<NeteaseAccount?> FirstAsync() => database.Table<NeteaseAccount>().FirstOrDefaultAsync();

    /// <summary>主账号。调用前应已执行 <see cref="EnsurePrimaryAsync"/>。</summary>
    public Task<NeteaseAccount?> GetPrimaryAsync() =>
        database.Table<NeteaseAccount>().Where(a => a.IsPrimary).FirstOrDefaultAsync();

    /// <summary>设为主账号：全表唯一，同事务内先清后设。</summary>
    public Task SetPrimaryAsync(int accountId) => database.RunInTransactionAsync(db =>
    {
        db.Execute("UPDATE NeteaseAccount SET IsPrimary=0");
        db.Execute("UPDATE NeteaseAccount SET IsPrimary=1 WHERE Id=?", accountId);
    });

    /// <summary>
    /// 保证存在主账号。幂等：已有主账号则不动。
    /// 按凭证字节长度判定「已登录」——sqlite-net 写入的空 BLOB 不一定是 SQL NULL，
    /// 用 IS NOT NULL 会漏判，导致存量单账号库标记不上主账号。
    /// </summary>
    public async Task EnsurePrimaryAsync()
    {
        int existing = await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM NeteaseAccount WHERE IsPrimary=1").ConfigureAwait(false);
        if (existing != 0) return;
        int candidate = await database.ExecuteScalarAsync<int>(
            "SELECT COALESCE(MIN(Id),0) FROM NeteaseAccount WHERE LENGTH(COALESCE(CookieBlob,x''))>0")
            .ConfigureAwait(false);
        if (candidate == 0) return;
        await SetPrimaryAsync(candidate).ConfigureAwait(false);
    }

    public async Task SaveAsync(NeteaseAccount account)
    {
        if (account.Id == 0) await database.InsertAsync(account).ConfigureAwait(false);
        else await database.UpdateAsync(account).ConfigureAwait(false);
    }

    public Task DeleteAsync(NeteaseAccount account) => database.DeleteAsync(account);

    /// <summary>把会话 Cookie 加密写入账号。传入空集合表示清除登录态。</summary>
    public void ProtectCookies(NeteaseAccount account, IReadOnlyDictionary<string, string> cookies)
    {
        if (cookies.Count == 0) { account.CookieBlob = null; return; }
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(cookies, NeteaseAccountJsonContext.Default.IReadOnlyDictionaryStringString);
        account.CookieBlob = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
    }

    /// <summary>解出会话 Cookie。解密失败按未登录处理，不抛给上层。</summary>
    public IReadOnlyDictionary<string, string> UnprotectCookies(NeteaseAccount account)
    {
        if (account.CookieBlob is not { Length: > 0 }) return new Dictionary<string, string>();
        try
        {
            byte[] plain = ProtectedData.Unprotect(account.CookieBlob, Entropy, DataProtectionScope.CurrentUser);
            var map = JsonSerializer.Deserialize(plain, NeteaseAccountJsonContext.Default.DictionaryStringString);
            return map ?? new Dictionary<string, string>();
        }
        catch (Exception ex)
        {
            // 换用户/换机器或数据损坏都会走到这里；清除密文让用户重新登录，而不是反复失败。
            logger.LogWarning(ex, "网易云会话解密失败，按未登录处理");
            account.CookieBlob = null;
            return new Dictionary<string, string>();
        }
    }
}

[JsonSerializable(typeof(IReadOnlyDictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class NeteaseAccountJsonContext : JsonSerializerContext;
