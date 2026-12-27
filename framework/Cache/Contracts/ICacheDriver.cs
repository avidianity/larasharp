using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Cache.Contracts;

public interface ICacheDriver
{
    StoreReach Reach { get; }

    Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default);

    Task<int> PruneAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
}
