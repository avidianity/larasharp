namespace Larasharp.Framework.Cache.Contracts;

public interface ICacheDriver
{
    Task<string?> ExecuteAsync(CacheOperation operation);
}
