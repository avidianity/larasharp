using System.Text.Json;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis.Contracts;

/// <summary>Laravel-style Redis connection with key prefixing, typed JSON, data structures, pub/sub, and limiters.</summary>
public interface IRedisConnection
{
    string Name { get; }
    string KeyPrefix { get; }
    IDatabase Database { get; }

    Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default);

    Task<string?> GetAsync(string key);
    Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null);
    Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false);
    Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null);
    Task<bool> DeleteAsync(string key);
    Task<long> DeleteManyAsync(IEnumerable<string> keys);
    Task<bool> ExistsAsync(string key);
    Task<bool> ExpireAsync(string key, TimeSpan expiry);
    Task<TimeSpan?> TimeToLiveAsync(string key);
    Task<long> IncrementAsync(string key, long amount = 1);
    Task<long> DecrementAsync(string key, long amount = 1);

    Task<bool> HashSetAsync(string key, string field, string value);
    Task<string?> HashGetAsync(string key, string field);
    Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key);
    Task<bool> HashDeleteAsync(string key, string field);

    Task<long> ListPushLeftAsync(string key, string value);
    Task<long> ListPushRightAsync(string key, string value);
    Task<string?> ListPopLeftAsync(string key);
    Task<string?> ListPopRightAsync(string key);
    Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex = 0, long endIndex = -1);

    Task<bool> SetAddAsync(string key, string member);
    Task<bool> SetRemoveAsync(string key, string member);
    Task<bool> SetContainsAsync(string key, string member);
    Task<IReadOnlyList<string>> SetMembersAsync(string key);

    Task<long> PublishAsync(string channel, string message);
    Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler);

    Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values);
    void Pipeline(Action<IBatch> build);

    RedisThrottle Throttle(string key);
    RedisFunnel Funnel(string key);
}
