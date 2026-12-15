using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;
using WinUIMusicPlayer.Services.Netease;
using WinUIMusicPlayer.Utils;

namespace WinUIMusicPlayer.Services;

public sealed partial class PlaybackCoordinator
{
    private sealed class RadioSession(int accountId, int sourceId, long queueVersion, NeteaseRadioHistory history) : IDisposable
    {
        internal readonly int AccountId = accountId, SourceId = sourceId;
        internal readonly long QueueVersion = queueVersion;
        internal readonly NeteaseRadioHistory History = history;
        internal readonly CancellationTokenSource Lifetime = new();
        internal Task? Refilling;
        internal long RetryAfter;
        public void Dispose() { Lifetime.Cancel(); Lifetime.Dispose(); }
    }
    private RadioSession? _radio;
    private readonly Dictionary<int, NeteaseRadioHistory> _radioHistories = [];

    private bool HasRadioSession
    {
        get
        {
            if (_disposed) return false;
            if (_radio is { } session && OwnsRadioQueue(session)) return true;
            StopRadioSession();
            var queue = state.State.Queue;
            if (queue.RadioAccountId <= 0 || queue.RadioAccountId != netease.PrimaryAccountId || !netease.IsLoggedIn)
                return false;
            _radio = new(queue.RadioAccountId, netease.SourceId, queue.ReplacementVersion,
                GetRadioHistory(queue.RadioAccountId, queue.Sequential));
            return true;
        }
    }
    private bool OwnsRadioQueue(RadioSession session) => !_disposed && ReferenceEquals(_radio, session)
        && session.QueueVersion == state.State.Queue.ReplacementVersion && netease.IsLoggedIn
        && netease.PrimaryAccountId == session.AccountId && netease.SourceId == session.SourceId;

    private NeteaseRadioHistory GetRadioHistory(int accountId, IEnumerable<Music>? restoredQueue = null)
    {
        if (_radioHistories.TryGetValue(accountId, out var history)) return history;
        if (_radioHistories.Count >= 8) _radioHistories.Clear();
        return _radioHistories[accountId] = new(restoredQueue);
    }
    private void StopRadioSession()
    {
        var previous = _radio;
        _radio = null;
        previous?.Dispose();
    }

    /// <summary>Radio follows server recommendation order; normal shuffle/repeat preferences stay unchanged.</summary>
    public async Task<bool> StartRadioAsync(CancellationToken request)
    {
        if (_disposed || !state.CanStartPlayback || !netease.IsLoggedIn) return false;
        bool started = false;
        int accountId = netease.PrimaryAccountId, sourceId = netease.SourceId;
        await RunSelectionAsync(async selection =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(selection, request);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var history = GetRadioHistory(accountId);
                var songs = await history.ReadFreshAsync(token => netease.GetRadioTracksAsync(accountId, token), deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (!netease.IsLoggedIn || netease.PrimaryAccountId != accountId || netease.SourceId != sourceId) return;
                if (songs.Count == 0) { state.RemotePlaybackStatus = ToolUtils.GetString("RadioNoFreshTracks"); return; }
                StopRadioSession();
                state.SetBrowseQueue(new(songs), exactFiles: true, sourceScope: sourceId);
                state.State.Queue.SetRadioAccount(accountId);
                var first = songs[0];
                long entry = state.State.Queue.SequentialEntryIdAt(0);
                SetPending(new(first, entry));
                _failedEntries.Clear();
                BeginVersionIntent(first, entry, exact: true, mayAdvance: true);
                logger.LogInformation("Radio started: {Count} fresh recommendations", songs.Count);
                await PlayCoreAsync(first, entry, selection);
                started = true;
            }
            catch (OperationCanceledException) when (selection.IsCancellationRequested || request.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogWarning("Radio start failed: {ErrorType}", ex.GetType().Name);
                state.RemotePlaybackStatus = ToolUtils.GetString("RadioNoFreshTracks");
            }
        }, null, 0);
        return started;
    }

    /// <summary>Consumes the radio session before ordinary queue wrapping can replay an old batch.</summary>
    internal async Task<bool> TryAdvanceRadioAsync(bool backwards = false)
    {
        var queue = state.State.Queue;
        if (!backwards && queue.ContinueWithRadio && queue.Sequential.Count == 1 && netease.IsLoggedIn &&
            RadioPosition(state.SelectedPlaybackMusic) == 0)
            queue.SetRadioAccount(netease.PrimaryAccountId);
        if (!HasRadioSession) return false;
        var session = _radio!;
        var anchor = state.SelectedPlaybackMusic;
        int position = RadioPosition(anchor);
        if (position < 0) { StopRadioSession(); return false; }
        long entry = state.State.Queue.SequentialEntryIdAt(position);
        await RunSelectionAsync(async token =>
        {
            if (!OwnsRadioQueue(session)) return;
            int next = FindRadioCandidateAfter(RadioPosition(anchor), backwards);
            if (!backwards && next < 0)
            {
                await RefillRadioAsync(session, force: true).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (!OwnsRadioQueue(session)) return;
                next = FindRadioCandidateAfter(RadioPosition(anchor), backwards: false);
            }
            if (next >= 0)
            {
                var music = state.SequentialPlayingList[next];
                long nextEntry = state.State.Queue.SequentialEntryIdAt(next);
                SetPending(new(music, nextEntry));
                BeginVersionIntent(music, nextEntry, exact: true, mayAdvance: !backwards);
                await PlayCoreAsync(music, nextEntry, token);
                while (OwnsRadioQueue(session) && RadioPosition(state.CurrentPlayingMusic) > 30)
                {
                    _failedEntries.Remove(state.State.Queue.SequentialEntryIdAt(0));
                    state.SequentialPlayingList.RemoveAt(0);
                }
                return;
            }
            if (!backwards)
            {
                string status = ToolUtils.GetString("RadioNoFreshTracks");
                player.MusicEnd(completionStatus: status);
                state.RemotePlaybackStatus = status;
                logger.LogInformation("Radio exhausted without wrapping to an old recommendation");
            }
        }, anchor, entry);
        return true;
    }

    private int FindRadioCandidateAfter(int position, bool backwards)
    {
        if (position < 0) return -1;
        var songs = state.SequentialPlayingList;
        int step = backwards ? -1 : 1;
        for (int index = position + step; index >= 0 && index < songs.Count; index += step)
            if (songs[index].IsPlayable && !_failedEntries.Contains(state.State.Queue.SequentialEntryIdAt(index)))
                return index;
        return -1;
    }

    private int RadioPosition(Music? music)
    {
        var songs = state.SequentialPlayingList;
        for (int index = 0; index < songs.Count; index++)
            if (ReferenceEquals(songs[index], music) || music is not null && songs[index].SourceId == music.SourceId
                && string.Equals(songs[index].Path, music.Path, StringComparison.Ordinal)) return index;
        return -1;
    }
    private void PrefetchRadioIfNeeded()
    {
        if (!HasRadioSession) return;
        int position = RadioPosition(state.CurrentPlayingMusic);
        if (position < 0) { StopRadioSession(); return; }
        if (state.SequentialPlayingList.Count - position - 1 <= 1) _ = RefillRadioAsync(_radio!, force: false);
    }
    private Task RefillRadioAsync(RadioSession session, bool force)
    {
        if (!OwnsRadioQueue(session)) return Task.CompletedTask;
        if (session.Refilling is { IsCompleted: false } pending) return pending;
        if (!force && Environment.TickCount64 < session.RetryAfter) return Task.CompletedTask;
        var lifetime = session.Lifetime.Token;
        session.Refilling = tasks.RunAsync(async stopping =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime, stopping);
            deadline.CancelAfter(TimeSpan.FromSeconds(12));
            try
            {
                var songs = await session.History.ReadFreshAsync(token => netease.GetRadioTracksAsync(session.AccountId, token), deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                if (!OwnsRadioQueue(session)) return;
                if (songs.Count == 0) { session.RetryAfter = Environment.TickCount64 + 30000; return; }
                var queue = state.State.Queue;
                queue.InsertNext(queue.Sequential.Count > 0 ? queue.Sequential[^1] : null, songs, session.SourceId, exactFiles: true);
                session.RetryAfter = 0;
                logger.LogInformation("Radio replenished: {Count} fresh recommendations", songs.Count);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested || stopping.IsCancellationRequested) { }
            catch (Exception ex)
            {
                session.RetryAfter = Environment.TickCount64 + 30000;
                logger.LogWarning("Radio refill failed: {ErrorType}", ex.GetType().Name);
            }
        });
        return session.Refilling;
    }
}
