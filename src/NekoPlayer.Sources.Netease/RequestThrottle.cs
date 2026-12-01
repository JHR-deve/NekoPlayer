namespace NekoPlayer.Sources.Netease;

/// <summary>
/// 按接口分桶的最小请求间隔。短时高频会触发账号级风控（-460），
/// 且实测可能只封取址接口，因此节流是硬要求而非优化。
/// 同桶串行，桶间互不影响。
/// </summary>
internal sealed class RequestThrottle
{
    private readonly Dictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    private sealed class Bucket
    {
        public readonly SemaphoreSlim Serial = new(1, 1);
        public long LastTick;
    }

    public static TimeSpan IntervalFor(string bucket) => bucket switch
    {
        "search" => TimeSpan.FromMilliseconds(800),
        "lyric" => TimeSpan.FromMilliseconds(250),
        "url" => TimeSpan.FromMilliseconds(200),
        "login" => TimeSpan.FromMilliseconds(1000),
        "playback" => TimeSpan.FromSeconds(1),
        // 歌单同步会连续发几十次详情请求，密集调用是 -460 的主要诱因，这里刻意放慢。
        "catalog" => TimeSpan.FromMilliseconds(400),
        _ => TimeSpan.FromMilliseconds(120),
    };

    public async Task<T> RunAsync<T>(string bucket, Func<Task<T>> action, CancellationToken token)
    {
        Bucket entry;
        lock (_gate)
        {
            if (!_buckets.TryGetValue(bucket, out var existing))
                _buckets[bucket] = entry = new Bucket();
            else entry = existing;
        }
        await entry.Serial.WaitAsync(token).ConfigureAwait(false);
        try
        {
            long interval = (long)IntervalFor(bucket).TotalMilliseconds;
            long elapsed = Environment.TickCount64 - Volatile.Read(ref entry.LastTick);
            if (elapsed < interval)
                await Task.Delay(TimeSpan.FromMilliseconds(interval - elapsed), token).ConfigureAwait(false);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref entry.LastTick, Environment.TickCount64);
            entry.Serial.Release();
        }
    }
}
