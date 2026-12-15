using BassPlayerIpc.Shared;
using CommunityToolkit.WinUI;
using Microsoft.Extensions.Logging;
using NekoPlayer.Sources.Kugou;
using NekoPlayer.Sources.Kugou.Api;
using NekoPlayer.Sources.Netease;
using NekoPlayer.Sources.Netease.Api;
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Kugou;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Services.WebDav;
using WinUIMusicPlayer.Utils;
using WinUIMusicPlayer.ViewModel;

namespace WinUIMusicPlayer.Services;

/// <summary>远程播放控制与供数生命周期。会话身份隔离迟到状态，显式意图独立于实际缓冲状态。</summary>
public sealed class RemotePlaybackService(WebDavLibraryService library, WebDavTransport transport, RemoteAudioCache cache,
    NeteaseSourceService netease, KugouSourceService kugou, AppViewModel state, ILogger<RemotePlaybackService> logger)
{
    private static readonly BufferPolicy OnlineStreamBuffer = new()
    {
        InitialMs = 5000,
        ResumeMs = 6000,
        CapacityMs = 20000,
    };

    private readonly StreamingClient _client = new();
    private readonly SemaphoreSlim _switch = new(1, 1);
    private readonly SemaphoreSlim _control = new(1, 1);
    private readonly object _gate = new();
    private CancellationTokenSource? _sessionCancel;
    private WebDavPlaybackBridge? _bridge;
    private Task _monitor = Task.CompletedTask;
    private Guid _sessionId;
    private long _generation, _sessionGeneration, _intentVersion, _seekId;
    private long _failedPositionMs, _startPositionMs;
    private bool _intent = true, _active, _needsRestart, _holdFailedProgress;
    private bool _canResumePosition = true, _retainInterruptedTrack, _resumingInterruptedTrack;
    private Snapshot? _snapshot;
    private Music? _music;
    private sealed record Snapshot(ProgressSnapshot Progress);
    public event Action? Ended;
    public event Action<Music, ProgressSnapshot, bool>? PlaybackStarted;
    public event Action<Music, long, bool>? Failed;
    public bool IsActive { get { lock (_gate) return _active; } }
    public bool WantsPlay { get { lock (_gate) return _intent; } }
    public bool NeedsStart { get { lock (_gate) return !_active || _needsRestart; } }
    public ProgressSnapshot? GetProgress()
    {
        lock (_gate) return _active || _holdFailedProgress
            ? _snapshot?.Progress ?? new ProgressSnapshot(0, -_generation, _failedPositionMs, 0, Stopwatch.GetTimestamp(), false)
            : null;
    }

    public long BeginSelection(Music music, bool resumeInterrupted = false, long restartPositionMs = 0)
    {
        lock (_gate)
        {
            _resumingInterruptedTrack = resumeInterrupted && _needsRestart && ReferenceEquals(_music, music);
            _startPositionMs = _resumingInterruptedTrack && _canResumePosition ? _failedPositionMs : restartPositionMs;
            _canResumePosition = true;
            _retainInterruptedTrack = false;
            long totalMs = _resumingInterruptedTrack ? _snapshot?.Progress.TotalMs ?? (long)music.Duration.TotalMilliseconds
                : (long)music.Duration.TotalMilliseconds;
            _failedPositionMs = 0;
            _active = true;
            _needsRestart = false;
            _holdFailedProgress = false;
            _intent = true;
            _intentVersion++;
            long generation = ++_generation;
            _snapshot = _startPositionMs > 0
                ? new(new ProgressSnapshot(0, -generation, _startPositionMs, Math.Max(0, totalMs),
                    Stopwatch.GetTimestamp(), false)) : null;
            return generation;
        }
    }
    public async Task PlayAsync(Music music, long generation, CancellationToken token)
    {
        await _switch.WaitAsync(token);
        try
        {
            await StopSessionCoreAsync();
            token.ThrowIfCancellationRequested();
            long startPositionMs;
            lock (_gate)
            {
                if (generation != _generation) return;
                _music = music;
                startPositionMs = _startPositionMs;
            }
            var kind = PlaybackRoute.KindOf(music);
            bool isOnlineStream = kind is MusicSourceKind.Netease or MusicSourceKind.Kugou;
            var (source, expectFullTrack) = kind switch
            {
                MusicSourceKind.Netease => await ResolveNeteaseSourceAsync(music, generation, token),
                MusicSourceKind.Kugou => await ResolveKugouSourceAsync(music, generation, token),
                _ => (await ResolveWebDavSourceAsync(music, token), false),
            };
            token.ThrowIfCancellationRequested();
            bool current;
            lock (_gate) current = generation == _generation;
            if (!current) { await StopSessionCoreAsync(); return; }
            // 成功准备后由会话独立监控，新的选曲探活不会先取消正在播放的会话。
            lock (_gate) _sessionCancel = new CancellationTokenSource();
            _sessionGeneration = generation;
            _sessionId = Guid.NewGuid();
            if (isOnlineStream)
                logger.LogInformation("在线来源准备播放: Kind={Kind}, TrackId={MusicId}, Generation={Generation}, SessionId={SessionId}, StartMs={StartMs}, InitialBufferMs={InitialBufferMs}, ResumeBufferMs={ResumeBufferMs}, BufferCapacityMs={BufferCapacityMs}",
                    kind, music.Id, generation, _sessionId, startPositionMs, source.Buffer.InitialMs,
                    source.Buffer.ResumeMs, source.Buffer.CapacityMs);
            var reply = await _client.PrepareAsync(source, _sessionId, startPositionMs, token);
            if (!reply.Accepted) throw new WebDavException(reply.Error ?? "PlaybackFailed");
            token.ThrowIfCancellationRequested();
            lock (_gate) current = generation == _generation;
            if (!current) { await StopSessionCoreAsync(); return; }
            await SetIntentAsync(null).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            _monitor = MonitorAsync(music, _sessionId, generation, isOnlineStream, expectFullTrack, _sessionCancel.Token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { await StopSessionCoreAsync(); }
        catch (Exception ex)
        {
            if (NeteaseLibraryService.IsNeteasePath(music.Path) || KugouLibraryService.IsKugouPath(music.Path))
                logger.LogWarning("在线播放准备失败: TrackId={MusicId}, Generation={Generation}, ErrorType={ErrorType}",
                    music.Id, generation, ex.GetType().Name);
            var failure = _bridge?.SourceFailure;
            await StopSessionCoreAsync();
            ReportFailure(failure?.Code ?? (ex is WebDavException dav ? dav.Code : "PlaybackFailed"), generation, music, failure?.SourceUnavailable == true);
        }
        finally { _switch.Release(); }
    }
    private async Task<(PlaybackSource Source, bool ExpectFullTrack)> ResolveNeteaseSourceAsync(Music music, long generation,
        CancellationToken token)
    {
        // 每次新建或恢复会话都走现签，避免继续使用已失效的 CDN 地址。
        long started = Stopwatch.GetTimestamp();
        NeteaseSongUrl? resolved;
        try { resolved = await netease.ResolveForMusicAsync(music, token: token); }
        catch (NeteaseApiException ex)
        {
            logger.LogWarning("网易云取址失败: TrackId={MusicId}, Generation={Generation}, Kind={Kind}, Code={Code}, ElapsedMs={ElapsedMs}",
                music.Id, generation, ex.Kind, ex.Code, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }

        logger.LogInformation("网易云取址结果: TrackId={MusicId}, Generation={Generation}, Availability={Availability}, Bytes={Bytes}, ElapsedMs={ElapsedMs}",
            music.Id, generation, resolved?.Availability ?? NeteaseAvailability.Unavailable,
            resolved?.SizeBytes, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (resolved?.Url is not { Length: > 0 } location) throw new WebDavException("SourceUnavailable");
        var source = new PlaybackSource
        {
            Kind = PlaybackSourceKind.Http,
            ResourceId = music.Path,
            Location = location,
            ContentLength = resolved.SizeBytes > 0 ? resolved.SizeBytes : -1,
            Buffer = OnlineStreamBuffer,
        };
        return (source, resolved.Availability == NeteaseAvailability.Playable);
    }

    private async Task<(PlaybackSource Source, bool ExpectFullTrack)> ResolveKugouSourceAsync(Music music, long generation,
        CancellationToken token)
    {
        long started = Stopwatch.GetTimestamp();
        KugouSongUrl? resolved;
        try { resolved = await kugou.ResolveForMusicAsync(music, token: token); }
        catch (KugouApiException ex)
        {
            logger.LogWarning("酷狗取址失败: TrackId={MusicId}, Generation={Generation}, Kind={Kind}, Code={Code}, ElapsedMs={ElapsedMs}",
                music.Id, generation, ex.Kind, ex.Code, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }

        logger.LogInformation("酷狗取址结果: TrackId={MusicId}, Generation={Generation}, Availability={Availability}, Quality={Quality}, Bytes={Bytes}, ElapsedMs={ElapsedMs}",
            music.Id, generation, resolved?.Availability ?? KugouAvailability.Unavailable,
            resolved?.Quality, resolved?.SizeBytes, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (resolved?.Url is not { Length: > 0 } location)
        {
            if (resolved?.Availability == KugouAvailability.Trial)
                throw new WebDavException("KugouVipRequired");
            throw new WebDavException("KugouTrackUnavailable");
        }
        var source = new PlaybackSource
        {
            Kind = PlaybackSourceKind.Http,
            ResourceId = music.Path,
            Location = location,
            FileExtension = string.IsNullOrWhiteSpace(resolved.Extension) ? ".mp3" : "." + resolved.Extension.TrimStart('.'),
            ContentLength = resolved.SizeBytes > 0 ? resolved.SizeBytes : -1,
            CanSeek = true,
            Buffer = OnlineStreamBuffer,
        };
        return (source, resolved.Availability == KugouAvailability.Playable);
    }

    private async Task<PlaybackSource> ResolveWebDavSourceAsync(Music music, CancellationToken token)
    {
        var (source, track) = await library.ResolveAsync(music);
        token.ThrowIfCancellationRequested();
        // 完整缓存从租约读取，不要求网络或 PasswordVault；连接仅在缺失字节时建立。
        var session = new RemoteReadSession(transport, () => library.Connect(source), WebDavLibraryService.ToEntry(track), cache, music.Path);
        _bridge = new WebDavPlaybackBridge(session);
        if (!session.HasCompleteCache && library.IsSourceOffline(source.Id) &&
            !await library.EnsureAvailableAsync(source, token)) throw new WebDavException("SourceUnavailable");
        _bridge.SetPlaying(false);
        _bridge.Start();
        return new PlaybackSource
        {
            Kind = PlaybackSourceKind.Http,
            ResourceId = music.Path,
            Location = _bridge.Location,
            FileExtension = System.IO.Path.GetExtension(track.Href),
            ContentLength = track.Length,
            ETag = track.ETag,
            CanSeek = track.Length > 0,
        };
    }

    public async Task SetIntentAsync(bool? playing)
    {
        long generation;
        Music? music;
        lock (_gate)
        {
            if (!_active) return;
            if (playing.HasValue) { _intent = playing.Value; _intentVersion++; }
            if (_needsRestart) return;
            generation = _generation;
            music = _music;
        }
        await _control.WaitAsync();
        try
        {
            while (true)
            {
                Guid id = _sessionId;
                if (id == Guid.Empty || _sessionCancel?.IsCancellationRequested != false) return;
                bool intent; long version;
                lock (_gate)
                {
                    if (generation != _generation || generation != _sessionGeneration) return;
                    intent = _intent;
                    version = _intentVersion;
                }
                var response = intent ? await _client.PlayAsync(id, _sessionCancel.Token) : await _client.PauseAsync(id, _sessionCancel.Token);
                if (!response.Accepted) return;
                _bridge?.SetPlaying(intent && response.Phase == StreamPhase.Playing);
                lock (_gate) { if (version == _intentVersion) return; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (music is not null) ReportFailure("PlaybackFailed", generation, music); }
        finally { _control.Release(); }
    }
    public async Task SeekAsync(long milliseconds)
    {
        Guid id = _sessionId;
        if (id == Guid.Empty || _sessionCancel?.IsCancellationRequested != false) return;
        long seekId = Interlocked.Increment(ref _seekId);
        state.BeginProgressSeek(milliseconds, seekId);
        try
        {
            var response = await _client.SeekAsync(id, milliseconds, seekId, _sessionCancel.Token);
            if (!response.Accepted) state.CancelProgressSeek(seekId);
        }
        catch { state.CancelProgressSeek(seekId); }
    }
    private async Task MonitorAsync(Music music, Guid id, long generation, bool isNetease, bool expectFullTrack,
        CancellationToken token)
    {
        long catalogueDurationMs = (long)music.Duration.TotalMilliseconds;
        bool started = false;
        StreamPhase? previous = null;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
            do
            {
                // 源端读取失败可能先于解码器耗尽缓冲；不等播放器超时才恢复队列。
                if (_bridge?.SourceFailure is { } failure)
                {
                    ReportFailure(failure.Code, generation, music, failure.SourceUnavailable);
                    return;
                }
                var reply = await _client.StatusAsync(id, token);
                if (_bridge?.SourceFailure is { } failureAfterStatus)
                {
                    ReportFailure(failureAfterStatus.Code, generation, music, failureAfterStatus.SourceUnavailable);
                    return;
                }
                if (!reply.Accepted || reply.SessionId != id) throw new WebDavException("PlaybackFailed");
                bool endedEarly;
                lock (_gate)
                {
                    if (generation != _generation) return;
                    if (isNetease)
                    {
                        _canResumePosition = reply.CanSeek;
                        // 已经听到的网易云歌曲断流时保留当前条目，播放按钮可原位重试。
                        if (reply.Phase == StreamPhase.Playing) _retainInterruptedTrack = true;
                    }
                    long positionMs = reply.PositionMs;
                    // 流结束或失败时，保留同一次定位里最后一个有效位置。
                    if (reply.Phase is StreamPhase.Ended or StreamPhase.Failed && _snapshot is { } lastProgress &&
                        lastProgress.Progress.SeekId == reply.SeekId)
                        positionMs = Math.Max(positionMs, lastProgress.Progress.CurrentMs);
                    long durationMs = reply.DurationMs ?? _snapshot?.Progress.TotalMs ?? 0;
                    long expectedDurationMs = durationMs > 0 ? durationMs : catalogueDurationMs;
                    // 某些解复用器把 HTTP 提前关闭报告为 EOF。仅完整曲目使用时长判定，给编码 padding 留余量。
                    endedEarly = expectFullTrack && reply.Phase == StreamPhase.Ended
                        && positionMs < expectedDurationMs - 3000;
                    _snapshot = new(new ProgressSnapshot(0, -generation, positionMs, durationMs,
                        Stopwatch.GetTimestamp(), reply.Phase == StreamPhase.Playing, reply.SeekId,
                        double.IsFinite(reply.PlaybackRate) ? Math.Clamp(reply.PlaybackRate, 0.25, 5) : 1));
                }
                if (isNetease && (reply.Phase != previous || endedEarly))
                    logger.LogInformation("网易云播放状态: TrackId={MusicId}, Generation={Generation}, Phase={Phase}, PositionMs={PositionMs}, DurationMs={DurationMs}, BufferedMs={BufferedMs}, CanSeek={CanSeek}, EngineError={EngineError}",
                        music.Id, generation, reply.Phase, reply.PositionMs, reply.DurationMs, reply.BufferedMs, reply.CanSeek, reply.Error);
                if (endedEarly)
                {
                    ReportFailure("PrematureEnd", generation, music);
                    return;
                }
                // Duration may arrive while the stream stays in Buffering; its timer is stopped then.
                if (reply.DurationMs is > 0)
                    App.MainWindow.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (token.IsCancellationRequested || generation != _generation || !state.CanPublishState) return;
                        if (state.ProgressSliderMax != reply.DurationMs.Value / 1000.0)
                            state.UpdateProgressTimerUI();
                    });
                _bridge?.SetPlaying(reply.Phase == StreamPhase.Playing);
                if (reply.Phase != previous)
                {
                    previous = reply.Phase;
                    await App.MainWindow.DispatcherQueue.EnqueueAsync(() =>
                    {
                        if (token.IsCancellationRequested || generation != _generation || !state.CanPublishState) return;
                        state.IsPlaying = reply.Phase == StreamPhase.Playing;
                        state.RemotePlaybackStatus = ToolUtils.GetString("WebDav" + reply.Phase);
                        if (reply.DurationMs is > 0) music.Duration = TimeSpan.FromMilliseconds(reply.DurationMs.Value);
                        if (state.IsPlaying)
                        {
                            if (!started)
                            {
                                started = true;
                                if (GetProgress() is { } confirmed) PlaybackStarted?.Invoke(music, confirmed, _resumingInterruptedTrack);
                            }
                            state.StartProgressTimer();
                        }
                        else state.StopProgressTimer();
                        state.UpdateProgressTimerUI();
                        if (reply.Phase == StreamPhase.Ended)
                        {
                            lock (_gate) { _intent = false; _needsRestart = true; }
                            Ended?.Invoke();
                        }
                    });
                }
                if (reply.Phase is StreamPhase.Failed)
                {
                    var readFailure = _bridge?.SourceFailure;
                    ReportFailure(readFailure?.Code ?? _bridge?.Error ?? reply.Error ?? "PlaybackFailed",
                        generation, music, readFailure?.SourceUnavailable == true);
                    return;
                }
                if (reply.Phase is StreamPhase.Ended or StreamPhase.Stopped) return;
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (isNetease)
                logger.LogWarning("网易云播放状态读取失败: TrackId={MusicId}, Generation={Generation}, ErrorType={ErrorType}",
                    music.Id, generation, ex.GetType().Name);
            ReportFailure("PlaybackFailed", generation, music);
        }
    }
    private void ReportFailure(string code, long generation, Music music, bool sourceUnavailable = false)
    {
        bool advance;
        long intentVersion, position, duration;
        lock (_gate)
        {
            if (generation != _generation || _needsRestart) return;
            advance = _intent && !_retainInterruptedTrack;
            intentVersion = _intentVersion;
            // 准备阶段再次失败时尚无新快照，仍保留上次断流位置供下次重试。
            position = _failedPositionMs = Math.Max(0, _snapshot?.Progress.CurrentMs ?? _startPositionMs);
            duration = _snapshot?.Progress.TotalMs ?? 0;
            if (_snapshot is { } last)
                _snapshot = new(last.Progress with { Playing = false, Timestamp = Stopwatch.GetTimestamp() });
            _intent = false;
            _needsRestart = true;
        }
        if (sourceUnavailable) library.ReportSourceFailure(music.SourceId);
        logger.LogWarning("Remote playback failed: {Code}, SourceId={SourceId}, MusicId={MusicId}, Generation={Generation}, PositionMs={PositionMs}, DurationMs={DurationMs}",
            code, music.SourceId, music.Id, generation, position, duration);
        App.MainWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (generation != _generation || !state.CanPublishState) return;
            state.IsPlaying = false;
            state.StopProgressTimer();
            state.RemotePlaybackStatus = ToolUtils.GetString("WebDavFailed");
            state.UpdateProgressTimerUI();
            state.State.Shell.InfoBarTitle = ToolUtils.GetString("Error");
            state.State.Shell.InfoBarMessage = WebDavText.Error(code);
            state.State.Shell.InfoBarIsOpen = true;
            // 错误入队后用户仍可能暂停；恢复不能覆盖更晚的显式意图。
            bool shouldAdvance;
            lock (_gate) shouldAdvance = advance && intentVersion == _intentVersion;
            Failed?.Invoke(music, generation, shouldAdvance);
        });
    }
    public Task StopAsync() => StopAsync(preserveFailedProgress: false);

    public Task StopAsync(bool preserveFailedProgress)
    {
        long generation;
        lock (_gate)
        {
            if (preserveFailedProgress && _music is not null)
            {
                _failedPositionMs = Math.Max(_failedPositionMs, _snapshot?.Progress.CurrentMs ?? 0);
                _needsRestart = true;
                _holdFailedProgress = true;
                if (_snapshot is { } last)
                    _snapshot = new(last.Progress with { Playing = false, Timestamp = Stopwatch.GetTimestamp() });
            }
            else
            {
                _failedPositionMs = 0;
                _needsRestart = false;
                _holdFailedProgress = false;
                _snapshot = null;
            }
            generation = ++_generation;
            _intent = false;
            _sessionCancel?.Cancel();
        }
        // 先同步记录停止意图，磁盘 Flush 和会话清理留在后台；迟到的停止不能覆盖新选曲。
        return Task.Run(() => StopCoreAsync(generation));
    }
    private async Task StopCoreAsync(long generation)
    {
        await _switch.WaitAsync();
        try
        {
            lock (_gate) { if (generation != _generation) return; }
            await StopSessionCoreAsync();
            lock (_gate)
            {
                if (generation == _generation)
                {
                    _active = false;
                    if (!_holdFailedProgress) _snapshot = null;
                }
            }
        }
        finally { _switch.Release(); }
    }
    private async Task StopSessionCoreAsync()
    {
        lock (_gate) _sessionCancel?.Cancel();
        await _monitor;
        _monitor = Task.CompletedTask;
        await _control.WaitAsync();
        try
        {
            if (_sessionId != Guid.Empty)
            {
                try { await _client.StopAsync(_sessionId); }
                catch (Exception) { logger.LogWarning("Remote playback stop was not acknowledged"); }
            }
            _sessionId = Guid.Empty;
            try { if (_bridge is not null) await _bridge.DisposeAsync(); }
            catch (Exception) { logger.LogWarning("Remote playback cleanup failed"); }
            finally
            {
                _bridge = null;
                await _client.DisconnectAsync().ConfigureAwait(false);
                lock (_gate)
                {
                    _sessionCancel?.Dispose();
                    _sessionCancel = null;
                }
            }
        }
        finally { _control.Release(); }
    }
}
