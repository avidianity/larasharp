using Larasharp.Framework.Queue.Contracts;
namespace Larasharp.Framework.Queue.Locks;

/// <summary>Keeps atomics in process memory, for the <c>sync</c> driver and tests.</summary>
/// <param name="time">The clock used for expiry.</param>
public sealed class MemoryAtomicStore(TimeProvider time) : IAtomicStore
{
    private readonly Lock gate = new();
    private readonly Dictionary<string, Entry> entries = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            if (Live(key, now) is not null)
                return Task.FromResult(false);
            entries[key] = new Entry(owner, 0, now + ttl);
            return Task.FromResult(true);
        }
    }

    /// <inheritdoc />
    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            if (entries.TryGetValue(key, out var entry) && entry.Owner == owner)
                entries.Remove(key);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
    {
        lock (gate)
        {
            var now = time.GetUtcNow();
            var entry = Live(key, now) ?? new Entry(null, 0, now + window);
            entries[key] = entry with { Value = entry.Value + 1 };
            return Task.FromResult(new AtomicCount(entry.Value + 1, entry.ExpiresAt));
        }
    }

    /// <inheritdoc />
    public Task ForgetAsync(string key, CancellationToken cancellationToken)
    {
        lock (gate)
            entries.Remove(key);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
    {
        lock (gate)
            entries[key] = new Entry(null, value, time.GetUtcNow() + ttl);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<long?> GetAsync(string key, CancellationToken cancellationToken)
    {
        lock (gate)
            return Task.FromResult(Live(key, time.GetUtcNow())?.Value);
    }

    private Entry? Live(string key, DateTimeOffset now) =>
        entries.TryGetValue(key, out var entry) && entry.ExpiresAt > now ? entry : null;

    private sealed record Entry(string? Owner, long Value, DateTimeOffset ExpiresAt);
}
