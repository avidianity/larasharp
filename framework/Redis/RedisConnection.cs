using Larasharp.Framework.Redis.Contracts;
using System.Text.Json;
using StackExchange.Redis;
using StackExchange.Redis.KeyspaceIsolation;

namespace Larasharp.Framework.Redis;

/// <summary>Key-prefixed Redis connection wrapping StackExchange.Redis.</summary>
public sealed class RedisConnection : IRedisConnection
{
    private readonly IConnectionMultiplexer multiplexer;

    public RedisConnection(string name, IConnectionMultiplexer multiplexer, int database = 0, string keyPrefix = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(multiplexer);
        if (database < 0)
            throw new ArgumentOutOfRangeException(nameof(database), "Redis database index cannot be negative.");
        ArgumentNullException.ThrowIfNull(keyPrefix);
        Name = name;
        KeyPrefix = keyPrefix;
        this.multiplexer = multiplexer;
        var raw = multiplexer.GetDatabase(database);
        Database = keyPrefix.Length > 0 ? raw.WithKeyPrefix(keyPrefix) : raw;
    }

    public string Name { get; }
    public string KeyPrefix { get; }
    public IDatabase Database { get; }

    public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default) =>
        Database.PingAsync().WaitAsync(cancellationToken);

    public async Task<string?> GetAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var value = await Database.StringGetAsync(key).ConfigureAwait(false);
        return value.IsNull ? null : value.ToString();
    }

    public async Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null)
    {
        var raw = await GetAsync(key).ConfigureAwait(false);
        return raw is null ? default : JsonSerializer.Deserialize<T>(raw, options);
    }

    public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        if (expiry is { } ttl)
            ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1), nameof(expiry));
        var condition = onlyIfAbsent ? When.NotExists : When.Always;
        return Database.StringSetAsync(key, value, expiry, condition);
    }

    public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null) =>
        SetAsync(key, JsonSerializer.Serialize(value, options), expiry, onlyIfAbsent);

    public Task<bool> DeleteAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Database.KeyDeleteAsync(key);
    }

    public Task<long> DeleteManyAsync(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var redisKeys = keys.Select(key =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            return (RedisKey)key;
        }).ToArray();
        return redisKeys.Length == 0 ? Task.FromResult(0L) : Database.KeyDeleteAsync(redisKeys);
    }

    public Task<bool> ExistsAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Database.KeyExistsAsync(key);
    }

    public Task<bool> ExpireAsync(string key, TimeSpan expiry)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentOutOfRangeException.ThrowIfLessThan(expiry, TimeSpan.FromMilliseconds(1));
        return Database.KeyExpireAsync(key, expiry);
    }

    public Task<TimeSpan?> TimeToLiveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Database.KeyTimeToLiveAsync(key);
    }

    public Task<long> IncrementAsync(string key, long amount = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Database.StringIncrementAsync(key, amount);
    }

    public Task<long> DecrementAsync(string key, long amount = 1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return Database.StringDecrementAsync(key, amount);
    }

    public Task<bool> HashSetAsync(string key, string field, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(value);
        return Database.HashSetAsync(key, field, value);
    }

    public async Task<string?> HashGetAsync(string key, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        var value = await Database.HashGetAsync(key, field).ConfigureAwait(false);
        return value.IsNull ? null : value.ToString();
    }

    public async Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var entries = await Database.HashGetAllAsync(key).ConfigureAwait(false);
        var result = new Dictionary<string, string>(entries.Length, StringComparer.Ordinal);
        foreach (var entry in entries)
            result[entry.Name.ToString()] = entry.Value.ToString();
        return result;
    }

    public Task<bool> HashDeleteAsync(string key, string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return Database.HashDeleteAsync(key, field);
    }

    public Task<long> ListPushLeftAsync(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        return Database.ListLeftPushAsync(key, value);
    }

    public Task<long> ListPushRightAsync(string key, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        return Database.ListRightPushAsync(key, value);
    }

    public async Task<string?> ListPopLeftAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var value = await Database.ListLeftPopAsync(key).ConfigureAwait(false);
        return value.IsNull ? null : value.ToString();
    }

    public async Task<string?> ListPopRightAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var value = await Database.ListRightPopAsync(key).ConfigureAwait(false);
        return value.IsNull ? null : value.ToString();
    }

    public async Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex = 0, long endIndex = -1)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var values = await Database.ListRangeAsync(key, startIndex, endIndex).ConfigureAwait(false);
        return Array.ConvertAll(values, static item => item.ToString());
    }

    public Task<bool> SetAddAsync(string key, string member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(member);
        return Database.SetAddAsync(key, member);
    }

    public Task<bool> SetRemoveAsync(string key, string member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(member);
        return Database.SetRemoveAsync(key, member);
    }

    public Task<bool> SetContainsAsync(string key, string member)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(member);
        return Database.SetContainsAsync(key, member);
    }

    public async Task<IReadOnlyList<string>> SetMembersAsync(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var values = await Database.SetMembersAsync(key).ConfigureAwait(false);
        return Array.ConvertAll(values, static item => item.ToString());
    }

    public Task<long> PublishAsync(string channel, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(message);
        return multiplexer.GetSubscriber().PublishAsync(RedisChannel.Literal(KeyPrefix + channel), message);
    }

    public async Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(handler);
        var queue = await multiplexer.GetSubscriber()
            .SubscribeAsync(RedisChannel.Literal(KeyPrefix + channel))
            .ConfigureAwait(false);
        queue.OnMessage(message => handler(channel, message.Message.ToString()));
        return new Subscription(queue);
    }

    public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(values);
        var redisKeys = new RedisKey[keys.Count];
        for (var i = 0; i < keys.Count; i++)
            redisKeys[i] = keys[i];
        return Database.ScriptEvaluateAsync(script, redisKeys, [.. values]);
    }

    public void Pipeline(Action<IBatch> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var batch = Database.CreateBatch();
        build(batch);
        batch.Execute();
    }

    public RedisThrottle Throttle(string key) => new(this, key);

    public RedisFunnel Funnel(string key) => new(this, key);

    private sealed class Subscription(ChannelMessageQueue queue) : IAsyncDisposable
    {
        private int disposed;

        public ValueTask DisposeAsync() =>
            Interlocked.Exchange(ref disposed, 1) == 0 ? new ValueTask(queue.UnsubscribeAsync()) : ValueTask.CompletedTask;
    }
}
