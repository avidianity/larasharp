using System.Text.Json;
using StackExchange.Redis;
using static Larasharp.Framework.Http.Idempotency.IdempotencyStore;

namespace Larasharp.Framework.Http.Idempotency;

internal sealed class RedisClaims(HttpRedis redis, TimeSpan lifetime)
{
    private sealed record Entry(string Fingerprint, Guid Token, StoredResponse? Response);

    public async Task<Claim> ClaimAsync(string key, string fingerprint, CancellationToken cancellationToken)
    {
        var scoped = redis.Prefix + "claim:" + HttpRedis.Hash(key);
        var owner = new Owner(scoped, fingerprint, Guid.NewGuid());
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
                return new Mismatch();
            if (entry.Response is not null)
                return new Replay(entry.Response);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = Math.Min(delay * 2, 250);
        }
    }

    public async Task FinishAsync(Owner owner, StoredResponse? response)
    {
        var transaction = redis.Database.CreateTransaction();
        transaction.AddCondition(Condition.StringEqual(owner.Key, Encode(owner, null)));
        var change = response is null
            ? transaction.KeyDeleteAsync(owner.Key)
            : transaction.StringSetAsync(owner.Key, Encode(owner, response), lifetime);
        if (await transaction.ExecuteAsync().ConfigureAwait(false))
            await change.ConfigureAwait(false);
    }

    private static string Encode(Owner owner, StoredResponse? response) =>
        JsonSerializer.Serialize(new Entry(owner.Fingerprint, owner.Token, response));
}
