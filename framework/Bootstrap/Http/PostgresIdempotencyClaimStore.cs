using Larasharp.Framework.Http.Contracts;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class PostgresIdempotencyClaimStore(HttpPostgres postgres, TimeProvider time, TimeSpan lifetime) : IIdempotencyClaimStore
{
    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        await postgres.EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        var scoped = HttpRedis.Hash(key);
        var owner = new IdempotencyOwner(scoped, fingerprint, Guid.NewGuid());
        var pending = HttpIdempotencyCodec.Encode(owner, null);
        var delay = 20;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = time.GetUtcNow();
            var nowMs = now.ToUnixTimeMilliseconds();
            var expiresMs = (now + lifetime).ToUnixTimeMilliseconds();
            if (await TryClaimAsync(scoped, nowMs, pending, expiresMs, cancellationToken).ConfigureAwait(false))
                return owner;
            var raw = await ReadClaimAsync(scoped, nowMs, cancellationToken).ConfigureAwait(false);
            if (raw is null)
                continue;

            var entry = HttpIdempotencyCodec.Decode(raw);
            if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal))
                return new IdempotencyMismatch();
            if (entry.Response is { } saved)
                return new IdempotencyReplay(saved);
            await Task.Delay(TimeSpan.FromMilliseconds(delay), time, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 250);
        }
    }

    public async Task CompleteAsync(IdempotencyOwner owner, StoredResponse response)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await postgres.EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var expected = HttpIdempotencyCodec.Encode(owner, null);
        var completed = HttpIdempotencyCodec.Encode(owner, response);
        using var command = postgres.CreateCommand("http_claim_complete",
            postgres.ClaimScope, owner.Key, now.ToUnixTimeMilliseconds(), expected, completed, (now + lifetime).ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task AbandonAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await postgres.EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var expected = HttpIdempotencyCodec.Encode(owner, null);
        using var command = postgres.CreateCommand("http_claim_abandon",
            postgres.ClaimScope, owner.Key, now.ToUnixTimeMilliseconds(), expected, (now + lifetime).ToUnixTimeMilliseconds());
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    public async Task ReleaseAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await postgres.EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var expected = HttpIdempotencyCodec.Encode(owner, null);
        using var command = postgres.CreateCommand("http_claim_release",
            postgres.ClaimScope, owner.Key, now.ToUnixTimeMilliseconds(), expected);
        await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<bool> TryClaimAsync(string key, long nowMs, string pending, long expiresMs, CancellationToken cancellationToken)
    {
        using var command = postgres.CreateCommand("http_claim", postgres.ClaimScope, key, nowMs, pending, expiresMs);
        var claimed = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return claimed is not null and not DBNull;
    }

    private async Task<string?> ReadClaimAsync(string key, long nowMs, CancellationToken cancellationToken)
    {
        using var command = postgres.CreateCommand("http_claim_get", postgres.ClaimScope, key, nowMs);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string text ? text : null;
    }
}
