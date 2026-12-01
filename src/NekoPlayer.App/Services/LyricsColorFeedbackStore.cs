using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Helper;

namespace WinUIMusicPlayer.Services;

/// <summary>Local background/color votes. Called by the presentation service on the UI thread.</summary>
public sealed class LyricsColorFeedbackStore(string path, ILogger<LyricsColorFeedbackStore> logger)
{
    private const double SimilarityLimit = 0.035;
    private LyricsColorFeedbackDocument _document = new();
    private bool _validPrimary;
    public bool IsReady { get; private set; }
    public bool CanWrite { get; private set; } = true;

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (IsReady) return;
        try
        {
            _document = await ReadAsync(path, cancellationToken) ?? new();
            _validPrimary = File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            logger.LogWarning("Lyrics color preference file could not be read: {ErrorType}", ex.GetType().Name);
            try
            {
                _document = await ReadAsync(path + ".bak", cancellationToken) ?? new();
                if (File.Exists(path))
                    File.Copy(path, path + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
            }
            catch (Exception backupError) when (backupError is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                CanWrite = false;
                logger.LogError("Lyrics color preferences are read-only after recovery failed: {ErrorType}", backupError.GetType().Name);
            }
        }
        IsReady = true;
    }

    private static async Task<LyricsColorFeedbackDocument?> ReadAsync(string file, CancellationToken cancellationToken)
    {
        if (!File.Exists(file)) return null;
        await using var input = File.OpenRead(file);
        var document = await JsonSerializer.DeserializeAsync(input,
            LyricsColorFeedbackJsonContext.Default.LyricsColorFeedbackDocument, cancellationToken);
        if (document is null || document.Version != 1 || document.Profiles is null)
            throw new InvalidDataException("Unsupported lyrics color preference file");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in document.Profiles)
        {
            if (profile is null || string.IsNullOrEmpty(profile.Id) || !ids.Add(profile.Id) ||
                string.IsNullOrEmpty(profile.Mode) || profile.Backgrounds is not { Length: > 0 and <= 16 } || profile.Votes is null)
                throw new InvalidDataException("Invalid background profile");
            foreach (uint rgb in profile.Backgrounds)
                if (rgb > 0xFFFFFF) throw new InvalidDataException("Invalid background color");
            foreach (var vote in profile.Votes)
                if (vote.Key > 0xFFFFFF || vote.Value is not (-1 or 1))
                    throw new InvalidDataException("Invalid color vote");
        }
        return document;
    }

    private LyricsColorFeedbackProfile? Find(string mode, uint[] background)
    {
        LyricsColorFeedbackProfile? closest = null;
        double nearest = SimilarityLimit;
        foreach (var profile in _document.Profiles)
        {
            if (!string.Equals(mode, profile.Mode, StringComparison.Ordinal)) continue;
            double distance = LyricsColorPalette.FeedbackDistance(background, profile.Backgrounds);
            if (distance > nearest) continue;
            nearest = distance;
            closest = profile;
        }
        return closest;
    }

    internal IReadOnlyDictionary<uint, int>? GetVotes(string mode, uint[] background) => Find(mode, background)?.Votes;

    internal async Task<LyricsColorFeedbackChange> SetVoteAsync(string mode, uint[] background, uint rgb, int vote)
    {
        if (!IsReady || !CanWrite || !LyricsColorPalette.IsApprovedColor(rgb) || vote is not (-1 or 0 or 1))
            throw new InvalidOperationException("Color feedback is unavailable");
        var profile = Find(mode, background);
        bool created = profile is null;
        if (created)
        {
            profile = new() { Mode = mode, Backgrounds = (uint[])background.Clone() };
            _document.Profiles.Add(profile);
        }
        var target = profile!;
        target.Votes.TryGetValue(rgb, out int previous);
        var change = new LyricsColorFeedbackChange(target.Id, rgb, previous);
        SetVote(target, rgb, vote);
        try { await SaveAsync(); }
        catch
        {
            SetVote(target, rgb, previous);
            if (created) _document.Profiles.Remove(target);
            throw;
        }
        return change;
    }

    internal async Task UndoAsync(LyricsColorFeedbackChange change)
    {
        var profile = _document.Profiles.Find(profile => profile.Id == change.ProfileId)
            ?? throw new InvalidOperationException("Feedback profile no longer exists");
        profile.Votes.TryGetValue(change.Rgb, out int previous);
        SetVote(profile, change.Rgb, change.PreviousVote);
        try { await SaveAsync(); }
        catch { SetVote(profile, change.Rgb, previous); throw; }
    }

    internal async Task ResetAsync(string mode, uint[] background)
    {
        var profile = Find(mode, background);
        if (profile is null) return;
        int index = _document.Profiles.IndexOf(profile);
        _document.Profiles.RemoveAt(index);
        try { await SaveAsync(); }
        catch { _document.Profiles.Insert(index, profile); throw; }
    }

    private static void SetVote(LyricsColorFeedbackProfile profile, uint rgb, int vote)
    {
        if (vote == 0) profile.Votes.Remove(rgb);
        else profile.Votes[rgb] = vote;
    }

    private async Task SaveAsync()
    {
        // Capture a private snapshot before off-thread serialization. UI state and the
        // mutable preference document are never enumerated by the writer thread.
        var snapshot = new LyricsColorFeedbackDocument();
        foreach (var profile in _document.Profiles)
            snapshot.Profiles.Add(new() { Id = profile.Id, Mode = profile.Mode,
                Backgrounds = (uint[])profile.Backgrounds.Clone(), Votes = new(profile.Votes) });
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool replace = _validPrimary;
        await Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, LyricsColorFeedbackJsonContext.Default.LyricsColorFeedbackDocument);
                await File.WriteAllBytesAsync(temporary, bytes).ConfigureAwait(false);
                if (replace && File.Exists(path)) File.Replace(temporary, path, path + ".bak");
                else File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        });
        _validPrimary = true;
    }
}
