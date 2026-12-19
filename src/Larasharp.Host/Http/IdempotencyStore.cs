using System.Collections.Concurrent;
using Microsoft.Extensions.Options;

namespace Larasharp.Host.Http;

/// <summary>A response kept for an idempotency key.</summary>
internal sealed record StoredResponse(int Status, string? ContentType, string? Location, byte[] Body);

/// <summary>
/// Keeps the first response for each scoped idempotency key until the key expires.
/// Concurrent requests with the same key wait for the first one and replay its response.
/// </summary>
internal sealed class IdempotencyStore(TimeProvider time, IOptions<HttpOptions> options)
{
    private readonly ConcurrentDictionary<string, Entry> entries = new(StringComparer.Ordinal);
    private readonly TimeSpan lifetime = options.Value.IdempotencyLifetime;
    private long nextSweep;

    /// <summary>The outcome of claiming a key.</summary>
    internal abstract record Claim;

    /// <summary>The caller owns the key and must run the action, then call <see cref="Complete"/> or <see cref="Release"/>.</summary>
    internal sealed record Owner(string Key) : Claim;

    /// <summary>The key already has a response for the same request.</summary>
    internal sealed record Replay(StoredResponse Response) : Claim;

    /// <summary>The key is in use for a different request.</summary>
    internal sealed record Mismatch : Claim;

    public async Task<Claim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        Sweep();
        var candidate = new Entry(fingerprint);
        while (true)
        {
            var entry = entries.GetOrAdd(key, candidate);
            if (ReferenceEquals(entry, candidate))
            {
                return new Owner(key);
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
    public void Complete(Owner owner, StoredResponse response)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryGetValue(owner.Key, out var entry))
        {
            entry.Complete(response, time.GetUtcNow() + lifetime);
        }
    }

    /// <summary>Forgets the key after an unexpected failure, so waiting requests run the action themselves.</summary>
    public void Release(Owner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (entries.TryRemove(owner.Key, out var entry))
        {
            entry.Result.TrySetResult(null);
        }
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
