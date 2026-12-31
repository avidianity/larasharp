using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Http.RateLimiting;

internal sealed class MemoryThrottleStore : IThrottleStore, ISingleServerOnly
{
    internal const int DefaultMaxEntries = 10_000;

    private readonly TimeProvider time;
    private readonly int maxEntries;
    private readonly ConcurrentDictionary<(string Name, string Caller), Counter> local = new();
    private readonly Lock evictionGate = new();
    private long nextSweep;
    private long accessSequence;

    public MemoryThrottleStore(TimeProvider time, int maxEntries = DefaultMaxEntries)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxEntries, 0);
        this.time = time;
        this.maxEntries = maxEntries;
    }

    public string SingleServerReason => "MemoryThrottleStore keeps HTTP rate-limit counters in process memory.";
    public string SingleServerFix => "Set CACHE_STORE to a shared cache driver or register a shared IThrottleStore. See docs/modules.md#package-directory.";

    internal int TrackedCount => local.Count;

    public ValueTask<(long Count, DateTimeOffset ResetAt)> IncrementAsync(
        string limiter,
        string caller,
        TimeSpan window,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        var now = time.GetUtcNow();
        Sweep(now, window);
        var key = (limiter, caller);
        while (true)
        {
            if (local.Count >= maxEntries && !local.ContainsKey(key))
                EvictIfNeeded(now);

            var sequence = Interlocked.Increment(ref accessSequence);
            var counter = local.GetOrAdd(key, _ => new Counter(now + window, sequence));
            if (counter.TryIncrement(now, window, sequence) is { } result)
                return ValueTask.FromResult(((long)result.Count, result.ResetAt));

            local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
        }
    }

    public ValueTask DecrementAsync(string limiter, string caller, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (local.TryGetValue((limiter, caller), out var counter))
            counter.Decrement(time.GetUtcNow());
        return ValueTask.CompletedTask;
    }

    private void Sweep(DateTimeOffset now, TimeSpan window)
    {
        var scheduled = Interlocked.Read(ref nextSweep);
        if (now.UtcTicks < scheduled ||
            Interlocked.CompareExchange(ref nextSweep, (now + window).UtcTicks, scheduled) != scheduled)
        {
            return;
        }

        EvictExpired(now);
    }

    private void EvictIfNeeded(DateTimeOffset now)
    {
        if (local.Count < maxEntries)
            return;

        lock (evictionGate)
        {
            EvictExpired(now);
            if (local.Count < maxEntries)
                return;

            var targetEntries = maxEntries - Math.Max(1, maxEntries / 8);
            var oldest = local
                .OrderBy(static pair => pair.Value.LastAccessed)
                .ToArray();

            foreach (var (key, counter) in oldest)
            {
                if (local.Count <= targetEntries)
                    break;
                if (counter.TryForceEvict())
                    local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
            }
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var (key, counter) in local)
        {
            if (counter.TryEvict(now))
                local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
        }
    }

    private sealed class Counter(DateTimeOffset resetAt, long initialSequence)
    {
        private readonly Lock gate = new();
        private DateTimeOffset resetAt = resetAt;
        private long lastAccessed = initialSequence;
        private int count;
        private bool evicted;

        public long LastAccessed => Volatile.Read(ref lastAccessed);

        public (int Count, DateTimeOffset ResetAt)? TryIncrement(DateTimeOffset now, TimeSpan window, long sequence)
        {
            Volatile.Write(ref lastAccessed, sequence);
            lock (gate)
            {
                if (evicted)
                    return null;
                if (now >= resetAt)
                {
                    resetAt = now + window;
                    count = 0;
                }

                count++;
                return (count, resetAt);
            }
        }

        public void Decrement(DateTimeOffset now)
        {
            lock (gate)
            {
                if (now < resetAt && count > 0)
                    count--;
            }
        }

        public bool TryEvict(DateTimeOffset now)
        {
            lock (gate)
            {
                if (evicted || now < resetAt)
                    return false;
                evicted = true;
                return true;
            }
        }

        public bool TryForceEvict()
        {
            lock (gate)
            {
                if (evicted)
                    return false;
                evicted = true;
                return true;
            }
        }
    }
}
