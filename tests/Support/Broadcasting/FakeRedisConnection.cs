using System.Collections.Concurrent;
using System.Text.Json;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using StackExchange.Redis;

namespace Larasharp.Tests.Support.Broadcasting;

/// <summary>Delivers published messages to subscribers in memory.</summary>
internal sealed class FakeRedisConnection : IRedisConnection
{
    private readonly ConcurrentDictionary<Guid, (string Channel, Func<string, string, Task> Handler)> subscribers = new();

    public ConcurrentQueue<(string Channel, string Message)> Published { get; } = new();

    public string Name => "fake";
    public string KeyPrefix => "";
    public IDatabase Database => throw new NotSupportedException();

    public async Task<long> PublishAsync(string channel, string message)
    {
        Published.Enqueue((channel, message));
        var matches = subscribers.Values.Where(sub => string.Equals(sub.Channel, channel, StringComparison.Ordinal)).ToArray();
        foreach (var match in matches)
            await match.Handler(channel, message).ConfigureAwait(false);
        return matches.Length;
    }

    public Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler)
    {
        var id = Guid.NewGuid();
        subscribers[id] = (channel, handler);
        return Task.FromResult<IAsyncDisposable>(new Unsubscribe(() => subscribers.TryRemove(id, out _)));
    }

    public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default) => Task.FromResult(TimeSpan.Zero);
    public Task<string?> GetAsync(string key) => throw new NotSupportedException();
    public Task<T?> GetJsonAsync<T>(string key, JsonSerializerOptions? options = null) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, string?>> MGetAsync(IEnumerable<string> keys) => throw new NotSupportedException();
    public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false) => throw new NotSupportedException();
    public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, JsonSerializerOptions? options = null) => throw new NotSupportedException();
    public Task<bool> MSetAsync(IReadOnlyDictionary<string, string> values, bool onlyIfAbsent = false) => throw new NotSupportedException();
    public Task<bool> DeleteAsync(string key) => throw new NotSupportedException();
    public Task<long> DeleteManyAsync(IEnumerable<string> keys) => throw new NotSupportedException();
    public Task<bool> ExistsAsync(string key) => throw new NotSupportedException();
    public Task<bool> ExpireAsync(string key, TimeSpan expiry) => throw new NotSupportedException();
    public Task<bool> PersistAsync(string key) => throw new NotSupportedException();
    public Task<TimeSpan?> TimeToLiveAsync(string key) => throw new NotSupportedException();
    public Task<long> IncrementAsync(string key, long amount = 1) => throw new NotSupportedException();
    public Task<long> DecrementAsync(string key, long amount = 1) => throw new NotSupportedException();
    public Task<bool> HashSetAsync(string key, string field, string value) => throw new NotSupportedException();
    public Task<string?> HashGetAsync(string key, string field) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<string, string>> HashGetAllAsync(string key) => throw new NotSupportedException();
    public Task<bool> HashDeleteAsync(string key, string field) => throw new NotSupportedException();
    public Task<long> ListPushLeftAsync(string key, string value) => throw new NotSupportedException();
    public Task<long> ListPushRightAsync(string key, string value) => throw new NotSupportedException();
    public Task<string?> ListPopLeftAsync(string key) => throw new NotSupportedException();
    public Task<string?> ListPopRightAsync(string key) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> ListRangeAsync(string key, long startIndex = 0, long endIndex = -1) => throw new NotSupportedException();
    public Task<bool> SetAddAsync(string key, string member) => throw new NotSupportedException();
    public Task<bool> SetRemoveAsync(string key, string member) => throw new NotSupportedException();
    public Task<bool> SetContainsAsync(string key, string member) => throw new NotSupportedException();
    public Task<IReadOnlyList<string>> SetMembersAsync(string key) => throw new NotSupportedException();
    public Task<IAsyncDisposable> SubscribeAsync(IEnumerable<string> channels, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<IAsyncDisposable> PatternSubscribeAsync(string pattern, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<IAsyncDisposable> PatternSubscribeAsync(IEnumerable<string> patterns, Func<string, string, Task> handler) => throw new NotSupportedException();
    public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
    public Task<RedisResult> EvaluateShaAsync(string sha1, IReadOnlyList<string> keys, IReadOnlyList<RedisValue> values) => throw new NotSupportedException();
    public void Pipeline(Action<IBatch> build) => throw new NotSupportedException();
    public Task<bool> TransactionAsync(Action<ITransaction> build) => throw new NotSupportedException();
    public IAsyncEnumerable<string> ScanAsync(string pattern = "*", int pageSize = 250, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public RedisThrottle Throttle(string key) => throw new NotSupportedException();
    public RedisFunnel Funnel(string key) => throw new NotSupportedException();

    private sealed class Unsubscribe(Action onDispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            onDispose();
            return ValueTask.CompletedTask;
        }
    }
}
