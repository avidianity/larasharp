namespace Larasharp.Platform.Cache;

public sealed class NullCache : CacheBackend
{
    internal override Task<string?> ExecuteAsync(Operation operation) => Task.FromResult<string?>(null);
}
