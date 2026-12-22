namespace Larasharp.Framework.Redis.Contracts;

/// <summary>Manages named Redis connections.</summary>
public interface IRedisManager : IAsyncDisposable
{
    void AddConnection(RedisConnectionOptions options);
    IRedisConnection Connection(string? name = null);
    IReadOnlyDictionary<string, IRedisConnection> Connections();
    ValueTask PurgeAsync(string? name = null);
}
