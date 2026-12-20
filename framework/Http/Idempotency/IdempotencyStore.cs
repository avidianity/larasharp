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
        if (shared is not null)
            return await shared.ClaimAsync(key, fingerprint, cancellationToken).ConfigureAwait(false);
        Sweep();
        var candidate = new Entry(fingerprint);
        while (true)
        {
            var entry = entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(entry, candidate))
            {
                return new Owner(key, fingerprint, candidate.Token);
            }
            if (entry.Expired(time.GetUtcNow()))
            {
                entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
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

    /// <summary>Forgets the key after an unexpected failure, so waiting requests run the action themselves.</summary>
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
            if (entry.Expired(now))
            {
                entries.TryRemove(new KeyValuePair<string, Entry>(key, entry));
            }
        }
    }

    private sealed class Entry(string fingerprint)
    {
        private DateTimeOffset expires;
        public Guid Token { get; } = Guid.NewGuid();
        public string Fingerprint { get; } = fingerprint;
        public TaskCompletionSource<StoredResponse?> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Expired(DateTimeOffset now) => Result.Task.IsCompletedSuccessfully && now >= expires;

        public void Complete(StoredResponse response, DateTimeOffset deadline)
        {
            expires = deadline;
            Result.SetResult(response);
        }
    }
}
