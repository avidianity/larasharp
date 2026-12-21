using Larasharp.Framework.Http.Contracts;
using StackExchange.Redis;
using System.Text.Json;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class RedisIdempotencyClaimStore(HttpRedis redis, TimeSpan lifetime) : IIdempotencyClaimStore
{
    private sealed record StoredPayload(
        int Status,
        string? ContentType,
        string? Location,
        byte[] Body,
        bool FrameworkError,
        string? RetryAfter);

    private sealed record Entry(string Fingerprint, Guid Token, StoredPayload? Response);

    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        var scoped = redis.Prefix + "claim:" + HttpRedis.Hash(key);
        var owner = new IdempotencyOwner(scoped, fingerprint, Guid.NewGuid());
        var pending = Encode(owner, null);
        var delay = 20;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = await redis.Database.StringGetAsync(scoped).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (value.IsNull)
            {
                if (await redis.Database.StringSetAsync(scoped, pending, lifetime, When.NotExists).WaitAsync(cancellationToken).ConfigureAwait(false))
                    return owner;
                continue;
            }

            var entry = JsonSerializer.Deserialize<Entry>((string)value!)!;
            if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal))
                return new IdempotencyMismatch();
            if (entry.Response is { } saved)
                return new IdempotencyReplay(ToResponse(saved));
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 250);
        }
    }

    public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) =>
        CommitAsync(owner, transaction => transaction.StringSetAsync(owner.Key, Encode(owner, response), lifetime));

    public Task AbandonAsync(IdempotencyOwner owner) =>
        CommitAsync(owner, transaction => transaction.KeyExpireAsync(owner.Key, lifetime));

    public Task ReleaseAsync(IdempotencyOwner owner) =>
        CommitAsync(owner, transaction => transaction.KeyDeleteAsync(owner.Key));

    private async Task CommitAsync(IdempotencyOwner owner, Func<ITransaction, Task> action)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var transaction = redis.Database.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(owner.Key, Encode(owner, null)));
        var change = action(transaction);
        if (await transaction.ExecuteAsync().ConfigureAwait(false))
            await change.ConfigureAwait(false);
    }

    private static string Encode(IdempotencyOwner owner, StoredResponse? response) =>
        JsonSerializer.Serialize(new Entry(owner.Fingerprint, owner.Token, response is null ? null : FromResponse(response)));

    private static StoredPayload FromResponse(StoredResponse response) =>
        new(response.Status, response.ContentType, response.Location, response.Body.ToArray(), response.FrameworkError, response.RetryAfter);

    private static StoredResponse ToResponse(StoredPayload payload) =>
        new(payload.Status, payload.ContentType, payload.Location, payload.Body, payload.FrameworkError, payload.RetryAfter);
}
