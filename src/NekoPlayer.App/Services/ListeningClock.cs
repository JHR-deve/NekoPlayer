using System;
using System.Diagnostics;
using BassPlayerIpc.Shared;

namespace WinUIMusicPlayer.Services;

/// <summary>Accumulates elapsed listening using forward progress from the same engine session and seek.</summary>
internal sealed class ListeningClock(ProgressSnapshot start)
{
    private long _epoch = start.Epoch;
    private long _gaplessToken = start.GaplessToken;
    private long _lastTimestamp = start.Timestamp;
    private ProgressSnapshot? _previous = start;
    public double PlayedMs { get; private set; }
    public double PlayedMediaMs { get; private set; }

    public bool Matches(ProgressSnapshot sample) => _epoch != 0
        ? sample.Epoch == _epoch
        : _gaplessToken != 0 && sample.GaplessToken == _gaplessToken;

    public void ResetSample() => _previous = null;

    public void ResumeFrom(ProgressSnapshot sample)
    {
        _epoch = sample.Epoch;
        _gaplessToken = sample.GaplessToken;
        _lastTimestamp = sample.Timestamp;
        _previous = sample;
    }

    public void Observe(ProgressSnapshot sample)
    {
        if (!Matches(sample) || sample.Timestamp <= _lastTimestamp) return;
        _lastTimestamp = sample.Timestamp;
        if (_epoch == 0) _epoch = sample.Epoch;
        if (_previous is not { } previous)
        {
            _previous = sample;
            return;
        }

        _previous = sample;
        if (!previous.Playing || previous.SeekId != sample.SeekId || sample.CurrentMs <= previous.CurrentMs) return;

        double elapsedMs = Stopwatch.GetElapsedTime(previous.Timestamp, sample.Timestamp).TotalMilliseconds;
        double rate = Math.Max(previous.PlaybackRate, sample.PlaybackRate);
        if (!double.IsFinite(rate) || rate <= 0) return;
        double mediaElapsedMs = (sample.CurrentMs - previous.CurrentMs) / rate;
        if (mediaElapsedMs > elapsedMs + 250) return;

        double playedMs = Math.Min(elapsedMs, mediaElapsedMs);
        PlayedMs += playedMs;
        PlayedMediaMs += playedMs * rate;
    }
}
