using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using WinUIMusicPlayer.Model;

namespace WinUIMusicPlayer.Services.Netease;

/// <summary>Bounded recent recommendations, scoped by account. No disk writes or cloud feedback.</summary>
internal sealed class NeteaseRadioHistory
{
    private const int Capacity = 512;
    private readonly HashSet<string> _seen = new(StringComparer.Ordinal);
    private readonly Queue<string> _recent = new();

    private readonly SemaphoreSlim _gate = new(1, 1);

    // Restarting radio and its prefetch share the same account history.
    internal async Task<IReadOnlyList<Music>> ReadFreshAsync(
        Func<CancellationToken, Task<IReadOnlyList<Music>>> read, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try { return await ReadCoreAsync(read, token); }
        finally { _gate.Release(); }
    }

    private async Task<IReadOnlyList<Music>> ReadCoreAsync(
        Func<CancellationToken, Task<IReadOnlyList<Music>>> read, CancellationToken token)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var rows = await read(token);
            token.ThrowIfCancellationRequested();
            List<Music> fresh = [];
            foreach (var row in rows)
            {
                if (!row.IsPlayable || string.IsNullOrEmpty(row.Path) || !_seen.Add(row.Path)) continue;
                _recent.Enqueue(row.Path);
                fresh.Add(row);
            }
            while (_recent.Count > Capacity) _seen.Remove(_recent.Dequeue());
            if (fresh.Count > 0) return fresh;
        }
        return Array.Empty<Music>();
    }
}
