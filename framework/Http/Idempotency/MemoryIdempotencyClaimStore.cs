using Larasharp.Framework.Http.Contracts;
using System.Collections.Concurrent;

namespace Larasharp.Framework.Http.Idempotency;

internal sealed class MemoryIdempotencyClaimStore(TimeProvider time, TimeSpan lifetime) : IIdempotencyClaimStore
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private long nextSweep;

    internal int TrackedCount => entries.Count;

    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        Sweep();
        var candidate = new Entry(fingerprint);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(entry, candidate))
                return new IdempotencyOwner(key, fingerprint, candidate.Token);

            if (entry.Expired(time.GetUtcNow()))
            {
                if (entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
                    entry.Result.TrySetResult(null);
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
            entry.Complete(response, time.GetUtcNow() + lifetime);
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
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token
            && entries.TryRemove(new KeyValuePair<string, Entry>(owner.Key, entry)))
        {
            entry.Result.TrySetResult(null);
        }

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

        foreach (var (key, entry) in entries)
        {
            if (entry.Expired(now) && entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
                entry.Result.TrySetResult(null);
        }
    }

    private sealed class Entry(string fingerprint)
    {
        private long expiresTicks = long.MaxValue;
        public Guid Token { get; } = Guid.NewGuid();
        public string Fingerprint { get; } = fingerprint;
        public TaskCompletionSource<StoredResponse?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Expired(DateTimeOffset now) => now.UtcTicks >= Interlocked.Read(ref expiresTicks);

        public void ExpireAt(DateTimeOffset deadline) => Interlocked.Exchange(ref expiresTicks, deadline.UtcTicks);

        public void Complete(StoredResponse response, DateTimeOffset deadline)
        {
            ExpireAt(deadline);
            Result.TrySetResult(response);
        }
    }
}
