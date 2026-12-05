using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou;
using SQLite;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Kugou;

/// <summary>
/// 酷狗账号持久化。会话凭据使用 DPAPI 当前用户作用域加密后写入 SQLite BLOB，不落明文。
/// </summary>
public sealed class KugouAccountStore(SQLiteAsyncConnection database, ILogger<KugouAccountStore> logger)
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NekoPlayer.Kugou.Session.v1");

    public Task<List<KugouAccount>> ListAsync() => database.Table<KugouAccount>().ToListAsync();

    public Task<KugouAccount?> GetPrimaryAsync() =>
        database.Table<KugouAccount>().Where(a => a.IsPrimary).FirstOrDefaultAsync();

    public Task SetPrimaryAsync(int accountId) => database.RunInTransactionAsync(db =>
    {
        db.Execute("UPDATE KugouAccount SET IsPrimary=0");
        db.Execute("UPDATE KugouAccount SET IsPrimary=1 WHERE Id=?", accountId);
    });

    public async Task EnsurePrimaryAsync()
    {
        int existing = await database.ExecuteScalarAsync<int>(
            "SELECT COUNT(*) FROM KugouAccount WHERE IsPrimary=1").ConfigureAwait(false);
        if (existing != 0) return;
        int candidate = await database.ExecuteScalarAsync<int>(
            "SELECT COALESCE(MIN(Id),0) FROM KugouAccount WHERE LENGTH(COALESCE(SessionBlob,x''))>0")
            .ConfigureAwait(false);
        if (candidate == 0) return;
        await SetPrimaryAsync(candidate).ConfigureAwait(false);
    }

    public async Task SaveAsync(KugouAccount account)
    {
        if (account.Id == 0) await database.InsertAsync(account).ConfigureAwait(false);
        else await database.UpdateAsync(account).ConfigureAwait(false);
    }

    public Task DeleteAsync(KugouAccount account) => database.DeleteAsync(account);

    public void ProtectSession(KugouAccount account, KugouSessionSnapshot? snapshot)
    {
        if (snapshot is null || string.IsNullOrWhiteSpace(snapshot.Token))
        {
            account.SessionBlob = null;
            return;
        }
        var payload = new PersistedKugouSession(
            snapshot.Guid,
            snapshot.Mid,
            snapshot.Dfid,
            snapshot.UserId,
            snapshot.Token,
            snapshot.Nickname ?? "",
            snapshot.AvatarUrl ?? "",
            snapshot.VipType,
            snapshot.IsVip);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, KugouAccountJsonContext.Default.PersistedKugouSession);
        account.SessionBlob = ProtectedData.Protect(json, Entropy, DataProtectionScope.CurrentUser);
    }

    public KugouSessionSnapshot? UnprotectSession(KugouAccount account)
    {
        if (account.SessionBlob is not { Length: > 0 }) return null;
        try
        {
            byte[] plain = ProtectedData.Unprotect(account.SessionBlob, Entropy, DataProtectionScope.CurrentUser);
            var payload = JsonSerializer.Deserialize(plain, KugouAccountJsonContext.Default.PersistedKugouSession);
            if (payload is null) return null;
            return new KugouSessionSnapshot(
                payload.Guid,
                payload.Mid,
                payload.Dfid,
                payload.UserId,
                payload.Token,
                payload.Nickname,
                payload.AvatarUrl,
                payload.VipType,
                payload.IsVip);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "酷狗会话解密失败，按未登录处理");
            account.SessionBlob = null;
            return null;
        }
    }
}

internal sealed record PersistedKugouSession(
    string Guid,
    string Mid,
    string Dfid,
    string UserId,
    string Token,
    string Nickname,
    string AvatarUrl,
    int VipType,
    bool IsVip);

[JsonSerializable(typeof(PersistedKugouSession))]
internal sealed partial class KugouAccountJsonContext : JsonSerializerContext;
