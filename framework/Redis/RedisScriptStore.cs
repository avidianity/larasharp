using Larasharp.Framework.Foundation.Contracts;
using StackExchange.Redis;
using System.Globalization;

namespace Larasharp.Framework.Redis;

/// <summary>Runs queue locks and counters on the Redis server clock.</summary>
public sealed class RedisScriptStore(Func<IDatabase> database, TimeProvider time, string application) : IAtomicStore
{
    private readonly Func<IDatabase> database = database ?? throw new ArgumentNullException(nameof(database));
    private readonly string scope = "locks::atomic:" + application;

    public StoreReach Reach => StoreReach.Everywhere;

    public async Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
        await ExecuteAsync(key, "add", cancellationToken, owner, ttl).ConfigureAwait(false) is not null;

    public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
        ExecuteAsync(key, "release", cancellationToken, expected: owner);

    public async Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
        Count((await ExecuteAsync(key, "increment", cancellationToken, "1",
            window > TimeSpan.Zero ? window : throw new ArgumentOutOfRangeException(nameof(window))).ConfigureAwait(false))!);

    public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
        ExecuteAsync(key, "forget", cancellationToken);

    public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
        ExecuteAsync(key, "put", cancellationToken, value.ToString(CultureInfo.InvariantCulture), ttl);

    public async Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
        (await ReadCountAsync(key, cancellationToken).ConfigureAwait(false))?.Value;

    public async Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken)
    {
        var entry = await ExecuteAsync(key, "get", cancellationToken).ConfigureAwait(false);
        return entry is null ? null : Count(entry);
    }

    public Task<int> PruneAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(0);
    }

    private AtomicCount Count(RedisEntry entry) =>
        new(long.Parse(entry.Value, CultureInfo.InvariantCulture), time.GetUtcNow() + (entry.Remaining < TimeSpan.Zero ? TimeSpan.Zero : entry.Remaining));

    private Task<RedisEntry?> ExecuteAsync(string key, string verb, CancellationToken cancellationToken,
        string value = "", TimeSpan? ttl = null, string? expected = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ttl is { } duration)
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero, nameof(ttl));
            ttl = TimeSpan.FromMilliseconds(Math.Ceiling(duration.TotalMilliseconds));
        }
        return RedisOperations.ExecuteAsync(database(), scope, key, verb, value, ttl, expected);
    }
}
