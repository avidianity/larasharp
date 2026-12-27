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
        await postgres.Sql.ExecuteAsync("http_claim_complete", CancellationToken.None,
            ("scope", postgres.ClaimScope), ("key", owner.Key), ("now", now.ToUnixTimeMilliseconds()),
            ("expected", expected), ("value", completed), ("until", (now + lifetime).ToUnixTimeMilliseconds())).ConfigureAwait(false);
    }

    public async Task AbandonAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await postgres.EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var expected = HttpIdempotencyCodec.Encode(owner, null);
        await postgres.Sql.ExecuteAsync("http_claim_abandon", CancellationToken.None,
            ("scope", postgres.ClaimScope), ("key", owner.Key), ("now", now.ToUnixTimeMilliseconds()),
            ("expected", expected), ("until", (now + lifetime).ToUnixTimeMilliseconds())).ConfigureAwait(false);
    }

    public async Task ReleaseAsync(IdempotencyOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        await postgres.EnsureSchemaAsync(CancellationToken.None).ConfigureAwait(false);
        var now = time.GetUtcNow();
        var expected = HttpIdempotencyCodec.Encode(owner, null);
        await postgres.Sql.ExecuteAsync("http_claim_release", CancellationToken.None,
            ("scope", postgres.ClaimScope), ("key", owner.Key), ("now", now.ToUnixTimeMilliseconds()), ("expected", expected)).ConfigureAwait(false);
    }

    private async Task<bool> TryClaimAsync(string key, long nowMs, string pending, long expiresMs, CancellationToken cancellationToken)
    {
        var claimed = await postgres.Sql.ListAsync("http_claim", static reader => reader.GetString(0), cancellationToken,
            ("scope", postgres.ClaimScope), ("key", key), ("now", nowMs), ("value", pending), ("until", expiresMs)).ConfigureAwait(false);
        return claimed.Count > 0;
    }

    private Task<string?> ReadClaimAsync(string key, long nowMs, CancellationToken cancellationToken) =>
        postgres.Sql.FirstAsync("http_claim_get", static reader => reader.GetString(0), cancellationToken,
            ("scope", postgres.ClaimScope), ("key", key), ("now", nowMs));
}
