using Larasharp.Framework.Cache.Contracts;
namespace Larasharp.Framework.Cache.Drivers;

public sealed class NullCache : ICacheDriver
{
    public Task<string?> ExecuteAsync(CacheOperation operation) => Task.FromResult<string?>(null);
}
