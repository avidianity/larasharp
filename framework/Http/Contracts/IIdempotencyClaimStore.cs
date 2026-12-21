namespace Larasharp.Framework.Http.Contracts;

/// <summary>Persists in-flight and completed idempotency claims across requests or hosts.</summary>
public interface IIdempotencyClaimStore
{
    Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken);

    Task CompleteAsync(IdempotencyOwner owner, StoredResponse response);

    Task AbandonAsync(IdempotencyOwner owner);

    Task ReleaseAsync(IdempotencyOwner owner);
}
