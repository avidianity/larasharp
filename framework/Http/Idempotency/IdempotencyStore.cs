using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http.Contracts;
using Microsoft.Extensions.Options;

namespace Larasharp.Framework.Http.Idempotency;

/// <summary>
/// Keeps the first response for each scoped idempotency key until the key expires.
/// Concurrent requests with the same key wait for the first one and replay its response.
/// </summary>
internal sealed class IdempotencyStore(
    TimeProvider time,
    IOptions<HttpOptions> options,
    IIdempotencyClaimStore? store = null,
    IIsolationScope? isolationScope = null)
{
    private readonly IIdempotencyClaimStore backend = store ?? new MemoryIdempotencyClaimStore(
        time,
        options.Value.IdempotencyLifetime,
        options.Value.MaxIdempotencyEntries,
        options.Value.MaxIdempotencyBodyBytes);

    internal IIdempotencyClaimStore Store => backend;
    internal long MaxBodyBytes => options.Value.MaxIdempotencyBodyBytes;
    internal int TrackedCount => backend is MemoryIdempotencyClaimStore local ? local.TrackedCount : 0;
    internal long TrackedBodyBytes => backend is MemoryIdempotencyClaimStore local ? local.TrackedBodyBytes : 0;

    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var wait = options.Value.IdempotencyWait;
        ArgumentOutOfRangeException.ThrowIfLessThan(wait, TimeSpan.FromMilliseconds(1));
        var scopedKey = IsolationKey.Scope(key, isolationScope?.Current);
        using var timeout = new CancellationTokenSource(wait, time);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await backend.ClaimAsync(scopedKey, fingerprint, deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeout.IsCancellationRequested)
        {
            throw Exceptions.HttpException.ServiceUnavailable(TimeSpan.FromSeconds(1));
        }
    }

    /// <summary>Keeps the response for the key and wakes requests waiting on it.</summary>
    public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) =>
        backend.CompleteAsync(owner, response);

    /// <summary>Schedules an unfinished claim to expire after the store lifetime.</summary>
    public Task AbandonAsync(IdempotencyOwner owner) =>
        backend.AbandonAsync(owner);

    /// <summary>Releases a key only when the action is known to be safe to retry.</summary>
    public Task ReleaseAsync(IdempotencyOwner owner) =>
        backend.ReleaseAsync(owner);
}
