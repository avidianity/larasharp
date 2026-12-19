namespace Larasharp.Platform.Cache;

public abstract class CacheBackend
{
    internal abstract Task<string?> ExecuteAsync(Operation operation);
}
