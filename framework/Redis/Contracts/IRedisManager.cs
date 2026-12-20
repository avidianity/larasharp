namespace Larasharp.Framework.Redis.Contracts;

/// <summary>Manages named Redis connections.</summary>
public interface IRedisManager : IAsyncDisposable
{
    void AddConnection(RedisConnectionOptions options);
    IRedisConnection Connection(string? name = null);
}
