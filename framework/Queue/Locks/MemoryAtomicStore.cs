using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Contracts;

namespace Larasharp.Framework.Queue.Locks;

/// <summary>Keeps atomics in process memory, for the <c>sync</c> driver and tests.</summary>
/// <param name="time">The clock used for expiry.</param>
public sealed class MemoryAtomicStore(TimeProvider time) : IAtomicStore, ISingleServerOnly
{
    private const int MinimumSweepThreshold = 64;
    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private DateTimeOffset nextExpiry = DateTimeOffset.MaxValue;

    public string SingleServerReason => "MemoryAtomicStore keeps job locks, scheduler locks, rate limits, and restart signals in process memory.";
    public string SingleServerFix => "Configure REDIS_CONNECTION, configure PostgreSQL (DB_CONNECTION=pgsql), or register a shared IAtomicStore.";

    internal int Count
    {
        get
        {
            lock (gate)
                return entries.Count;
        }
    }

    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (Live(key, now) is not null)
                return Task.FromResult(false);
            Write(key, new Entry(owner, 0, now + ttl), now);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (entries.TryGetValue(key, out var entry) && (entry.ExpiresAt <= now || entry.Owner == owner))
                entries.Remove(key);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var now = time.GetUtcNow();
            var entry = Live(key, now) ?? new Entry(null, 0, now + window);
            var updated = entry with { Value = entry.Value + 1 };
            Write(key, updated, now);
            return Task.FromResult(new AtomicCount(updated.Value, updated.ExpiresAt));
        }
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            entries.Remove(key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(ttl, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var now = time.GetUtcNow();
            Write(key, new Entry(null, value, now + ttl), now);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<long?> GetAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(Live(key, time.GetUtcNow())?.Value);
    }

    /// <inheritdoc />
    public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
            return Task.FromResult(Live(key, time.GetUtcNow()) is { } entry ? new AtomicCount(entry.Value, entry.ExpiresAt) : null);
    }

    /// <inheritdoc />
    public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (gate)
        {
            var removed = 0;
            var earliest = DateTimeOffset.MaxValue;
            foreach (var pair in entries.ToArray())
            {
                if (pair.Value.ExpiresAt <= before)
                {
                    entries.Remove(pair.Key);
                    removed++;
                }
                else if (pair.Value.ExpiresAt < earliest)
                {
                    earliest = pair.Value.ExpiresAt;
                }
            }
            nextExpiry = earliest;
            return Task.FromResult(removed);
        }
    }

    private Entry? Live(string key, DateTimeOffset now)
    {
        if (!entries.TryGetValue(key, out var entry))
            return null;
        if (entry.ExpiresAt > now)
            return entry;
        entries.Remove(key);
        return null;
    }

    private void Write(string key, Entry entry, DateTimeOffset now)
    {
        entries[key] = entry;
        if (entry.ExpiresAt < nextExpiry)
            nextExpiry = entry.ExpiresAt;
        if (entries.Count < MinimumSweepThreshold || now < nextExpiry)
            return;
        var earliest = DateTimeOffset.MaxValue;
        foreach (var pair in entries.ToArray())
        {
            if (pair.Value.ExpiresAt <= now)
                entries.Remove(pair.Key);
            else if (pair.Value.ExpiresAt < earliest)
                earliest = pair.Value.ExpiresAt;
        }
        nextExpiry = earliest;
    }

    private sealed record Entry(string? Owner, long Value, DateTimeOffset ExpiresAt);
}
