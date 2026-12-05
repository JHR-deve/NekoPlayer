using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using NekoPlayer.Sources.Netease.Auth;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Netease;

internal sealed record NeteaseCatalogPage(int SourceId, string SourceName, IReadOnlyList<NeteaseTrack> Tracks);
internal readonly record struct NeteasePlaybackAccess(NeteaseAvailability Availability, string? Level,
    long Bitrate, int TrialSeconds);

/// <summary>
/// 网易云来源的应用侧门面：会话生命周期、来源登记、登录流程与业务查询。
/// 协议细节全在 NekoPlayer.Sources.Netease，本类只做持久化与状态编排。
/// </summary>
public sealed class NeteaseSourceService : IDisposable
{
    private const string PlaybackQuality = "exhigh";
    private const string StandardQuality = "standard";
    private readonly MusicDatabaseService _database;
    private readonly NeteaseLibraryService _library;
    private readonly ILogger<NeteaseSourceService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _playlistSyncGate = new(1, 1);

    private NeteaseAccountStore? _store;
    /// <summary>
    /// 每个账号一套独立会话与客户端：Cookie、deviceId、节流桶互不共享，
    /// 一个账号被风控或失效不会污染其他账号。
    /// </summary>
    private readonly Dictionary<int, AccountContext> _contexts = [];
    private int _primaryAccountId;
    private AccountContext? _pendingLogin;
    private string? _pendingQrKey;
    private bool _loaded;

    private sealed class AccountContext
    {
        public required NeteaseAccount Account { get; init; }
        public required NeteaseSession Session { get; init; }
        public required NeteaseClient Client { get; init; }
        public int SourceId { get; set; }
    }

    public NeteaseSourceService(MusicDatabaseService database, NeteaseLibraryService library, ILogger<NeteaseSourceService> logger)
    {
        _database = database;
        _library = library;
        _logger = logger;
    }

    /// <summary>主账号已登记的来源 Id；未登录时为 0。取址与云端写操作都用它。</summary>
    public int SourceId => Primary?.SourceId ?? 0;

    /// <summary>主账号。VIP 权限与云端写操作以它为准。</summary>
    public NeteaseAccount? Account => Primary?.Account;

    public bool IsLoggedIn => Primary?.Session.IsLoggedIn == true;

    /// <summary>全部已登录账号，供来源页展示与切换主账号。</summary>
    public IReadOnlyList<NeteaseAccount> Accounts
    {
        get { lock (_contexts) return _contexts.Values.Select(c => c.Account).ToList(); }
    }

    public int PrimaryAccountId => _primaryAccountId;

    private AccountContext? Primary
    {
        get { lock (_contexts) return _contexts.GetValueOrDefault(_primaryAccountId); }
    }

    /// <summary>某账号对应的来源 Id；未知账号返回 0。</summary>
    public int SourceIdOf(int accountId)
    {
        lock (_contexts) return _contexts.GetValueOrDefault(accountId)?.SourceId ?? 0;
    }

    private async Task EnsureLoadedAsync(CancellationToken token)
    {
        if (_loaded) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            await _database.WhenInitialized.ConfigureAwait(false);
            var connection = _database.GetDbConnection();
            _store = new NeteaseAccountStore(connection, App.GetLogger<NeteaseAccountStore>());
            await _store.EnsurePrimaryAsync().ConfigureAwait(false);
            foreach (var account in await _store.ListAsync().ConfigureAwait(false))
            {
                var context = await CreateContextAsync(account).ConfigureAwait(false);
                lock (_contexts) _contexts[account.Id] = context;
            }
            var primary = await _store.GetPrimaryAsync().ConfigureAwait(false);
            _primaryAccountId = primary?.Id ?? 0;
            _loaded = true;
        }
        finally { _gate.Release(); }
    }

    /// <summary>为账号建立独立会话与客户端，并解析其已登记来源。</summary>
    private async Task<AccountContext> CreateContextAsync(NeteaseAccount account)
    {
        var session = new NeteaseSession();
        if (account.DeviceId.Length > 0) session.DeviceId = account.DeviceId;
        session.ImportCookies(_store!.UnprotectCookies(account));
        session.ProfileUserId = account.ProfileUserId;
        session.Nickname = account.Nickname;
        var registered = await _database.Sources
            .FindByRefAsync(MusicSourceKind.Netease, account.Id).ConfigureAwait(false);
        return new AccountContext
        {
            Account = account,
            Session = session,
            Client = new NeteaseClient(session),
            SourceId = registered?.Id ?? 0,
        };
    }

    private async Task<NeteaseClient> ClientAsync(CancellationToken token)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        return Primary?.Client ?? throw new InvalidOperationException("网易云尚未登录");
    }

    /// <summary>仅加载本地账号状态，不联网。启动期不应主动请求，避免触发风控。</summary>
    public Task RefreshOnLoadAsync(CancellationToken token = default) => EnsureLoadedAsync(token);

    internal async Task<NeteaseWordLyrics?> GetWordLyricsAsync(string songId, NeteaseClient guest, CancellationToken token)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        var client = Primary?.Client ?? guest;
        return await new LyricsApi(client).GetWordLyricsAsync(songId, token).ConfigureAwait(false);
    }

    internal async Task<NeteaseClient> GetDiscoveryClientAsync(NeteaseClient guest, CancellationToken token)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        return Primary is { Session.IsLoggedIn: true } context ? context.Client : guest;
    }

    /// <summary>Read playlist contents into the local library without modifying cloud subscriptions.</summary>
    internal async Task<int> SaveDiscoveryPlaylistLocallyAsync(NeteasePlaylist playlist, CancellationToken token)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(token).ConfigureAwait(false);
            var context = Primary;
            if (context is not { Session.IsLoggedIn: true } || context.SourceId == 0)
                throw new InvalidOperationException("网易云尚未登录");
            await SyncPlaylistsCoreAsync([playlist], null, token, reconcileAll: false,
                expectedSourceId: context.SourceId, accountId: context.Account.Id, saveLocally: true).ConfigureAwait(false);
            return context.SourceId;
        }
        finally { _playlistSyncGate.Release(); }
    }

    internal async Task<bool> RemovePlaylistLocallyAsync(int sourceId, long playlistId, CancellationToken token)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try { return await _library.HidePlaylistAsync(sourceId, playlistId, token).ConfigureAwait(false); }
        finally { _playlistSyncGate.Release(); }
    }

    /// <summary>
    /// 生成登录二维码。始终使用一套全新的待登录会话（独立 deviceId），
    /// 因此新增账号不会覆盖任何已登录账号的凭证。
    /// </summary>
    public async Task<string> BeginLoginAsync(CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        _pendingLogin?.Client.Dispose();
        var session = new NeteaseSession();
        _pendingLogin = new AccountContext
        {
            Account = new NeteaseAccount { DeviceId = session.DeviceId },
            Session = session,
            Client = new NeteaseClient(session),
        };
        _pendingQrKey = await new QrLogin(_pendingLogin.Client).CreateKeyAsync(token).ConfigureAwait(false);
        return QrLogin.BuildLoginUrl(_pendingQrKey);
    }

    /// <summary>
    /// 轮询扫码状态。授权成功后按网易云 userId 认领已有账号（含此前退出登录的），
    /// 否则新建账号；首个账号自动成为主账号。
    /// </summary>
    public async Task<QrLoginState> PollLoginAsync(CancellationToken token = default)
    {
        if (_pendingQrKey is not { Length: > 0 } key || _pendingLogin is not { } pending)
            throw new InvalidOperationException("尚未生成二维码");
        var state = await new QrLogin(pending.Client).CheckAsync(key, token).ConfigureAwait(false);
        if (state != QrLoginState.Authorized) return state;
        _pendingQrKey = null;

        var profile = await new AccountApi(pending.Client).GetProfileAsync(token).ConfigureAwait(false);
        if (profile is null) throw new InvalidOperationException("授权成功但未取得账号信息");

        // 认领：同一网易云账号复用原行与其来源，曲目归属保持不变。
        var existing = (await _store!.ListAsync().ConfigureAwait(false))
            .FirstOrDefault(a => a.ProfileUserId == profile.UserId);
        var account = existing ?? pending.Account;
        account.ProfileUserId = profile.UserId;
        account.Nickname = profile.Nickname;
        account.AvatarUrl = profile.AvatarUrl ?? "";
        account.VipType = profile.VipType;
        account.Enabled = true;
        account.LastValidatedTicks = DateTimeOffset.UtcNow.Ticks;
        if (account.DeviceId.Length == 0) account.DeviceId = pending.Session.DeviceId;
        _store.ProtectCookies(account, pending.Session.ExportCookies());
        bool first = _contexts.Count == 0;
        if (first) account.IsPrimary = true;
        await _store.SaveAsync(account).ConfigureAwait(false);

        var context = await CreateContextAsync(account).ConfigureAwait(false);
        if (context.SourceId == 0)
        {
            string name = account.Nickname.Length > 0 ? account.Nickname : "网易云音乐";
            context.SourceId = await _database.Sources
                .RegisterAsync(MusicSourceKind.Netease, name, account.Id).ConfigureAwait(false);
            _logger.LogInformation("网易云来源已登记：SourceId={SourceId} 账号={Nick}", context.SourceId, account.Nickname);
        }
        else
        {
            await _database.Sources.SetEnabledAsync(context.SourceId, true).ConfigureAwait(false);
        }
        lock (_contexts) _contexts[account.Id] = context;
        if (first) _primaryAccountId = account.Id;
        pending.Client.Dispose();
        _pendingLogin = null;
        return state;
    }

    /// <summary>切换主账号：取址与云端写操作随之改用该账号的权限。</summary>
    public async Task SetPrimaryAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        lock (_contexts) if (!_contexts.ContainsKey(accountId)) return;
        await _store!.SetPrimaryAsync(accountId).ConfigureAwait(false);
        _primaryAccountId = accountId;
        foreach (var context in _contexts.Values) context.Account.IsPrimary = context.Account.Id == accountId;
    }

    /// <summary>拉取主账号信息并落盘。登录态失效时返回 false。</summary>
    public Task<bool> RefreshProfileAsync(CancellationToken token = default) => RefreshProfileAsync(_primaryAccountId, token);

    /// <summary>拉取指定账号信息并落盘，同步更新其来源展示名。</summary>
    public async Task<bool> RefreshProfileAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? context;
        lock (_contexts) context = _contexts.GetValueOrDefault(accountId);
        if (context is null || !context.Session.IsLoggedIn) return false;
        NeteaseProfile? profile;
        try
        {
            profile = await new AccountApi(context.Client).GetProfileAsync(token).ConfigureAwait(false);
        }
        catch (NeteaseApiException ex) when (ex.Kind == NeteaseErrorKind.NotLoggedIn)
        {
            _logger.LogWarning("网易云登录态已失效：账号 {Id}", accountId);
            return false;
        }
        if (profile is null) return false;
        var account = context.Account;
        account.ProfileUserId = profile.UserId;
        account.Nickname = profile.Nickname;
        account.AvatarUrl = profile.AvatarUrl ?? "";
        account.VipType = profile.VipType;
        account.LastValidatedTicks = DateTimeOffset.UtcNow.Ticks;
        await _store!.SaveAsync(account).ConfigureAwait(false);
        if (context.SourceId != 0)
            await _database.Sources.SetNameAsync(context.SourceId, account.Nickname).ConfigureAwait(false);
        return true;
    }

    public Task<IReadOnlyList<NeteasePlaylist>> GetMyPlaylistsAsync(CancellationToken token = default)
        => GetMyPlaylistsAsync(_primaryAccountId, token);

    /// <summary>取指定账号的歌单。各账号用自己的会话，互不影响。</summary>
    public async Task<IReadOnlyList<NeteasePlaylist>> GetMyPlaylistsAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? context;
        lock (_contexts) context = _contexts.GetValueOrDefault(accountId);
        if (context is not { Account.ProfileUserId.Length: > 0 }) return Array.Empty<NeteasePlaylist>();
        return await new AccountApi(context.Client)
            .GetUserPlaylistsAsync(context.Account.ProfileUserId, token: token).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<RoamingTrack>> GetRoamingAsync(RoamingMode mode = RoamingMode.Default,
        CancellationToken token = default) => GetRoamingCoreAsync(mode, token);

    private async Task<IReadOnlyList<RoamingTrack>> GetRoamingCoreAsync(RoamingMode mode, CancellationToken token)
    {
        var client = await ClientAsync(token).ConfigureAwait(false);
        return await new RoamingApi(client).GetBatchAsync(mode, 3, token).ConfigureAwait(false);
    }

    /// <summary>Pin recommendation and metadata reads to the same authenticated account.</summary>
    internal async Task<IReadOnlyList<Music>> GetRadioTracksAsync(int accountId, CancellationToken token)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? context;
        lock (_contexts) context = _contexts.GetValueOrDefault(accountId);
        if (context is not { Session.IsLoggedIn: true, SourceId: > 0 })
            throw new InvalidOperationException("网易云尚未登录");
        var batch = await new RoamingApi(context.Client).GetBatchAsync(token: token).ConfigureAwait(false);
        var ids = batch.Select(row => row.SongId).Distinct().ToArray();
        var tracks = await new CatalogApi(context.Client).GetTracksAsync(ids, token).ConfigureAwait(false);
        // Song-detail responses need not preserve recommendation order.
        var byId = tracks.ToDictionary(track => track.Id);
        List<Music> songs = [];
        foreach (string id in ids)
            if (byId.TryGetValue(id, out var track))
                songs.Add(NeteaseLibraryService.ProjectTrack(context.SourceId, track));
        return songs;
    }

    internal async Task<NeteaseCatalogPage?> SearchCatalogAsync(string keyword, int limit, int offset, CancellationToken token)
    {
        var client = await ClientAsync(token).ConfigureAwait(false);
        int sourceId = SourceId;
        if (!IsLoggedIn || sourceId == 0) return null;
        var tracks = await new CatalogApi(client).SearchSongsAsync(keyword, limit, offset, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        if (!IsLoggedIn || SourceId != sourceId) return null;
        return new(sourceId, Account?.Nickname ?? "", tracks);
    }

    internal async Task<IReadOnlyList<string>> GetCloudPlaylistTrackIdsAsync(NeteasePlaylist playlist, CancellationToken token)
        => await new CatalogApi(await ClientAsync(token)).GetPlaylistTrackIdsAsync(playlist.Id.ToString(CultureInfo.InvariantCulture), token)
            .ConfigureAwait(false);

    internal async Task ChangeCloudPlaylistTrackAsync(int sourceId, long playlistId, long songId, bool add, CancellationToken token)
    {
        var client = await ClientAsync(token).ConfigureAwait(false);
        if (!IsLoggedIn || SourceId == 0)
            throw new InvalidOperationException("网易云来源已退出登录");
        // 云端写操作只允许主账号：其他账号的歌单可浏览可播放，但改动会写到错误的账号下。
        if (sourceId != SourceId)
            throw new NeteasePrimaryAccountRequiredException(Account?.Nickname ?? "");
        var catalog = new CatalogApi(client);
        await (add ? catalog.AddSongToPlaylistAsync(playlistId, songId, token)
            : catalog.RemoveSongFromPlaylistAsync(playlistId, songId, token)).ConfigureAwait(false);
    }

    internal async Task<bool> SyncChangedPlaylistAsync(int sourceId, NeteasePlaylist playlist, string songId,
        CancellationToken token, bool expectedPresent = true)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!IsLoggedIn || SourceId != sourceId) return false;
            await SyncPlaylistsCoreAsync([playlist with { TracksUpdatedAt = 0 }], null, token,
                reconcileAll: false, expectedSourceId: sourceId).ConfigureAwait(false);
            bool present = await _library.ContainsPlaylistSongAsync(sourceId, playlist.Id, songId).ConfigureAwait(false);
            return present == expectedPresent;
        }
        finally { _playlistSyncGate.Release(); }
    }

    internal async Task<Dictionary<string, NeteasePlaybackAccess>> GetPlaybackAccessAsync(int sourceId,
        IReadOnlyList<string> songIds, CancellationToken token)
    {
        var client = await ClientAsync(token).ConfigureAwait(false);
        if (!IsLoggedIn || sourceId == 0 || SourceId != sourceId || songIds.Count == 0) return [];
        var api = new SongApi(client);
        var urls = new Dictionary<string, NeteaseSongUrl>(StringComparer.Ordinal);
        foreach (var url in await api.GetUrlsAsync(songIds, PlaybackQuality, token).ConfigureAwait(false))
            urls.TryAdd(url.SongId, url);

        string[] fallbackIds = songIds.Where(id => !urls.TryGetValue(id, out var url) ||
            url.Availability != NeteaseAvailability.Playable).ToArray();
        if (fallbackIds.Length > 0)
        {
            try
            {
                foreach (var url in await api.GetUrlsAsync(fallbackIds, StandardQuality, token).ConfigureAwait(false))
                    if (IsBetterPlayback(urls.GetValueOrDefault(url.SongId), url)) urls[url.SongId] = url;
            }
            catch (NeteaseApiException)
            {
                // 保留已经确认的整首或试听，标准档探测错误不当成权限不足。
                foreach (string id in fallbackIds)
                    if (urls.TryGetValue(id, out var url) && url.Availability == NeteaseAvailability.Unavailable)
                        urls.Remove(id);
            }
        }
        token.ThrowIfCancellationRequested();
        if (!IsLoggedIn || SourceId != sourceId) return [];
        return urls.ToDictionary(static row => row.Key, static row =>
            new NeteasePlaybackAccess(row.Value.Availability, row.Value.Level, row.Value.Bitrate, row.Value.TrialSeconds),
            StringComparer.Ordinal);
    }

    private static bool IsBetterPlayback(NeteaseSongUrl? current, NeteaseSongUrl candidate) =>
        current is null || candidate.Availability == NeteaseAvailability.Playable
        || (current.Availability == NeteaseAvailability.Unavailable && candidate.Availability == NeteaseAvailability.Trial);

    /// <summary>取址。返回 null 表示接口未给出该曲目的结果。</summary>
    public async Task<NeteaseSongUrl?> ResolveUrlAsync(string songId, string level = PlaybackQuality,
        CancellationToken token = default)
    {
        var client = await ClientAsync(token).ConfigureAwait(false);
        var urls = await new SongApi(client).GetUrlsAsync(new[] { songId }, level, token).ConfigureAwait(false);
        return urls.Count > 0 ? urls[0] : null;
    }

    public async Task<bool> IsSyncDueAsync(TimeSpan interval, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        int sourceId = SourceId;
        if (sourceId == 0 || !IsLoggedIn) return false;
        long elapsed = DateTime.UtcNow.Ticks - await _library.GetLastSyncTicksAsync(sourceId).ConfigureAwait(false);
        return elapsed < 0 || elapsed >= interval.Ticks;
    }

    /// <summary>复用未改动的歌单成员，只请求变更列表和缺少详情的曲目。</summary>
    public Task<int> SyncPlaylistsAsync(IReadOnlyList<NeteasePlaylist> playlists, Action<int, int>? progress,
        CancellationToken token) => SyncPlaylistsAsync(_primaryAccountId, playlists, progress, token);

    /// <summary>同步指定账号的歌单到其自有来源，账号之间互不覆盖。</summary>
    public async Task<int> SyncPlaylistsAsync(int accountId, IReadOnlyList<NeteasePlaylist> playlists,
        Action<int, int>? progress, CancellationToken token)
    {
        await _playlistSyncGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await SyncPlaylistsCoreAsync(playlists, progress, token, reconcileAll: true, accountId: accountId)
                .ConfigureAwait(false);
        }
        finally { _playlistSyncGate.Release(); }
    }

    private async Task<int> SyncPlaylistsCoreAsync(IReadOnlyList<NeteasePlaylist> playlists, Action<int, int>? progress,
        CancellationToken token, bool reconcileAll, int expectedSourceId = 0, int accountId = 0, bool saveLocally = false)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        int targetAccount = accountId != 0 ? accountId : _primaryAccountId;
        AccountContext? context;
        lock (_contexts) context = _contexts.GetValueOrDefault(targetAccount);
        int sourceId = context?.SourceId ?? 0;
        if (context is null || sourceId == 0 || (expectedSourceId != 0 && expectedSourceId != sourceId)
            || !context.Session.IsLoggedIn || context.Account.ProfileUserId.Length == 0)
            throw new InvalidOperationException("网易云尚未登录");
        var client = context.Client;

        var catalog = new CatalogApi(client);
        var previous = await _library.GetPlaylistStatesAsync(sourceId).ConfigureAwait(false);
        Dictionary<long, IReadOnlyList<string>> changed = [];
        HashSet<string> songIds = new(StringComparer.Ordinal);
        int processed = 0;
        foreach (var playlist in playlists)
        {
            token.ThrowIfCancellationRequested();
            bool known = previous.TryGetValue(playlist.Id, out var stored);
            // A local removal is a tombstone, not a cloud unsubscribe. Explicit local saving restores it.
            if (known && stored!.IsHidden && !saveLocally) continue;
            if (playlist.TracksUpdatedAt <= 0 || !known || stored!.IsHidden
                || stored.TracksUpdatedAt != playlist.TracksUpdatedAt || stored.TrackCount != playlist.TrackCount)
            {
                var ids = await catalog.GetPlaylistTrackIdsAsync(playlist.Id.ToString(CultureInfo.InvariantCulture), token)
                    .ConfigureAwait(false);
                changed.Add(playlist.Id, ids);
                songIds.UnionWith(ids);
            }
            progress?.Invoke(++processed, playlists.Count);
        }

        Dictionary<string, int> knownIds = changed.Count > 0
            ? await _library.GetKnownMusicIdsAsync(sourceId).ConfigureAwait(false) : [];
        Dictionary<string, NeteaseTrack> tracks = new(StringComparer.Ordinal);
        foreach (var batch in songIds.Where(id => !knownIds.ContainsKey(id)).Chunk(200))
        {
            var details = await catalog.GetTracksAsync(batch, token).ConfigureAwait(false);
            foreach (var track in details)
                if (songIds.Contains(track.Id)) tracks[track.Id] = track;
        }
        token.ThrowIfCancellationRequested();
        return await _library.SyncAsync(sourceId, playlists, previous, changed, knownIds, tracks, token, reconcileAll, saveLocally)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 为曲库中的网易云曲目取播放地址：按用户设置的「在线播放最高音质」从高到低自动降级，
    /// 遇加密容器或无对应会员权益时逐级退回可用明文档位以保证播放。
    /// </summary>
    public async Task<NeteaseSongUrl?> ResolveForMusicAsync(Music music, string? level = null,
        CancellationToken token = default)
    {
        string? songId = NeteaseLibraryService.ParseSongId(music.Path);
        if (songId is null) return null;

        string requested = !string.IsNullOrWhiteSpace(level) ? level : GetPreferredPlaybackQuality();
        string[] plan = BuildPlaybackQualityPlan(requested);
        NeteaseSongUrl? best = null;

        foreach (string tier in plan)
        {
            NeteaseSongUrl? candidate;
            try
            {
                candidate = await ResolveUrlAsync(songId, tier, token).ConfigureAwait(false);
            }
            catch (NeteaseApiException) when (best is { Availability: NeteaseAvailability.Trial })
            {
                break;
            }
            if (candidate is null) continue;
            if (candidate.Container?.ToLowerInvariant() is "mflac" or "ncm") continue;
            if (candidate is { Availability: NeteaseAvailability.Playable, Url.Length: > 0 })
                return candidate;
            if (IsBetterPlayback(best, candidate))
                best = candidate;
        }

        if (best is null || best.Availability == NeteaseAvailability.Unavailable)
        {
            _logger.LogWarning("网易云曲目不可播: {SongId} code={Code}", songId, best?.Code ?? 0);
            return null;
        }
        return best;
    }

    private static string GetPreferredPlaybackQuality()
        => App.Services.GetService<ViewModel.AppViewModel>()?.State.Preferences.General.OnlinePlaybackQuality
            ?? "highest";

    private static string[] BuildPlaybackQualityPlan(string quality) => quality switch
    {
        "highest" or "hires" => ["hires", "lossless", "exhigh", "standard"],
        "lossless" => ["lossless", "exhigh", "standard"],
        "exhigh" => ["exhigh", "standard"],
        "higher" => ["higher", "standard"],
        "standard" => ["standard"],
        _ => ["exhigh", "standard"],
    };

    // 曲目可来自其他账号歌单，但播放和上报均使用起播时的主账号。
    internal (NeteaseClient Client, string Credential, string SongId)? CapturePlayback(Music music)
    {
        string? songId = NeteaseLibraryService.ParseSongId(music.Path);
        var context = Primary;
        string? credential = context?.Session.GetCookie("MUSIC_U");
        if (songId is null || context is null || string.IsNullOrEmpty(credential)) return null;
        return (context.Client, credential, songId);
    }

    public Task SignOutAsync(CancellationToken token = default) => SignOutAsync(_primaryAccountId, token);

    /// <summary>
    /// 退出指定账号。只清凭证并停用其来源，不注销来源——注销会让已入库曲目变成孤儿。
    /// 退出的是主账号时，自动把主账号移交给另一个仍登录的账号。
    /// </summary>
    public async Task SignOutAsync(int accountId, CancellationToken token = default)
    {
        await EnsureLoadedAsync(token).ConfigureAwait(false);
        AccountContext? context;
        lock (_contexts) context = _contexts.GetValueOrDefault(accountId);
        if (context is null) return;
        context.Session.ClearLogin();
        var account = context.Account;
        account.CookieBlob = null;
        account.Enabled = false;
        account.LastValidatedTicks = 0;
        await _store!.SaveAsync(account).ConfigureAwait(false);
        if (context.SourceId != 0)
            await _database.Sources.SetEnabledAsync(context.SourceId, false).ConfigureAwait(false);
        lock (_contexts) _contexts.Remove(accountId);
        context.Client.Dispose();
        if (_primaryAccountId != accountId) return;
        var next = _contexts.Values.FirstOrDefault(c => c.Session.IsLoggedIn);
        _primaryAccountId = next?.Account.Id ?? 0;
        if (_primaryAccountId != 0) await _store.SetPrimaryAsync(_primaryAccountId).ConfigureAwait(false);
    }

    public void Dispose()
    {
        lock (_contexts)
        {
            foreach (var context in _contexts.Values) context.Client.Dispose();
            _contexts.Clear();
        }
        _pendingLogin?.Client.Dispose();
        _gate.Dispose();
        _playlistSyncGate.Dispose();
    }
}
