namespace NekoPlayer.Sources.Kugou;

/// <summary>
/// 按接口分桶的最小请求间隔，防止短时高频请求触发酷狗限流或风控。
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
        "search" => TimeSpan.FromMilliseconds(500),
        "lyric" => TimeSpan.FromMilliseconds(200),
        "url" => TimeSpan.FromMilliseconds(200),
        "login" => TimeSpan.FromMilliseconds(900),
        "catalog" => TimeSpan.FromMilliseconds(300),
        _ => TimeSpan.FromMilliseconds(120),
    };

    public async Task<T> RunAsync<T>(string bucket, Func<Task<T>> action, CancellationToken token)
    {
        Bucket entry;
        lock (_gate)
        {
            if (!_buckets.TryGetValue(bucket, out var existing))
                _buckets[bucket] = entry = new Bucket();
            else
                entry = existing;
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
