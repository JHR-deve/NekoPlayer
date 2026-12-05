using Microsoft.Extensions.Logging;
using BassPlayerIpc.Shared;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;
using SQLite;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Model.Stats;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services
{
    /// <summary>
    /// 播放统计系统核心服务：
    /// 1. 记录每次播放会话（开始时间 / 歌曲元数据快照 / 实际收听时长）；
    /// 2. 参考 scrobble 语义，仅把收听时长达到歌曲总时长一定比例的会话写入历史；
    /// 3. 提供时间段内的汇总查询（总时长、曲目数、Top 歌曲 / 歌手 / 专辑、时段分布）。
    /// 历史表只存入达标会话：未达标会话在结算时直接丢弃，不占用存储。
    /// </summary>
    public class PlaybackStatsService : IDisposable
    {
        /// <summary>一次播放至少听过歌曲时长的该比例，才计入统计。</summary>
        public const double QualifiedRatio = 0.5;

        /// <summary>会话结算写入数据库完成后触发（任意线程）。</summary>
        public event Action? StatsUpdated;

        private readonly AppViewModel _appViewModel;
        private readonly MusicDatabaseService _musicDatabaseService;
        private readonly ILogger<PlaybackStatsService> _logger;
        private readonly Lock _sessionLock = new();

        private PlaybackHistory? _currentSession;

        private Music? _currentTrack;
        private ListeningClock? _clock;
        private readonly PlaybackProgressService _progress;
        private readonly NeteaseSourceService _netease;
        private readonly RecentPlaybackStore _recent;
        private readonly ApplicationTasks _tasks;
        private (NeteaseClient Client, string Credential, string SongId)? _reportTarget;
        private Task<bool>? _startReport;
        private Task _pendingReports = Task.CompletedTask;
        private Task _pendingHistory = Task.CompletedTask;
        private readonly HashSet<(NeteaseClient Client, string Credential)> _blockedReporting = [];
        private int _queuedReports;
        private bool _disposed;
        private readonly CancellationTokenSource _reportStopping = new();

        public PlaybackStatsService(AppViewModel appViewModel, MusicDatabaseService musicDatabaseService,
            ILogger<PlaybackStatsService> logger, PlaybackProgressService progress, NeteaseSourceService netease,
            RecentPlaybackStore recent, ApplicationTasks tasks)
        {
            _appViewModel = appViewModel;
            _musicDatabaseService = musicDatabaseService;
            _logger = logger;
            _progress = progress;
            _netease = netease;
            _recent = recent;
            _tasks = tasks;
            _progress.TimelineReset += ResetTimeline;
            _progress.PlaybackSampled += ObserveSample;
        }

        private SQLiteAsyncConnection Db => _musicDatabaseService.GetDbConnection();

        /// <summary>当前正在收听的会话（可能为 null）。</summary>
        public PlaybackHistory? CurrentSession
        {
            get { lock (_sessionLock) return _currentSession; }
        }

        /// <summary>Starts statistics only after the audio engine confirms playback.</summary>
        public void ConfirmPlaybackStarted(Music music, ProgressSnapshot progress, bool resumed = false)
        {
            var startedAt = DateTime.UtcNow;
            lock (_sessionLock)
            {
                if (_disposed) return;
                if (ReferenceEquals(music, _currentTrack) && _clock is { } existing)
                {
                    if (existing.Matches(progress)) return;
                    if (resumed)
                    {
                        existing.ResumeFrom(progress);
                        return;
                    }
                }
                EndSession();
                _currentTrack = music;
                _clock = new ListeningClock(progress);
                _currentSession = new PlaybackHistory
                {
                    MusicId = music.Id,
                    SongIdAtPlay = music.SongId,
                    Title = music.Title,
                    Author = music.Author,
                    Album = music.Album,
                    TotalDurationMs = progress.TotalMs > 0 ? progress.TotalMs : music.Duration.TotalMilliseconds,
                    StartedAt = startedAt,
                };
                _reportTarget = _netease.CapturePlayback(music);
                if (_reportTarget is { } target) _startReport = EnqueueReport(target, seconds: null);
            }
            _ = _tasks.RunCommittedAsync(async () =>
            {
                await _recent.RecordAsync(music, startedAt);
                await RecordPlaybackStartAsync(music);
            });
        }

        private async Task RecordPlaybackStartAsync(Music music)
        {
            if (music.Id <= 0) return;
            try
            {
                if (await Db.ExecuteAsync("UPDATE Music SET PlayCount=PlayCount+1 WHERE Id=?", music.Id) == 1)
                    App.MainWindow.DispatcherQueue.TryEnqueue(() => { if (_appViewModel.CanPublishState) music.PlayCount++; });
            }
            catch (Exception ex) { _logger.LogError(ex, "记录播放次数失败"); }
        }

        public void FlushSession()
        {
            _progress.SampleCurrentPlayback();
            lock (_sessionLock) EndSession();
        }

        private void EndSession()
        {
            if (_currentSession is not { } session) return;
            double playedMediaMs = _clock?.PlayedMediaMs ?? 0;
            bool isOnlineTrack = _currentTrack is { Path.Length: > 0 } track &&
                (NeteaseLibraryService.IsNeteasePath(track.Path) || KugouLibraryService.IsKugouPath(track.Path));
            _currentSession = null;
            _currentTrack = null;
            _clock = null;
            session.EndedAt = DateTime.UtcNow;
            if (_reportTarget is { } target && _startReport is { } start && session.DurationPlayedMs >= 1000)
                EnqueueReport(target, (long)(session.DurationPlayedMs / 1000), start);
            _reportTarget = null;
            _startReport = null;
            // 已入库曲目以及首页推荐/搜索/漫游等临时网易云与酷狗曲目均纳入本地统计。
            if (session.MusicId > 0 || (isOnlineTrack && !string.IsNullOrWhiteSpace(session.Title)))
            {
                var previous = _pendingHistory;
                _pendingHistory = Task.Run(async () =>
                {
                    await previous.ConfigureAwait(false);
                    await PersistSessionAsync(session, playedMediaMs).ConfigureAwait(false);
                    try { StatsUpdated?.Invoke(); }
                    catch (Exception ex) { _logger.LogError(ex, "通知统计更新失败"); }
                });
            }
        }

        private Task<bool>? EnqueueReport((NeteaseClient Client, string Credential, string SongId) target,
            long? seconds, Task<bool>? started = null)
        {
            if (_blockedReporting.Contains((target.Client, target.Credential))) return null;
            if (_queuedReports >= 32)
            {
                _logger.LogWarning("网易云上报队列已满，本次事件未同步");
                return null;
            }

            _queuedReports++;
            var previous = _pendingReports;
            var next = Task.Run(() => ReportAfterAsync(previous, target, seconds, started));
            _pendingReports = next;
            return next;
        }

        private async Task<bool> ReportAfterAsync(Task previous,
            (NeteaseClient Client, string Credential, string SongId) target, long? seconds, Task<bool>? started)
        {
            try
            {
                await previous.ConfigureAwait(false);
                if (started is not null && !await started.ConfigureAwait(false)) return false;
                lock (_sessionLock)
                    if (_blockedReporting.Contains((target.Client, target.Credential))) return false;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_reportStopping.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                timeout.Token.ThrowIfCancellationRequested();
                bool accepted = await PlaybackApi.ReportAsync(target.Client, target.SongId, seconds, target.Credential, timeout.Token)
                    .ConfigureAwait(false);
                if (accepted)
                    _logger.LogInformation("网易云播放事件已接收: SongId={SongId}, Stage={Stage}, Seconds={Seconds}",
                        target.SongId, seconds.HasValue ? "end" : "start", seconds);
                return accepted;
            }
            catch (NeteaseApiException ex)
            {
                if (ex.Kind is NeteaseErrorKind.RiskControl or NeteaseErrorKind.RateLimited or NeteaseErrorKind.NotLoggedIn)
                {
                    lock (_sessionLock) _blockedReporting.Add((target.Client, target.Credential));
                    _logger.LogWarning("网易云拒绝播放上报，暂停此账号的后续上报: Kind={Kind}, Code={Code}", ex.Kind, ex.Code);
                }
                else _logger.LogWarning("网易云播放上报失败: Kind={Kind}, Code={Code}", ex.Kind, ex.Code);
                return false;
            }
            catch (Exception ex)
            {
                // An uncertain delivery is never replayed.
                _logger.LogWarning("网易云播放上报未确认: {ErrorType}", ex.GetType().Name);
                return false;
            }
            finally { lock (_sessionLock) _queuedReports--; }
        }

        private void ResetTimeline()
        {
            lock (_sessionLock) _clock?.ResetSample();
        }

        private void ObserveSample(ProgressSnapshot sample)
        {
            lock (_sessionLock)
            {
                if (_currentSession is not { } session || _clock is not { } clock || !clock.Matches(sample)) return;
                clock.Observe(sample);
                session.DurationPlayedMs = clock.PlayedMs;
                if (sample.TotalMs > 0) session.TotalDurationMs = sample.TotalMs;
            }
        }

        public async Task CompleteAsync()
        {
            _reportStopping.CancelAfter(TimeSpan.FromSeconds(15));
            FlushSession();
            Task reports, history;
            lock (_sessionLock) { reports = _pendingReports; history = _pendingHistory; }
            await Task.WhenAll(reports, history);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _progress.PlaybackSampled -= ObserveSample;
            _progress.TimelineReset -= ResetTimeline;
            _reportStopping.Cancel();
            _reportStopping.Dispose();
        }

        private async Task PersistSessionAsync(PlaybackHistory session, double playedMediaMs)
        {
            try
            {
                if (session.TotalDurationMs <= 0 || playedMediaMs < session.TotalDurationMs * QualifiedRatio)
                {
                    _logger.LogInformation("播放会话未达标不入库: MusicId={MusicId}, 收听={PlayedMs:0}ms, 总时长={TotalMs:0}ms, 会话={SessionSec:0}s",
                        session.MusicId, session.DurationPlayedMs, session.TotalDurationMs,
                        (session.EndedAt - session.StartedAt).TotalSeconds);
                    return;
                }

                _logger.LogInformation("播放会话达标入库: MusicId={MusicId}, 收听={PlayedMs:0}ms, 总时长={TotalMs:0}ms",
                    session.MusicId, session.DurationPlayedMs, session.TotalDurationMs);
                await Db.InsertAsync(session);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "记录播放会话失败: {Message}", ex.Message);
            }
        }

        /// <summary>
        /// 统计页数据快照：SQL 聚合一次生成总时长、曲目数、Top 歌曲 / 歌手 / 专辑与时段分布。
        /// 所有聚合下推数据库，避免把历史表整表物化到内存。
        /// 汇总 / 活跃天数 / 小时分布 / 每日分布由同一次按 (本地日期, 小时) 分组扫描聚合得到，
        /// 避免对同一范围做多遍重复扫描。
        /// </summary>
        public async Task<StatsSnapshot> GetStatsSnapshotAsync(
            DateTime startUtc, DateTime endUtc, int songLimit = 10, int artistLimit = 5, int albumLimit = 5, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long startTicks = startUtc.ToUniversalTime().Ticks;
            long endTicks = endUtc.ToUniversalTime().Ticks;

            var snapshot = new StatsSnapshot();

            var rows = await Db.QueryAsync<SqlDayHourRow>(
                "SELECT " +
                "strftime('%Y-%m-%d', datetime((StartedAt / 10000000) - 62135596800, 'unixepoch', 'localtime')) AS Day, " +
                "CAST(strftime('%H', datetime((StartedAt / 10000000) - 62135596800, 'unixepoch', 'localtime')) AS INTEGER) AS Hour, " +
                "COUNT(*) AS Cnt, " +
                "SUM(DurationPlayedMs) AS Ms " +
                "FROM PlaybackHistory WHERE StartedAt >= ? AND StartedAt <= ? " +
                "GROUP BY Day, Hour",
                startTicks, endTicks);
            cancellationToken.ThrowIfCancellationRequested();

            int tracks = 0;
            double ms = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                tracks += r.Cnt;
                ms += r.Ms;
                if (r.Hour is >= 0 and < 24) snapshot.HourlyCounts[r.Hour] += r.Cnt;
                if (DateTime.TryParseExact(r.Day, "yyyy-MM-dd", null,
                        System.Globalization.DateTimeStyles.None, out var day))
                {
                    if (snapshot.DailyCounts.TryGetValue(day, out var existing))
                    {
                        snapshot.DailyCounts[day] = existing + r.Cnt;
                    }
                    else
                    {
                        snapshot.DailyCounts[day] = r.Cnt;
                    }
                }
            }
            snapshot.TracksPlayedCount = tracks;
            snapshot.ActiveDaysCount = snapshot.DailyCounts.Count;
            snapshot.TotalListeningSeconds = ms / 1000.0;

            snapshot.TopSongs = await BuildTopSongsAsync(startTicks, endTicks, songLimit, cancellationToken);
            snapshot.TopArtists = await BuildTopArtistsAsync(startTicks, endTicks, artistLimit, cancellationToken);
            snapshot.TopAlbums = await BuildTopAlbumsAsync(startTicks, endTicks, albumLimit, cancellationToken);

            return snapshot;
        }

        /// <summary>
        /// 按本地日期聚合会话数（热度图用，可独立于统计时间范围查询）。
        /// </summary>
        public async Task<Dictionary<DateTime, int>> GetDailyCountsAsync(DateTime startUtc, DateTime endUtc, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long startTicks = startUtc.ToUniversalTime().Ticks;
            long endTicks = endUtc.ToUniversalTime().Ticks;

            var result = new Dictionary<DateTime, int>();
            var days = await Db.QueryAsync<SqlDayRow>(
                "SELECT strftime('%Y-%m-%d', datetime((StartedAt / 10000000) - 62135596800, 'unixepoch', 'localtime')) AS Day, " +
                "COUNT(*) AS Cnt FROM PlaybackHistory WHERE StartedAt >= ? AND StartedAt <= ? GROUP BY Day",
                startTicks, endTicks);
            cancellationToken.ThrowIfCancellationRequested();
            for (int i = 0; i < days.Count; i++)
            {
                var d = days[i];
                if (DateTime.TryParseExact(d.Day, "yyyy-MM-dd", null,
                        System.Globalization.DateTimeStyles.None, out var day))
                {
                    result[day] = d.Cnt;
                }
            }
            return result;
        }

        private async Task<List<SongPlayStat>> BuildTopSongsAsync(long startTicks, long endTicks, int topLimit, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await Db.QueryAsync<SqlSongRow>(
                "SELECT COALESCE(Title, '') AS Title, COALESCE(Author, '') AS Artist, COALESCE(MAX(Album), '') AS Album, " +
                "MAX(MusicId) AS MusicId, COUNT(*) AS PlayCount, SUM(DurationPlayedMs) AS Ms " +
                "FROM PlaybackHistory WHERE StartedAt >= ? AND StartedAt <= ? " +
                "GROUP BY COALESCE(NULLIF((SELECT SongId FROM Music WHERE Id=PlaybackHistory.MusicId),0),NULLIF(SongIdAtPlay,0),-MusicId), " +
                "CASE WHEN MusicId=0 THEN Title END, CASE WHEN MusicId=0 THEN Author END, CASE WHEN MusicId=0 THEN Album END " +
                "ORDER BY PlayCount DESC, Ms DESC LIMIT ?",
                startTicks, endTicks, topLimit);
            cancellationToken.ThrowIfCancellationRequested();

            var result = new List<SongPlayStat>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                result.Add(new SongPlayStat
                {
                    Title = r.Title,
                    Artist = r.Artist,
                    Album = r.Album,
                    MusicId = r.MusicId,
                    PlayCount = r.PlayCount,
                    TotalDurationSeconds = r.Ms / 1000.0,
                });
            }
            return result;
        }

        private async Task<List<ArtistPlayStat>> BuildTopArtistsAsync(long startTicks, long endTicks, int topLimit, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await Db.QueryAsync<SqlArtistRow>(
                "SELECT COALESCE(Author, '') AS Artist, MAX(MusicId) AS MusicId, COUNT(*) AS PlayCount, " +
                "SUM(DurationPlayedMs) AS Ms " +
                "FROM PlaybackHistory WHERE StartedAt >= ? AND StartedAt <= ? " +
                "GROUP BY Artist ORDER BY PlayCount DESC, Ms DESC LIMIT ?",
                startTicks, endTicks, topLimit);
            cancellationToken.ThrowIfCancellationRequested();

            var result = new List<ArtistPlayStat>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                result.Add(new ArtistPlayStat
                {
                    Artist = r.Artist,
                    MusicId = r.MusicId,
                    PlayCount = r.PlayCount,
                    TotalDurationSeconds = r.Ms / 1000.0,
                });
            }
            return result;
        }

        private async Task<List<AlbumPlayStat>> BuildTopAlbumsAsync(long startTicks, long endTicks, int topLimit, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rows = await Db.QueryAsync<SqlAlbumRow>(
                "SELECT COALESCE(Album, '') AS Album, MAX(MusicId) AS MusicId, COUNT(*) AS PlayCount, " +
                "SUM(DurationPlayedMs) AS Ms " +
                "FROM PlaybackHistory WHERE StartedAt >= ? AND StartedAt <= ? " +
                "GROUP BY Album ORDER BY PlayCount DESC, Ms DESC LIMIT ?",
                startTicks, endTicks, topLimit);
            cancellationToken.ThrowIfCancellationRequested();

            var result = new List<AlbumPlayStat>(rows.Count);
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                result.Add(new AlbumPlayStat
                {
                    Album = r.Album,
                    MusicId = r.MusicId,
                    PlayCount = r.PlayCount,
                    TotalDurationSeconds = r.Ms / 1000.0,
                });
            }
            return result;
        }

        private sealed class SqlDayHourRow
        {
            public string Day { get; set; } = string.Empty;
            public int Hour { get; set; }
            public int Cnt { get; set; }
            public double Ms { get; set; }
        }

        private sealed class SqlDayRow
        {
            public string Day { get; set; } = string.Empty;
            public int Cnt { get; set; }
        }

        private sealed class SqlSongRow
        {
            public string Title { get; set; } = string.Empty;
            public string Artist { get; set; } = string.Empty;
            public string Album { get; set; } = string.Empty;
            public int MusicId { get; set; }
            public int PlayCount { get; set; }
            public double Ms { get; set; }
        }

        private sealed class SqlArtistRow
        {
            public string Artist { get; set; } = string.Empty;
            public int MusicId { get; set; }
            public int PlayCount { get; set; }
            public double Ms { get; set; }
        }

        private sealed class SqlAlbumRow
        {
            public string Album { get; set; } = string.Empty;
            public int MusicId { get; set; }
            public int PlayCount { get; set; }
            public double Ms { get; set; }
        }
    }
}
