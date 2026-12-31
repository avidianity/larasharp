using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Http.Idempotency;

internal sealed class MemoryIdempotencyClaimStore(
    TimeProvider time,
    TimeSpan lifetime,
    int maxEntries = 10_000,
    long maxTotalBodyBytes = 64 * 1024 * 1024) : IIdempotencyClaimStore, ISingleServerOnly
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly Lock evictionGate = new();
    private long nextSweep;
    private long totalBodyBytes;
    private long sequence;

    public string SingleServerReason => "MemoryIdempotencyClaimStore keeps HTTP idempotency claims and cached responses in process memory.";
    public string SingleServerFix => "Set CACHE_STORE to a shared cache driver or register a shared IIdempotencyClaimStore. See docs/modules.md#package-directory.";

    internal int TrackedCount => entries.Count;
    internal long TrackedBodyBytes => Interlocked.Read(ref totalBodyBytes);

    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        Sweep();
        var candidate = new Entry(fingerprint, Interlocked.Increment(ref sequence));
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entries.Count >= maxEntries && !entries.ContainsKey(key))
                EvictIfNeeded(excludeKey: null);

            var entry = entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(entry, candidate))
                return new IdempotencyOwner(key, fingerprint, candidate.Token);

            if (entry.Expired(time.GetUtcNow()))
            {
                RemoveEntry(key, entry);
                continue;
            }

            if (!string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal))
                return new IdempotencyMismatch();

            var response = await entry.Result.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (response is not null)
                return new IdempotencyReplay(response);
        }
    }

    public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token)
        {
            var bodyBytes = response.Body.Length;
            if (bodyBytes > maxTotalBodyBytes)
            {
                entry.ExpireAt(time.GetUtcNow() + lifetime);
                return Task.CompletedTask;
            }

            entry.Complete(response, time.GetUtcNow() + lifetime, bodyBytes);
            Interlocked.Add(ref totalBodyBytes, bodyBytes);
            EvictIfNeeded(owner.Key);
        }
        return Task.CompletedTask;
    }

    public Task AbandonAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token)
            entry.ExpireAt(time.GetUtcNow() + lifetime);
        return Task.CompletedTask;
    }

    public Task ReleaseAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token)
            RemoveEntry(owner.Key, entry);

        return Task.CompletedTask;
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        var scheduled = Interlocked.Read(ref nextSweep);
        if (now.UtcTicks < scheduled ||
            Interlocked.CompareExchange(ref nextSweep, now.AddMinutes(1).UtcTicks, scheduled) != scheduled)
        {
            return;
        }

        EvictExpired(now);
    }

    private void EvictIfNeeded(string? excludeKey)
    {
        var maxCount = excludeKey is null ? maxEntries - 1 : maxEntries;
        if (entries.Count <= maxCount && Interlocked.Read(ref totalBodyBytes) <= maxTotalBodyBytes)
            return;

        lock (evictionGate)
        {
            EvictExpired(time.GetUtcNow());
            if (entries.Count <= maxCount && Interlocked.Read(ref totalBodyBytes) <= maxTotalBodyBytes)
                return;

            var targetEntries = entries.Count > maxCount
                ? maxEntries - Math.Max(1, maxEntries / 8)
                : maxEntries;
            var oldest = entries
                .Where(pair => !string.Equals(pair.Key, excludeKey, StringComparison.Ordinal) && pair.Value.IsSettled)
                .OrderBy(pair => pair.Value.Order)
                .ToArray();

            foreach (var (key, entry) in oldest)
            {
                if (entries.Count <= targetEntries && Interlocked.Read(ref totalBodyBytes) <= maxTotalBodyBytes)
                    break;
                RemoveEntry(key, entry);
            }
        }
    }

    private void EvictExpired(DateTimeOffset now)
    {
        foreach (var (key, entry) in entries)
        {
            if (entry.Expired(now))
                RemoveEntry(key, entry);
        }
    }

    private void RemoveEntry(string key, Entry entry)
    {
        if (!entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
            return;
        var reclaimed = entry.TakeBodyBytes();
        if (reclaimed > 0)
            Interlocked.Add(ref totalBodyBytes, -reclaimed);
        entry.Result.TrySetResult(null);
    }

    private sealed class Entry(string fingerprint, long order)
    {
        private long expiresTicks = long.MaxValue;
        private long bodyBytes;

        public Guid Token { get; } = Guid.NewGuid();
        public string Fingerprint { get; } = fingerprint;
        public long Order { get; } = order;
        public TaskCompletionSource<StoredResponse?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsSettled => Interlocked.Read(ref expiresTicks) < long.MaxValue;

        public bool Expired(DateTimeOffset now) => now.UtcTicks >= Interlocked.Read(ref expiresTicks);

        public void ExpireAt(DateTimeOffset deadline) => Interlocked.Exchange(ref expiresTicks, deadline.UtcTicks);

        public void Complete(StoredResponse response, DateTimeOffset deadline, long bytes)
        {
            Interlocked.Exchange(ref bodyBytes, bytes);
            ExpireAt(deadline);
            Result.TrySetResult(response);
        }

        public long TakeBodyBytes() => Interlocked.Exchange(ref bodyBytes, 0);
    }
}
