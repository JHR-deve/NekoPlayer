using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou;
using NekoPlayer.Sources.Kugou.Api;
using NekoPlayer.Sources.Kugou.Auth;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Kugou;

/// <summary>
/// 酷狗来源的应用侧门面：多账号会话隔离、扫码登录、歌单同步、取址、发现页与搜索。
/// 主账号仅控制酷狗平台本身，与网易云主账号完全解耦。
/// </summary>
public sealed class KugouSourceService : IDisposable
{
    private const string DefaultPreferredQuality = "320";
    private readonly MusicDatabaseService _database;
    private readonly KugouLibraryService _library;
    private readonly ILogger<KugouSourceService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _playlistSyncGate = new(1, 1);
    private readonly Dictionary<int, AccountContext> _contexts = [];
    private readonly ConcurrentDictionary<string, KugouTrack> _transientTracks = new(StringComparer.OrdinalIgnoreCase);
    private readonly KugouClient _guestClient = new(new KugouSession());

    private KugouAccountStore? _store;
    private int _primaryAccountId;
    private AccountContext? _pendingLogin;
    private string? _pendingQrKey;
    private bool _loaded;

    private sealed class AccountContext
    {
        public required KugouAccount Account { get; init; }
        public required KugouSession Session { get; init; }
        public required KugouClient Client { get; init; }
        public int SourceId { get; set; }
    }

    public KugouSourceService(
        MusicDatabaseService database,
        KugouLibraryService library,
        ILogger<KugouSourceService> logger)
    {
        _database = database;
        _library = library;
        _logger = logger;
    }

    public int SourceId => Primary?.SourceId ?? 0;
    public KugouAccount? Account => Primary?.Account;
    public bool IsLoggedIn => Primary?.Session.IsLoggedIn == true;
    public int PrimaryAccountId => _primaryAccountId;

    public IReadOnlyList<KugouAccount> Accounts
    {
        get { lock (_contexts) return _contexts.Values.Select(c => c.Account).ToList(); }
    }

    private AccountContext? Primary
    {
        get { lock (_contexts) return _contexts.GetValueOrDefault(_primaryAccountId); }
    }

    public int SourceIdOf(int accountId)
    {
        lock (_contexts) return _contexts.GetValueOrDefault(accountId)?.SourceId ?? 0;
    }

    public Task RefreshOnLoadAsync(CancellationToken token = default) => EnsureLoadedAsync(token);

    private async Task EnsureLoadedAsync(CancellationToken token)
    {
        if (_loaded) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            await _database.WhenInitialized.ConfigureAwait(false);
            _store = new KugouAccountStore(_database.GetDbConnection(), App.GetLogger<KugouAccountStore>());
            await _store.EnsurePrimaryAsync().ConfigureAwait(false);
            foreach (var account in await _store.ListAsync().ConfigureAwait(false))
            {
                var ctx = await CreateContextAsync(account).ConfigureAwait(false);
                lock (_contexts) _contexts[account.Id] = ctx;
            }
            var primary = await _store.GetPrimaryAsync().ConfigureAwait(false);
            _primaryAccountId = primary?.Id ?? 0;
            _loaded = true;
        }
        finally { _gate.Release(); }
    }

    private async Task<AccountContext> CreateContextAsync(KugouAccount account)
    {
        var session = new KugouSession(guid: string.IsNullOrWhiteSpace(account.DeviceGuid) ? null : account.DeviceGuid);
        var restored = _store!.UnprotectSession(account);
        if (restored is not null)
            session.Import(restored);
        else
        {
            session.UserId = string.IsNullOrWhiteSpace(account.ProfileUserId) ? "0" : account.ProfileUserId;
            session.Nickname = account.Nickname;
            session.AvatarUrl = account.AvatarUrl;
            session.VipType = account.VipType;
            session.IsVip = account.IsVip;
        }
        var registered = await _database.Sources
            .FindByRefAsync(MusicSourceKind.Kugou, account.Id).ConfigureAwait(false);
        return new AccountContext
        {
            Account = account,
            Session = session,
            Client = new KugouClient(session),
            SourceId = registered?.Id ?? 0,
        };
    }

    public async Task<KugouQrTicket> BeginLoginAsync(CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        _pendingLogin?.Client.Dispose();
        var session = new KugouSession();
        _pendingLogin = new AccountContext
        {
            Account = new KugouAccount { DeviceGuid = session.Guid },
            Session = session,
            Client = new KugouClient(session),
        };
        var ticket = await new KugouQrLogin(_pendingLogin.Client).CreateAsync(token).ConfigureAwait(false);
        _pendingQrKey = ticket.Key;
        return ticket;
    }

    public async Task<KugouQrState> PollLoginAsync(CancellationToken token = default)
    {
        if (_pendingQrKey is not { Length: > 0 } key || _pendingLogin is not { } pending)
            throw new InvalidOperationException("尚未生成酷狗二维码");

        var check = await new KugouQrLogin(pending.Client).CheckAsync(key, token).ConfigureAwait(false);
        if (check.State != KugouQrState.Authorized) return check.State;
        _pendingQrKey = null;

        var profile = await new AccountApi(pending.Client).GetProfileAndVipAsync(token).ConfigureAwait(false);
        var existing = (await _store!.ListAsync().ConfigureAwait(false))
            .FirstOrDefault(a => a.ProfileUserId == profile.UserId);
        var account = existing ?? pending.Account;
        account.ProfileUserId = profile.UserId;
        account.Nickname = profile.Nickname;
        account.AvatarUrl = profile.AvatarUrl ?? "";
        account.VipType = profile.VipType;
        account.IsVip = profile.IsVip;
        account.Enabled = true;
        account.LastValidatedTicks = DateTimeOffset.UtcNow.Ticks;
        if (string.IsNullOrWhiteSpace(account.DeviceGuid))
            account.DeviceGuid = pending.Session.Guid;
        _store.ProtectSession(account, pending.Session.Snapshot());

        bool first;
        lock (_contexts) first = _contexts.Count == 0 || _primaryAccountId == 0;
        if (first) account.IsPrimary = true;
        await _store.SaveAsync(account).ConfigureAwait(false);

        var ctx = await CreateContextAsync(account).ConfigureAwait(false);
        if (ctx.SourceId == 0)
        {
            string name = account.Nickname.Length > 0 ? account.Nickname : "酷狗音乐";
            ctx.SourceId = await _database.Sources
                .RegisterAsync(MusicSourceKind.Kugou, name, account.Id).ConfigureAwait(false);
            _logger.LogInformation("酷狗来源已登记：SourceId={SourceId} 账号={Nick}", ctx.SourceId, account.Nickname);
        }
        else
        {
            await _database.Sources.SetNameAsync(ctx.SourceId, account.Nickname).ConfigureAwait(false);
            await _database.Sources.SetEnabledAsync(ctx.SourceId, true).ConfigureAwait(false);
        }

        lock (_contexts) _contexts[account.Id] = ctx;
        if (first) _primaryAccountId = account.Id;
        pending.Client.Dispose();
        _pendingLogin = null;
        return check.State;
    }

    public async Task SetPrimaryAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        lock (_contexts) if (!_contexts.ContainsKey(accountId)) return;
        await _store!.SetPrimaryAsync(accountId).ConfigureAwait(false);
        _primaryAccountId = accountId;
        lock (_contexts)
        {
            foreach (var ctx in _contexts.Values)
                ctx.Account.IsPrimary = ctx.Account.Id == accountId;
        }
    }

    public async Task<bool> RefreshProfileAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? ctx;
        lock (_contexts) ctx = _contexts.GetValueOrDefault(accountId);
        if (ctx is null || !ctx.Session.IsLoggedIn) return false;

        try
        {
            var profile = await new AccountApi(ctx.Client).GetProfileAndVipAsync(token).ConfigureAwait(false);
            ctx.Account.Nickname = profile.Nickname;
            ctx.Account.AvatarUrl = profile.AvatarUrl ?? ctx.Account.AvatarUrl;
            ctx.Account.IsVip = profile.IsVip;
            ctx.Account.VipType = profile.VipType;
            ctx.Account.LastValidatedTicks = DateTimeOffset.UtcNow.Ticks;
            _store!.ProtectSession(ctx.Account, ctx.Session.Snapshot());
            await _store.SaveAsync(ctx.Account).ConfigureAwait(false);
            if (ctx.SourceId != 0 && !string.IsNullOrWhiteSpace(ctx.Account.Nickname))
                await _database.Sources.SetNameAsync(ctx.SourceId, ctx.Account.Nickname).ConfigureAwait(false);
            return true;
        }
        catch (KugouApiException ex) when (ex.Kind == KugouErrorKind.NotLoggedIn)
        {
            _logger.LogWarning("酷狗账号登录态已失效：AccountId={AccountId}", accountId);
            return false;
        }
    }

    public async Task LogoutAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? ctx;
        lock (_contexts)
        {
            _contexts.Remove(accountId, out ctx);
        }
        if (ctx is null) return;

        ctx.Session.ClearLogin();
        ctx.Account.SessionBlob = null;
        ctx.Account.Enabled = false;
        ctx.Account.IsPrimary = false;
        await _store!.SaveAsync(ctx.Account).ConfigureAwait(false);
        if (ctx.SourceId != 0)
            await _database.Sources.SetEnabledAsync(ctx.SourceId, false).ConfigureAwait(false);
        ctx.Client.Dispose();

        if (_primaryAccountId == accountId)
        {
            _primaryAccountId = 0;
            await _store.EnsurePrimaryAsync().ConfigureAwait(false);
            var next = await _store.GetPrimaryAsync().ConfigureAwait(false);
            _primaryAccountId = next?.Id ?? 0;
            lock (_contexts)
            {
                foreach (var c in _contexts.Values)
                    c.Account.IsPrimary = c.Account.Id == _primaryAccountId;
            }
        }
    }

    /// <summary>同步指定账号的全部酷狗云歌单与曲目。</summary>
    public async Task<int> SyncPlaylistsAsync(int accountId, CancellationToken token = default)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            AccountContext? ctx;
            lock (_contexts) ctx = _contexts.GetValueOrDefault(accountId);
            if (ctx is not { Session.IsLoggedIn: true, SourceId: > 0 })
                return 0;

            var playlists = await new AccountApi(ctx.Client).GetUserPlaylistsAsync(token).ConfigureAwait(false);
            var previous = await _library.GetPlaylistStatesAsync(ctx.SourceId).ConfigureAwait(false);
            var catalog = new CatalogApi(ctx.Client);
            var tracksByPlaylist = new Dictionary<string, IReadOnlyList<KugouTrack>>(StringComparer.Ordinal);

            int failedPlaylists = 0;
            Exception? firstPlaylistError = null;
            foreach (var playlist in playlists)
            {
                token.ThrowIfCancellationRequested();
                if (previous.TryGetValue(playlist.GlobalCollectionId, out var prev) && prev.IsHidden)
                    continue;
                try
                {
                    tracksByPlaylist[playlist.GlobalCollectionId] = await catalog.GetAllPlaylistTracksAsync(playlist, token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (KugouApiException ex) when (ex.Kind == KugouErrorKind.NotLoggedIn) { throw; }
                catch (Exception ex)
                {
                    failedPlaylists++;
                    firstPlaylistError ??= ex;
                    _logger.LogWarning(ex, "拉取酷狗歌单曲目失败：{Playlist} (gcid={Gcid}, expected={Count})",
                        playlist.Name, playlist.GlobalCollectionId, playlist.TrackCount);
                }
            }

            if (playlists.Count > 0 && tracksByPlaylist.Count == 0 && failedPlaylists > 0 && firstPlaylistError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstPlaylistError).Throw();

            return await _library.SyncAsync(ctx.SourceId, playlists, previous, tracksByPlaylist, token,
                reconcileAll: true, saveLocally: false).ConfigureAwait(false);
        }
        finally { _playlistSyncGate.Release(); }
    }

    internal async Task<int> SaveDiscoveryPlaylistLocallyAsync(KugouPlaylist playlist, CancellationToken token)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            var ctx = Primary;
            if (ctx is not { Session.IsLoggedIn: true, SourceId: > 0 })
                throw new InvalidOperationException("酷狗音乐尚未登录");

            var previous = await _library.GetPlaylistStatesAsync(ctx.SourceId).ConfigureAwait(false);
            var tracks = await new CatalogApi(ctx.Client)
                .GetAllPlaylistTracksAsync(playlist, token)
                .ConfigureAwait(false);
            var map = new Dictionary<string, IReadOnlyList<KugouTrack>>(StringComparer.Ordinal)
            {
                [playlist.GlobalCollectionId] = tracks,
            };
            await _library.SyncAsync(ctx.SourceId, [playlist], previous, map, token,
                reconcileAll: false, saveLocally: true).ConfigureAwait(false);
            return ctx.SourceId;
        }
        finally { _playlistSyncGate.Release(); }
    }

    internal async Task<bool> RemovePlaylistLocallyAsync(int sourceId, string remoteId, CancellationToken token)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try { return await _library.HidePlaylistAsync(sourceId, remoteId, token).ConfigureAwait(false); }
        finally { _playlistSyncGate.Release(); }
    }

    internal Task<long> GetLastSyncTicksAsync(int accountId)
    {
        int sourceId = SourceIdOf(accountId);
        return sourceId > 0 ? _library.GetLastSyncTicksAsync(sourceId) : Task.FromResult(0L);
    }

    /// <summary>登记临时曲目（来自全局搜索/首页发现/电台），便于未入库曲目也能实时取址播放与查词。</summary>
    internal Music ProjectTransientTrack(KugouTrack track, int? sourceIdOverride = null)
    {
        int sourceId = sourceIdOverride ?? (SourceId > 0 ? SourceId : -3);
        var music = KugouLibraryService.ProjectTrack(sourceId, track);
        _transientTracks[music.Path] = track;
        return music;
    }

    internal bool TryGetTransientHashes(string path, out (string MixSongId, string Hash128, string? Hash320, string? HashFlac) hashes)
    {
        if (_transientTracks.TryGetValue(path, out var t))
        {
            hashes = (t.MixSongId, t.Hash128, t.Hash320, t.HashFlac);
            return true;
        }
        hashes = default;
        return false;
    }

    internal void RestoreTransientHashes(
        string path, string title, string author, string album, TimeSpan duration, string coverUrl,
        string? mixSongId, string? hash128, string? hash320, string? hashFlac)
    {
        if (_transientTracks.ContainsKey(path)) return;
        _transientTracks[path] = new KugouTrack(
            mixSongId ?? "0",
            title,
            author,
            album,
            duration,
            hash128 ?? "",
            hash320,
            hashFlac,
            coverUrl,
            0);
    }

    internal async Task<KugouTrackInfo?> GetTrackInfoAsync(Music music)
    {
        if (_transientTracks.TryGetValue(music.Path, out var transient))
        {
            return new KugouTrackInfo
            {
                MusicId = music.Id,
                SourceId = music.SourceId,
                MixSongId = transient.MixSongId,
                Hash128 = transient.Hash128,
                Hash320 = transient.Hash320 ?? "",
                HashFlac = transient.HashFlac ?? "",
                CoverUrl = transient.CoverUrl ?? "",
                Privilege = transient.Privilege,
            };
        }
        return await _library.FindTrackInfoAsync(music).ConfigureAwait(false);
    }

    /// <summary>为酷狗曲目实时取址：优先使用酷狗主账号，未登录时回退匿名客户端（仅公开免费流）。</summary>
    public async Task<KugouSongUrl?> ResolveForMusicAsync(Music music, string? qualityOverride = null, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var info = await GetTrackInfoAsync(music).ConfigureAwait(false);
        string? hash128 = info?.Hash128;
        string? hash320 = info?.Hash320;
        string? hashFlac = info?.HashFlac;
        string? mixSongId = info?.MixSongId;

        if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320) && string.IsNullOrWhiteSpace(hashFlac))
        {
            // 若路径末尾本身是 32 位 hex hash（如无 MixSongId 的临时曲目）直接作为 hash128
            string? trackId = KugouLibraryService.ParseTrackId(music.Path);
            if (!string.IsNullOrWhiteSpace(trackId) && trackId.Length == 32)
            {
                hash128 = trackId;
            }
            else if (!string.IsNullOrWhiteSpace(music.Title))
            {
                // 重启后从旧版「最近播放」打开未入库酷狗临时曲目时，按歌名+歌手兜底反查一次 hash
                var fallbackHits = await SearchSongsAsync($"{music.Title} {music.Author}".Trim(), 1, 5, token).ConfigureAwait(false);
                var matched = fallbackHits.FirstOrDefault(t => !string.IsNullOrWhiteSpace(trackId) && string.Equals(t.Id, trackId, StringComparison.OrdinalIgnoreCase))
                    ?? fallbackHits.FirstOrDefault(t => string.Equals(t.Title, music.Title, StringComparison.OrdinalIgnoreCase))
                    ?? fallbackHits.FirstOrDefault();
                if (matched is not null)
                {
                    _transientTracks[music.Path] = matched;
                    hash128 = matched.Hash128;
                    hash320 = matched.Hash320;
                    hashFlac = matched.HashFlac;
                    mixSongId = matched.MixSongId;
                }
            }
            if (string.IsNullOrWhiteSpace(hash128) && string.IsNullOrWhiteSpace(hash320) && string.IsNullOrWhiteSpace(hashFlac))
                return null;
        }

        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        string preferred = !string.IsNullOrWhiteSpace(qualityOverride)
            ? qualityOverride
            : MapPreferredPlaybackQuality();
        return await new PlaybackApi(client).ResolveBestUrlAsync(
            hash128, hash320, hashFlac, mixSongId, preferred, token).ConfigureAwait(false);
    }

    private static string MapPreferredPlaybackQuality()
    {
        string setting = App.Services.GetService<ViewModel.AppViewModel>()?.State.Preferences.General.OnlinePlaybackQuality
            ?? "highest";
        return setting switch
        {
            "highest" or "hires" or "lossless" => "flac",
            "exhigh" or "higher" => "320",
            "standard" => "128",
            _ => DefaultPreferredQuality,
        };
    }

    public async Task<IReadOnlyList<KugouTrack>> SearchSongsAsync(string keyword, int page = 1, int limit = 30, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new CatalogApi(client).SearchSongsAsync(keyword, page: page, pageSize: limit, token: token)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouPlaylist>> SearchPlaylistsAsync(string keyword, int page = 1, int limit = 15, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new CatalogApi(client).SearchPlaylistsAsync(keyword, page: page, pageSize: limit, token: token)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouTrack>> GetPlaylistTracksAsync(string globalCollectionId, int maxTracks = 200, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new CatalogApi(client).GetPlaylistTracksAsync(globalCollectionId, maxTracks, token)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouBanner>> GetBannersAsync(CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new DiscoveryApi(client).GetBannersAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouTrack>> GetDailyRecommendAsync(CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new DiscoveryApi(client).GetDailyRecommendAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouTrack>> GetStyleRadioTracksAsync(CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new DiscoveryApi(client).GetStyleRadioTracksAsync(token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouTrack>> GetRankTracksAsync(int rankId, int limit = 30, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new DiscoveryApi(client).GetRankTracksAsync(rankId, limit, token).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KugouPlaylist>> GetRecommendedPlaylistsAsync(int limit = 10, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new DiscoveryApi(client).GetRecommendedPlaylistsAsync(limit, token).ConfigureAwait(false);
    }

    public async Task<KugouLyricsResult?> GetLyricsAsync(Music music, CancellationToken token = default)
    {
        var info = await GetTrackInfoAsync(music).ConfigureAwait(false);
        if (info is null && Services.Netease.NeteaseCacheMarkers.TryGetKugouCacheId(music.Path, out string cachedId))
        {
            info = await _database.GetDbConnection().FindWithQueryAsync<KugouTrackInfo>(
                "SELECT * FROM KugouTrackInfo WHERE LOWER(MixSongId)=LOWER(?) OR LOWER(Hash128)=LOWER(?) LIMIT 1",
                cachedId, cachedId).ConfigureAwait(false);
        }
        string? hash = !string.IsNullOrWhiteSpace(info?.Hash128) ? info.Hash128 : info?.Hash320;
        var client = Primary is { Session.IsLoggedIn: true } primary ? primary.Client : _guestClient;
        return await new LyricsApi(client).GetLyricsAsync(
            hash,
            music.Title,
            music.Author,
            (int)music.Duration.TotalMilliseconds,
            token).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _pendingLogin?.Client.Dispose();
        _pendingLogin = null;
        lock (_contexts)
        {
            foreach (var ctx in _contexts.Values)
                ctx.Client.Dispose();
            _contexts.Clear();
        }
        _guestClient.Dispose();
        _gate.Dispose();
        _playlistSyncGate.Dispose();
    }
}
