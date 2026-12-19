namespace Larasharp.Framework.Cache;

public interface ICacheDriver
{
    Task<string?> ExecuteAsync(CacheOperation operation);
}
