using Larasharp.Framework.Http.Contracts;
using StackExchange.Redis;

namespace Larasharp.Framework.Bootstrap.Http;

internal sealed class RedisIdempotencyClaimStore(HttpRedis redis, TimeSpan lifetime) : IIdempotencyClaimStore
{
    public async Task<IdempotencyClaim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        var scoped = redis.Prefix + "claim:" + HttpRedis.Hash(key);
        var owner = new IdempotencyOwner(scoped, fingerprint, Guid.NewGuid());
        var pending = HttpIdempotencyCodec.Encode(owner, null);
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

            var entry = HttpIdempotencyCodec.Decode((string)value!);
            if (!string.Equals(fingerprint, entry.Fingerprint, StringComparison.Ordinal))
                return new IdempotencyMismatch();
            if (entry.Response is { } saved)
                return new IdempotencyReplay(saved);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 250);
        }
    }

    public Task CompleteAsync(IdempotencyOwner owner, StoredResponse response) =>
        CommitAsync(owner, transaction => transaction.StringSetAsync(owner.Key, HttpIdempotencyCodec.Encode(owner, response), lifetime));

    public Task AbandonAsync(IdempotencyOwner owner) =>
        CommitAsync(owner, transaction => transaction.KeyExpireAsync(owner.Key, lifetime));

    public Task ReleaseAsync(IdempotencyOwner owner) =>
        CommitAsync(owner, transaction => transaction.KeyDeleteAsync(owner.Key));

    private async Task CommitAsync(IdempotencyOwner owner, Func<ITransaction, Task> action)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var transaction = redis.Database.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(owner.Key, HttpIdempotencyCodec.Encode(owner, null)));
        var change = action(transaction);
        if (await transaction.ExecuteAsync().ConfigureAwait(false))
            await change.ConfigureAwait(false);
    }
}
