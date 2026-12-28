using Larasharp.Framework.Foundation.Isolation;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Foundation;

internal sealed class ExceptionThrottleTracker(TimeProvider time)
{
    private const int MaxBuckets = 4096;
    private readonly ConcurrentDictionary<string, ThrottleBucket> buckets = new(StringComparer.Ordinal);
    private readonly Lock pruneGate = new();
    private long accessSequence;

    public bool ShouldAllow(Exception exception, ExceptionThrottle policy)
    {
        if (policy.Lottery is { } lottery)
            return lottery.Choose();

        var key = IsolationFlow.ReportKey(exception, policy.Key ?? exception.GetType().FullName ?? exception.GetType().Name);
        var now = time.GetUtcNow();
        if (buckets.TryGetValue(key, out var existing))
            return existing.TryAcquire(now, policy.Window, policy.MaxAttempts, NextSequence());

        return AcquireNewBucket(key, now, policy.Window, policy.MaxAttempts);
    }

    private bool AcquireNewBucket(string key, DateTimeOffset now, TimeSpan window, int maxAttempts)
    {
        lock (pruneGate)
        {
            if (buckets.TryGetValue(key, out var existing))
                return existing.TryAcquire(now, window, maxAttempts, NextSequence());

            if (buckets.Count >= MaxBuckets)
            {
                EvictExpired(now);
                if (buckets.Count >= MaxBuckets)
                    EvictOldest();
            }

            var sequence = NextSequence();
            var bucket = new ThrottleBucket(now, window, sequence);
            buckets[key] = bucket;

            return bucket.TryAcquire(now, window, maxAttempts, sequence);
        }
    }

    private long NextSequence() => Interlocked.Increment(ref accessSequence);

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var (key, bucket) in buckets)
        {
            if (bucket.IsExpired(now))
                buckets.TryRemove(new KeyValuePair<string, ThrottleBucket>(key, bucket));
        }
    }

    private void EvictOldest()
    {
        KeyValuePair<string, ThrottleBucket>? oldest = null;
        var oldestSequence = long.MaxValue;
        foreach (var pair in buckets)
        {
            var seen = pair.Value.LastAccessed;
            if (seen < oldestSequence)
            {
                oldestSequence = seen;
                oldest = pair;
            }
        }

        if (oldest is { } candidate)
            buckets.TryRemove(candidate);
    }

    private sealed class ThrottleBucket(DateTimeOffset start, TimeSpan window, long initialSequence)
    {
        private readonly Lock gate = new();
        private DateTimeOffset windowStart = start;
        private TimeSpan lastWindow = window;
        private int count;
        private long lastAccessed = initialSequence;

        public long LastAccessed => Volatile.Read(ref lastAccessed);

        public bool TryAcquire(DateTimeOffset now, TimeSpan currentWindow, int maxAttempts, long sequence)
        {
            Volatile.Write(ref lastAccessed, sequence);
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
