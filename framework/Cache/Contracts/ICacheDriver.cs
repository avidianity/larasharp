namespace Larasharp.Framework.Cache.Contracts;

public interface ICacheDriver
{
    Task<string?> ExecuteAsync(CacheOperation operation);

    Task<int> PruneAsync(DateTimeOffset now, CancellationToken cancellationToken = default) => Task.FromResult(0);
}
