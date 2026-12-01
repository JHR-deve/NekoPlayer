using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using System;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;

namespace WinUIMusicPlayer.Services;

public sealed partial class LyricsPresentationService
{
    private string _feedbackMode = "";
    private uint[] _feedbackBackground = [];
    private uint[] _feedbackAnchor = [];
    private uint? _pinnedFeedbackColor;
    private long _feedbackGeneration;
    private FeedbackUndo? _feedbackUndo;
    private Task _pendingFeedback = Task.CompletedTask;
    private DispatcherQueueTimer? _feedbackPulseTimer;
    private sealed record FeedbackUndo(LyricsColorFeedbackChange Change, uint Rgb, ulong Seed);

    private void ResetFeedbackContext()
    {
        _feedbackGeneration++;
        _feedbackUndo = null;
        _feedbackAnchor = [];
        _pinnedFeedbackColor = null;
        StopFeedbackPulse();
        state.Presentation.LyricsColorFeedbackPulse = 0;
    }

    private void UpdateFeedbackContext(string mode, uint[] background)
    {
        if (_feedbackMode != mode || LyricsColorPalette.FeedbackDistance(
            _feedbackAnchor.Length > 0 ? _feedbackAnchor : _feedbackBackground, background) > 0.035)
            ResetFeedbackContext();
        _feedbackMode = mode;
        _feedbackBackground = background;
    }

    private void PublishFeedbackState()
    {
        var presentation = state.Presentation;
        presentation.CanRateLyricsColor = !_disposed && _started && _feedbackStore.IsReady && _feedbackStore.CanWrite &&
            state.Preferences.IsLyricsAutoColorEnabled && state.Playback.CurrentPlayingMusic is not null && _trackMatch is not null;
        presentation.LyricsColorCandidatesExhausted = _trackMatch?.CandidatesExhausted == true;
        presentation.CanUndoLyricsColorFeedback = _feedbackUndo is not null;
        int vote = 0;
        if (_trackMatch is { } match)
            _feedbackStore.GetVotes(_feedbackMode, _feedbackBackground)?.TryGetValue(match.Rgb, out vote);
        presentation.LyricsColorFeedbackVote = vote;
    }

    public Task LikeColorAsync() => BeginFeedback(1);
    public Task DislikeColorAsync() => BeginFeedback(-1);
    public Task UndoColorFeedbackAsync() => BeginFeedback(0);

    private Task BeginFeedback(int action)
    {
        if (_disposed || !state.Presentation.CanRateLyricsColor || state.Presentation.IsLyricsColorFeedbackBusy) return Task.CompletedTask;
        if (action == -1 && state.Presentation.LyricsColorCandidatesExhausted) return Task.CompletedTask;
        if (action == 0 && _feedbackUndo is null && !state.Presentation.LyricsColorCandidatesExhausted) return Task.CompletedTask;
        _pendingFeedback = ApplyFeedbackAsync(action);
        return _pendingFeedback;
    }

    private async Task ApplyFeedbackAsync(int action)
    {
        state.Presentation.IsLyricsColorFeedbackBusy = true;
        long generation = _feedbackGeneration;
        ulong seed = _trackColorSeed;
        uint rgb = _trackMatch!.Value.Rgb;
        uint[] background = _feedbackBackground;
        string mode = _feedbackMode;
        bool exhausted = state.Presentation.LyricsColorCandidatesExhausted;
        FeedbackUndo? undo = _feedbackUndo;
        _feedbackAnchor = background;
        try
        {
            Task operation;
            Task<LyricsColorFeedbackChange>? recording = null;
            if (exhausted && action != -1)
            {
                operation = _feedbackStore.ResetAsync(mode, background);
                _pinnedFeedbackColor = null;
                _feedbackUndo = null;
                _trackColorSeed = (ulong)Random.Shared.NextInt64();
            }
            else if (action == 0 && undo is not null)
            {
                operation = _feedbackStore.UndoAsync(undo.Change);
                _trackColorSeed = undo.Seed;
                _pinnedFeedbackColor = undo.Change.PreviousVote < 0 ? null : undo.Rgb;
                _feedbackUndo = null;
            }
            else
            {
                int vote = action == 1 && state.Presentation.LyricsColorFeedbackVote == 1 ? 0 : action;
                recording = _feedbackStore.SetVoteAsync(mode, background, rgb, vote);
                operation = recording;
                _pinnedFeedbackColor = action == -1 ? null : rgb;
                if (action == -1) _trackColorSeed = (ulong)Random.Shared.NextInt64();
            }
            // The store updates its in-memory vote before awaiting atomic persistence,
            // so a dislike changes the color immediately instead of waiting for disk I/O.
            SendLyricsSettings();
            await operation;
            if (!_disposed && generation == _feedbackGeneration)
            {
                if (recording is not null) _feedbackUndo = new(await recording, rgb, seed);
                PublishFeedbackState();
                PulseFeedback(action == -1 ? -1 : 1);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Lyrics color feedback could not be saved");
            if (!_disposed && generation == _feedbackGeneration)
            {
                _trackColorSeed = seed;
                _pinnedFeedbackColor = LyricsColorPalette.IsApprovedColor(rgb) ? rgb : null;
                _feedbackUndo = undo;
                SendLyricsSettings();
                PulseFeedback(action == -1 ? -2 : 2);
            }
        }
        finally
        {
            if (!_disposed) state.Presentation.IsLyricsColorFeedbackBusy = false;
        }
    }

    private void PulseFeedback(int pulse)
    {
        state.Presentation.LyricsColorFeedbackPulse = pulse;
        _feedbackPulseTimer ??= CreateFeedbackTimer();
        _feedbackPulseTimer.Stop();
        _feedbackPulseTimer.Start();
    }

    private DispatcherQueueTimer CreateFeedbackTimer()
    {
        var timer = App.MainWindow.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(1000);
        timer.IsRepeating = false;
        timer.Tick += FeedbackPulseExpired;
        return timer;
    }

    private void FeedbackPulseExpired(DispatcherQueueTimer sender, object args)
    {
        if (!_disposed) state.Presentation.LyricsColorFeedbackPulse = 0;
    }

    private void StopFeedbackPulse() => _feedbackPulseTimer?.Stop();

    public async Task StopAsync()
    {
        Dispose();
        await _pendingFeedback;
        if (_feedbackPulseTimer is not null) _feedbackPulseTimer.Tick -= FeedbackPulseExpired;
    }
}
