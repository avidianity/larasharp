using System.Collections.Concurrent;

namespace Larasharp.Framework.Foundation;

internal sealed class ExceptionThrottleTracker(TimeProvider time)
{
    private const int MaxBuckets = 4096;
    private readonly ConcurrentDictionary<string, ThrottleBucket> buckets = new(StringComparer.Ordinal);
    private readonly Lock pruneGate = new();

    public bool ShouldAllow(Exception exception, ExceptionThrottle policy)
    {
        if (policy.Lottery is { } lottery)
            return lottery.Choose();

        var key = policy.Key ?? exception.GetType().FullName ?? exception.GetType().Name;
        var now = time.GetUtcNow();
        if (buckets.TryGetValue(key, out var existing))
            return existing.TryAcquire(now, policy.Window, policy.MaxAttempts);

        return AcquireNewBucket(key, now, policy.Window, policy.MaxAttempts);
    }

    private bool AcquireNewBucket(string key, DateTimeOffset now, TimeSpan window, int maxAttempts)
    {
        lock (pruneGate)
        {
            if (buckets.TryGetValue(key, out var existing))
                return existing.TryAcquire(now, window, maxAttempts);

            if (buckets.Count >= MaxBuckets)
                EvictExpired(now);

            var bucket = new ThrottleBucket(now, window);
            if (buckets.Count < MaxBuckets)
                buckets[key] = bucket;

            return bucket.TryAcquire(now, window, maxAttempts);
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var (key, bucket) in buckets)
        {
            if (bucket.IsExpired(now))
                buckets.TryRemove(new KeyValuePair<string, ThrottleBucket>(key, bucket));
        }
    }

    private sealed class ThrottleBucket(DateTimeOffset start, TimeSpan window)
    {
        private readonly Lock gate = new();
        private DateTimeOffset windowStart = start;
        private TimeSpan lastWindow = window;
        private int count;

        public bool TryAcquire(DateTimeOffset now, TimeSpan currentWindow, int maxAttempts)
        {
            lock (gate)
            {
                if (now - windowStart >= currentWindow)
                {
                    windowStart = now;
                    lastWindow = currentWindow;
                    count = 0;
                }

                if (count >= maxAttempts)
                    return false;

                count++;
                return true;
            }
        }

        public bool IsExpired(DateTimeOffset now)
        {
            lock (gate)
            {
                return now - windowStart >= lastWindow;
            }
        }
    }
}
