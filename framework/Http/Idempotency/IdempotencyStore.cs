using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Idempotency;

/// <summary>
/// Keeps the first response for each scoped idempotency key until the key expires.
/// Concurrent requests with the same key wait for the first one and replay its response.
/// </summary>
internal sealed class IdempotencyStore(
    TimeProvider time, IOptions<HttpOptions> options, HttpRedis? redis = null)
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly TimeSpan lifetime = options.Value.IdempotencyLifetime;
    private readonly RedisClaims? shared = redis is not null
        ? new RedisClaims(redis, options.Value.IdempotencyLifetime) : null;
    private long nextSweep;

    internal int TrackedCount => entries.Count;

    /// <summary>The outcome of claiming a key.</summary>
    internal abstract record Claim;

    /// <summary>The caller owns the key and must run the action, then call <see cref="CompleteAsync"/> or <see cref="ReleaseAsync"/>.</summary>
    internal sealed record Owner(string Key, string Fingerprint, Guid Token) : Claim;

    /// <summary>The key already has a response for the same request.</summary>
    internal sealed record Replay(StoredResponse Response) : Claim;

    /// <summary>The key is in use for a different request.</summary>
    internal sealed record Mismatch : Claim;

    public async Task<Claim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var wait = options.Value.IdempotencyWait;
        ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.FromMilliseconds(1));
        using var timeout = new CancellationTokenSource(wait, time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await (shared is null
                ? ClaimLocalAsync(key, fingerprint, deadline.Token)
                : shared.ClaimAsync(key, fingerprint, deadline.Token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw Exceptions.HttpException.ServiceUnavailable(TimeSpan.FromSeconds(1));
        }
    }

    private async Task<Claim> ClaimLocalAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        Sweep();
        var candidate = new Entry(fingerprint);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(entry, candidate))
            {
                return new Owner(key, fingerprint, candidate.Token);
            }
            if (entry.Expired(time.GetUtcNow()))
            {
                if (entries.TryRemove(new KeyValuePair<string, Entry>(key, entry)))
                    entry.Result.TrySetResult(null);
                continue;
            }

            if (!string.Equals(entry.Fingerprint, fingerprint, StringComparison.Ordinal))
            {
                return new Mismatch();
            }

            var response = await entry.Result.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (response is not null)
            {
                return new Replay(response);
            }
        }
    }

    /// <summary>Keeps the response for the key and wakes requests waiting on it.</summary>
    public Task CompleteAsync(Owner owner, StoredResponse response)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (shared is not null)
            return shared.FinishAsync(owner, response);
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token)
        {
            entry.Complete(response, time.GetUtcNow() + lifetime);
        }
        return Task.CompletedTask;
    }

    /// <summary>Schedules an unfinished claim to expire after the store lifetime.</summary>
    public void Abandon(Owner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryGetValue(owner.Key, out var entry) && entry.Token == owner.Token)
        {
            entry.ExpireAt(time.GetUtcNow() + lifetime);
        }
    }

    /// <summary>Releases a key only when the action is known to be safe to retry.</summary>
    public Task ReleaseAsync(Owner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (shared is not null)
            return shared.FinishAsync(owner, null);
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
            {
                entry.Result.TrySetResult(null);
            }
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
