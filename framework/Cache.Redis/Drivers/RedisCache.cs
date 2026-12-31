using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache.Contracts;
using StackExchange.Redis;
using Larasharp.Framework.Redis;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class RedisCache : ICacheDriver
{
    private readonly Func<IDatabase> database;

    public RedisCache(IDatabase database) : this(() => database)
    {
    }

    internal RedisCache(Func<IDatabase> database) => this.database = database;

    public bool IsUnavailable(Exception exception) => exception is RedisConnectionException or RedisTimeoutException or TimeoutException or IOException;

    public StoreReach Reach => StoreReach.Everywhere;

    public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        operation.Validate();
        try
        {
            var entry = await RedisOperations.ExecuteAsync(database(), operation.Scope, operation.Key, operation.Verb.Label(),
                operation.Value, operation.Lifetime, operation.Expected).ConfigureAwait(false);
            return entry is null ? null : new CacheEntry(entry.Value, entry.Remaining);
        }
        catch (RedisServerException error) when (error.Message.Contains("not an integer", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException(CacheOperation.InvalidCounter, error);
        }
    }
}
