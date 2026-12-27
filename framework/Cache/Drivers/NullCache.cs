using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class NullCache : ICacheDriver, ISingleServerOnly
{
    public StoreReach Reach => StoreReach.Process;
    public string SingleServerReason => "NullCache discards writes and never shares cache entries or distributed locks across servers.";
    public string SingleServerFix => "Set CACHE_STORE=redis or CACHE_STORE=database (PostgreSQL), or register a shared ICacheDriver.";

    public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        operation.Validate();
        return Task.FromResult<CacheEntry?>(null);
    }
}
