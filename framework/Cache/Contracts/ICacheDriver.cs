using Larasharp.Framework.Foundation.Contracts;

namespace Larasharp.Framework.Cache.Contracts;

public interface ICacheDriver
{
    StoreReach Reach { get; }

    /// <summary>Gets a value indicating whether <see cref="ExecuteAsync"/> can block its thread for long before it returns a task.</summary>
    /// <remarks>A caller with a time limit then gives each operation its own thread, so that waiting operations cannot use up the thread pool.</remarks>
    bool BlocksThreads => false;

    Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default);

    Task<int> PruneAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
}
