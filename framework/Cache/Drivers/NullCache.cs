using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Cache.Drivers;

public sealed class NullCache : ICacheDriver, ISingleServerOnly
{
    public string SingleServerReason => "NullCache discards writes and never shares cache entries or distributed locks across servers.";
    public string SingleServerFix => "Set CACHE_STORE=redis or CACHE_STORE=database (PostgreSQL), or register a shared ICacheDriver.";

    public Task<string?> ExecuteAsync(CacheOperation operation) => Task.FromResult<string?>(null);
}
