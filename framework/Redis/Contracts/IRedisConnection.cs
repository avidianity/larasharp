using System.Text.Json;
using StackExchange.Redis;

namespace Larasharp.Framework.Redis.Contracts;

/// <summary>Laravel-style Redis connection with key prefixing, typed JSON, data structures, pub/sub, transactions, scanning, and limiters.</summary>
public interface IRedisConnection
{
    string Name { get; }
    string KeyPrefix { get; }
    IDatabase Database { get; }

    Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default);

    Task<string?> GetAsync(string key);
    Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null);
    Task<IReadOnlyDictionary<string, string?>> MGetAsync(IEnumerable<string> keys);
    Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false);
    Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null);
    Task<bool> MSetAsync(IReadOnlyDictionary<string, string> values, bool onlyIfAbsent = false);
    Task<bool> DeleteAsync(string key);
    Task<long> DeleteManyAsync(IEnumerable<string> keys);
    Task<bool> ExistsAsync(string key);
    Task<bool> ExpireAsync(string key, TimeSpan expiry);
    Task<bool> PersistAsync(string key);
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
    Task<IAsyncDisposable> SubscribeAsync(IEnumerable<string> channels, Func<string, string, Task> handler);
    Task<IAsyncDisposable> PatternSubscribeAsync(string pattern, Func<string, string, Task> handler);
    Task<IAsyncDisposable> PatternSubscribeAsync(IEnumerable<string> patterns, Func<string, string, Task> handler);

    Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values);
    Task<RedisResult> EvaluateShaAsync(string sha1, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values);
    void Pipeline(Action<IBatch> build);

    Task<T> PipelineAsync<T>(Func<IBatch, Task<T>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var batch = Database.CreateBatch();
        var pending = build(batch);
        batch.Execute();
        return pending;
    }

    Task<bool> TransactionAsync(Action<ITransaction> build);
    IAsyncEnumerable<string> ScanAsync(string pattern = "*", int pageSize = 250, CancellationToken cancellationToken = default);

    RedisThrottle Throttle(string key);
    RedisFunnel Funnel(string key);
}
