using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Http.RateLimiting;

internal sealed class MemoryThrottleStore(TimeProvider time) : IThrottleStore, ISingleServerOnly
{
    private readonly ConcurrentDictionary<(string Name, string Caller), Counter> local = new();
    private long nextSweep;

    public string SingleServerReason => "MemoryThrottleStore keeps HTTP rate-limit counters in process memory.";
    public string SingleServerFix => "Set CACHE_STORE=redis with REDIS_CONNECTION, set CACHE_STORE=database with PostgreSQL, or register a shared IThrottleStore.";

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
            var counter = local.GetOrAdd(key, _ => new Counter(now + window));
            if (counter.TryIncrement(now, window) is { } result)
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

        foreach (var (key, counter) in local)
        {
            if (counter.TryEvict(now))
                local.TryRemove(new KeyValuePair<(string, string), Counter>(key, counter));
        }
    }

    private sealed class Counter(DateTimeOffset resetAt)
    {
        private readonly Lock gate = new();
        private DateTimeOffset resetAt = resetAt;
        private int count;
        private bool evicted;

        public (int Count, DateTimeOffset ResetAt)? TryIncrement(DateTimeOffset now, TimeSpan window)
        {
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
    }
}
