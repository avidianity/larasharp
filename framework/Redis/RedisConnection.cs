using Larasharp.Framework.Redis.Contracts;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StackExchange.Redis;
using StackExchange.Redis.KeyspaceIsolation;

namespace Larasharp.Framework.Redis;

/// <summary>Key-prefixed Redis connection wrapping StackExchange.Redis.</summary>
public sealed class RedisConnection : IRedisConnection
{
    private readonly IConnectionMultiplexer multiplexer;
    private readonly int databaseIndex;

    public RedisConnection(string name, IConnectionMultiplexer multiplexer, int database = -1, string keyPrefix = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(multiplexer);
        if (database < -1)
            throw new ArgumentOutOfRangeException(nameof(database), "Redis database index cannot be less than -1.");
        ArgumentNullException.ThrowIfNull(keyPrefix);

        Name = name;
        KeyPrefix = keyPrefix;
        this.multiplexer = multiplexer;

        var raw = multiplexer.GetDatabase(database);
        databaseIndex = database >= 0 ? database : raw.Database;
        Database = keyPrefix.Length > 0 ? raw.WithKeyPrefix(keyPrefix) : raw;
    }

    public string Name { get; }
    public string KeyPrefix { get; }
    public IDatabase Database { get; }

    public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteAsync("PING", () => Database.PingAsync().WaitAsync(cancellationToken));
    }

    public Task<string?> GetAsync(string key) =>
        RunKeyStringAsync(key, "GET", () => Database.StringGetAsync(key));

    public async Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null)
    {
        var raw = await GetAsync(key).ConfigureAwait(false);
        return raw is null ? default : JsonSerializer.Deserialize<T>(raw, options);
    }

    public async Task<T?> GetJsonAsync<T>(string key, JsonTypeInfo<T> jsonTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        var raw = await GetAsync(key).ConfigureAwait(false);
        return raw is null ? default : JsonSerializer.Deserialize(raw, jsonTypeInfo);
    }

    public Task<IReadOnlyDictionary<string, string?>> MGetAsync(IEnumerable<string> keys)
    {
        var (distinctKeys, redisKeys) = RedisCommands.ValidateDistinctKeys(keys);
        if (redisKeys.Length == 0)
            return Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>(StringComparer.Ordinal));

        return ExecuteAsync<IReadOnlyDictionary<string, string?>>("MGET", async () =>
            RedisCommands.MapValues(distinctKeys, await Database.StringGetAsync(redisKeys).ConfigureAwait(false)));
    }

    public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false)
    {
        if (expiry is { } ttl)
            ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.FromMilliseconds(1), nameof(expiry));
        var condition = onlyIfAbsent ? When.NotExists : When.Always;
        return RunKeyValueAsync(key, value, "SET", () => Database.StringSetAsync(key, value, expiry, condition));
    }

    public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return SetAsync(key, JsonSerializer.Serialize(value, options), expiry, onlyIfAbsent);
    }

    public Task<bool> SetJsonAsync<T>(string key, T value, JsonTypeInfo<T> jsonTypeInfo, TimeSpan? expiry = null, bool onlyIfAbsent = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);
        return SetAsync(key, JsonSerializer.Serialize(value, jsonTypeInfo), expiry, onlyIfAbsent);
    }

    public Task<bool> MSetAsync(IReadOnlyDictionary<string, string> values, bool onlyIfAbsent = false)
    {
        var pairs = RedisCommands.ValidateKeyValues(values);
        if (pairs.Length == 0)
            return Task.FromResult(true);

        var condition = onlyIfAbsent ? When.NotExists : When.Always;
        return ExecuteAsync(onlyIfAbsent ? "MSETNX" : "MSET", () => Database.StringSetAsync(pairs, condition));
    }

    public Task<bool> DeleteAsync(string key) =>
        RunKeyAsync(key, "DEL", () => Database.KeyDeleteAsync(key));

    public Task<long> DeleteManyAsync(IEnumerable<string> keys)
    {
        var (_, redisKeys) = RedisCommands.ValidateDistinctKeys(keys);
        return redisKeys.Length == 0
            ? Task.FromResult(0L)
            : ExecuteAsync("DEL", () => Database.KeyDeleteAsync(redisKeys));
    }

    public Task<bool> ExistsAsync(string key) =>
        RunKeyAsync(key, "EXISTS", () => Database.KeyExistsAsync(key));

    public Task<bool> ExpireAsync(string key, TimeSpan expiry)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(expiry, TimeSpan.FromMilliseconds(1));
        return RunKeyAsync(key, "EXPIRE", () => Database.KeyExpireAsync(key, expiry));
    }

    public Task<bool> PersistAsync(string key) =>
        RunKeyAsync(key, "PERSIST", () => Database.KeyPersistAsync(key));

    public Task<TimeSpan?> TimeToLiveAsync(string key) =>
        RunKeyAsync(key, "TTL", () => Database.KeyTimeToLiveAsync(key));

    public Task<long> IncrementAsync(string key, long amount = 1) =>
        RunKeyAsync(key, "INCRBY", () => Database.StringIncrementAsync(key, amount));

    public Task<long> DecrementAsync(string key, long amount = 1) =>
        RunKeyAsync(key, "DECRBY", () => Database.StringDecrementAsync(key, amount));

    public Task<bool> HashSetAsync(string key, string field, string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return RunHashFieldAsync(key, field, "HSET", () => Database.HashSetAsync(key, field, value));
    }

    public Task<string?> HashGetAsync(string key, string field) =>
        RunHashFieldAsync(key, field, "HGET", async () =>
        {
            var value = await Database.HashGetAsync(key, field).ConfigureAwait(false);
            return value.IsNull ? null : value.ToString();
        });

    public Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key) =>
        RunKeyAsync<IReadOnlyDictionary<string, string>>(key, "HGETALL", async () =>
            RedisCommands.MapHashEntries(await Database.HashGetAllAsync(key).ConfigureAwait(false)));

    public Task<bool> HashDeleteAsync(string key, string field) =>
        RunHashFieldAsync(key, field, "HDEL", () => Database.HashDeleteAsync(key, field));

    public Task<long> ListPushLeftAsync(string key, string value) =>
        RunKeyValueAsync(key, value, "LPUSH", () => Database.ListLeftPushAsync(key, value));

    public Task<long> ListPushRightAsync(string key, string value) =>
        RunKeyValueAsync(key, value, "RPUSH", () => Database.ListRightPushAsync(key, value));

    public Task<string?> ListPopLeftAsync(string key) =>
        RunKeyStringAsync(key, "LPOP", () => Database.ListLeftPopAsync(key));

    public Task<string?> ListPopRightAsync(string key) =>
        RunKeyStringAsync(key, "RPOP", () => Database.ListRightPopAsync(key));

    public Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex = 0, long endIndex = -1) =>
        RunKeyAsync<IReadOnlyList<string>>(key, "LRANGE", async () =>
            Array.ConvertAll(await Database.ListRangeAsync(key, startIndex, endIndex).ConfigureAwait(false), static item => item.ToString()));

    public Task<bool> SetAddAsync(string key, string member) =>
        RunKeyValueAsync(key, member, "SADD", () => Database.SetAddAsync(key, member));

    public Task<bool> SetRemoveAsync(string key, string member) =>
        RunKeyValueAsync(key, member, "SREM", () => Database.SetRemoveAsync(key, member));

    public Task<bool> SetContainsAsync(string key, string member) =>
        RunKeyValueAsync(key, member, "SISMEMBER", () => Database.SetContainsAsync(key, member));

    public Task<IReadOnlyList<string>> SetMembersAsync(string key) =>
        RunKeyAsync<IReadOnlyList<string>>(key, "SMEMBERS", async () =>
            Array.ConvertAll(await Database.SetMembersAsync(key).ConfigureAwait(false), static item => item.ToString()));

    public Task<long> PublishAsync(string channel, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channel);
        ArgumentNullException.ThrowIfNull(message);
        return ExecuteAsync("PUBLISH", () =>
            multiplexer.GetSubscriber().PublishAsync(RedisChannel.Literal(KeyPrefix + channel), message));
    }

    public Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler) =>
        SubscribeSingleAsync(channel, pattern: false, handler);

    public Task<IAsyncDisposable> SubscribeAsync(IEnumerable<string> channels, Func<string, string, Task> handler) =>
        SubscribeManyAsync(channels, pattern: false, handler);

    public Task<IAsyncDisposable> PatternSubscribeAsync(string pattern, Func<string, string, Task> handler) =>
        SubscribeSingleAsync(pattern, pattern: true, handler);

    public Task<IAsyncDisposable> PatternSubscribeAsync(IEnumerable<string> patterns, Func<string, string, Task> handler) =>
        SubscribeManyAsync(patterns, pattern: true, handler);

    public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(script);
        ArgumentNullException.ThrowIfNull(values);
        var redisKeys = RedisCommands.ValidateKeys(keys);
        return ExecuteAsync("EVAL", () => Database.ScriptEvaluateAsync(script, redisKeys, [.. values]));
    }

    public Task<RedisResult> EvaluateShaAsync(string sha1, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values)
    {
        var hash = RedisScriptDigest.Parse(sha1);
        ArgumentNullException.ThrowIfNull(values);
        var redisKeys = RedisCommands.ValidateKeys(keys);
        return ExecuteAsync("EVALSHA", () => Database.ScriptEvaluateAsync(hash, redisKeys, [.. values]));
    }

    public void Pipeline(Action<IBatch> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        RedisTelemetry.Execute(Name, databaseIndex, "PIPELINE", () =>
        {
            var batch = Database.CreateBatch();
            build(batch);
            batch.Execute();
        });
    }

    public Task<T> PipelineAsync<T>(Func<IBatch, Task<T>> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return ExecuteAsync("PIPELINE", async () =>
        {
            var batch = Database.CreateBatch();
            var pending = build(batch);
            batch.Execute();
            return await pending.ConfigureAwait(false);
        });
    }

    public Task<bool> TransactionAsync(Action<ITransaction> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        return ExecuteAsync("MULTI", () =>
        {
            var transaction = Database.CreateTransaction();
            build(transaction);
            return transaction.ExecuteAsync();
        });
    }

    public IAsyncEnumerable<string> ScanAsync(string pattern = "*", int pageSize = 250, CancellationToken cancellationToken = default) =>
        RedisScanner.ScanAsync(Name, databaseIndex, KeyPrefix, multiplexer, pattern, pageSize, cancellationToken);


    public RedisFunnel Funnel(string key) => new(this, key);

    private Task<T> RunKeyAsync<T>(string key, string command, Func<Task<T>> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return ExecuteAsync(command, operation);
    }

    private Task<string?> RunKeyStringAsync(string key, string command, Func<Task<RedisValue>> operation) =>
        RunKeyAsync(key, command, async () =>
        {
            var value = await operation().ConfigureAwait(false);
            return value.IsNull ? null : value.ToString();
        });

    private Task<T> RunKeyValueAsync<T>(string key, string value, string command, Func<Task<T>> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        return ExecuteAsync(command, operation);
    }

    private Task<T> RunHashFieldAsync<T>(string key, string field, string command, Func<Task<T>> operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        return ExecuteAsync(command, operation);
    }

    private Task<IAsyncDisposable> SubscribeSingleAsync(string target, bool pattern, Func<string, string, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        return SubscribeManyAsync([target], pattern, handler);
    }

    private Task<IAsyncDisposable> SubscribeManyAsync(IEnumerable<string> targets, bool pattern, Func<string, string, Task> handler) =>
        RedisSubscription.CreateAsync(Name, databaseIndex, KeyPrefix, multiplexer.GetSubscriber(), targets, pattern, handler);

    private Task<T> ExecuteAsync<T>(string command, Func<Task<T>> operation) =>
        RedisTelemetry.ExecuteAsync(Name, databaseIndex, command, operation);
}
