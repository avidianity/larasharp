using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using StackExchange.Redis;
using StackExchange.Redis.Maintenance;
using StackExchange.Redis.Profiling;
using System.Diagnostics;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisValidationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ValidatesOptionsConnectionRegistrationsAndDisposal()
    {
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions(" ", "localhost:6379")));
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions("default", " ")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisManager(new RedisConnectionOptions("default", "localhost:6379", Database: -1)));

        var manager = new RedisManager(new RedisConnectionOptions("default", "localhost:6379"));
        await using var lifetime = manager.ConfigureAwait(true);

        manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379", Database: 1, KeyPrefix: "a:"));
        Assert.Throws<InvalidOperationException>(() =>
            manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379")));
        Assert.Throws<KeyNotFoundException>(() => manager.Connection("missing"));

        await manager.DisposeAsync().ConfigureAwait(true);
        await manager.DisposeAsync().ConfigureAwait(true);
        Assert.Throws<ObjectDisposedException>(() => manager.Connection());
        Assert.Throws<ObjectDisposedException>(() =>
            manager.AddConnection(new RedisConnectionOptions("other", "localhost:6379")));
    }

    [Fact]
    public async Task DoesNotHoldGlobalLockAcrossNetworkConnectAndIsolatesDisposalErrors()
    {
        using var connectStarted = new ManualResetEventSlim(false);
        using var allowConnect = new ManualResetEventSlim(false);
        using var mux1 = new FakeMultiplexer { DisposeError = new IOException("mux1 failed") };
        using var mux2 = new FakeMultiplexer { DisposeError = new InvalidOperationException("mux2 failed") };

        var manager = new RedisManager(
            new RedisConnectionOptions("slow", "slow:6379"),
            connector: cs =>
            {
                if (cs == "slow:6379")
                {
                    connectStarted.Set();
                    Assert.True(allowConnect.Wait(TimeSpan.FromSeconds(5)));
                    return mux1;
                }
                return mux2;
            });
        await using var lifetime = manager.ConfigureAwait(true);
        manager.AddConnection(new RedisConnectionOptions("fast", "fast:6379"));

        var slowTask = Task.Run(() => manager.Connection("slow"), Token);
        Assert.True(connectStarted.Wait(TimeSpan.FromSeconds(5), Token));

        // While "slow" is connecting, "fast" and AddConnection must not block on a global lock.
        var fastTask = Task.Run(() => manager.Connection("fast"), Token);
        var fastConn = await fastTask.WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);
        Assert.Equal("fast", fastConn.Name);

        allowConnect.Set();
        var slowConn = await slowTask.WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);
        Assert.Equal("slow", slowConn.Name);

        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => manager.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.True(mux1.Disposed);
        Assert.True(mux2.Disposed);

        using var singleMux = new FakeMultiplexer { DisposeError = new IOException("single failed") };
        var singleManager = new RedisManager(new RedisConnectionOptions("one", "one:6379"), connector: _ => singleMux);
        _ = singleManager.Connection();
        await using (singleManager.ConfigureAwait(true))
            await Assert.ThrowsAsync<IOException>(() => singleManager.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.True(singleMux.Disposed);
    }

    [Fact]
    public async Task RedisLimiterCapsSleepToRemainingTimeout()
    {
        var connection = new StubRedisConnection();
        var started = Stopwatch.GetTimestamp();
        await Assert.ThrowsAsync<TimeoutException>(() =>
            connection.Throttle("k").Allow(1).Every(TimeSpan.FromSeconds(1))
                .Block(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(400))
                .RunAsync(_ => Task.FromResult(1), Token)).ConfigureAwait(true);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(250));
    }

    private sealed class StubRedisConnection : IRedisConnection
    {
        public string Name => "stub";
        public string KeyPrefix => "";
        public IDatabase Database => throw new NotSupportedException();
        public Task<TimeSpan> PingAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string?> GetAsync(string key) => throw new NotSupportedException();
        public Task<T?> GetJsonAsync<T>(string key, System.Text.Json.JsonSerializerOptions? options = null) => throw new NotSupportedException();
        public Task<bool> SetAsync(string key, string value, TimeSpan? expiry = null, bool onlyIfAbsent = false) => throw new NotSupportedException();
        public Task<bool> SetJsonAsync<T>(string key, T value, TimeSpan? expiry = null, bool onlyIfAbsent = false, System.Text.Json.JsonSerializerOptions? options = null) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string key) => throw new NotSupportedException();
        public Task<long> DeleteManyAsync(IEnumerable<string> keys) => throw new NotSupportedException();
        public Task<bool> ExistsAsync(string key) => throw new NotSupportedException();
        public Task<bool> ExpireAsync(string key, TimeSpan expiry) => throw new NotSupportedException();
        public Task<TimeSpan?> TimeToLiveAsync(string key) => throw new NotSupportedException();
        public Task<long> IncrementAsync(string key, long value = 1) => throw new NotSupportedException();
        public Task<long> DecrementAsync(string key, long value = 1) => throw new NotSupportedException();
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
        public Task<long> PublishAsync(string channel, string message) => throw new NotSupportedException();
        public Task<IAsyncDisposable> SubscribeAsync(string channel, Func<string, string, Task> handler) => throw new NotSupportedException();
        public Task<RedisResult> EvaluateAsync(string script, IReadOnlyList<string>? keys = null, IReadOnlyList<RedisValue>? values = null) =>
            Task.FromResult(RedisResult.Create(0));
        public void Pipeline(Action<IBatch> build) => throw new NotSupportedException();
        public RedisThrottle Throttle(string key) => new(this, key);
        public RedisFunnel Funnel(string key) => new(this, key);
    }

    private sealed class FakeMultiplexer : IConnectionMultiplexer
    {
        public bool Disposed { get; private set; }
        public Exception? DisposeError { get; init; }
        public string ClientName => "fake";
        public string Configuration => "fake";
        public int TimeoutMilliseconds => 5000;
        public long OperationCount => 0;
        public bool PreserveAsyncOrder { get; set; }
        public bool IsConnected => true;
        public bool IsConnecting => false;
        public bool IncludeDetailInExceptions { get; set; }
        public int StormLogThreshold { get; set; }
        public event EventHandler<RedisErrorEventArgs>? ErrorMessage { add { } remove { } }
        public event EventHandler<ConnectionFailedEventArgs>? ConnectionFailed { add { } remove { } }
        public event EventHandler<InternalErrorEventArgs>? InternalError { add { } remove { } }
        public event EventHandler<ConnectionFailedEventArgs>? ConnectionRestored { add { } remove { } }
        public event EventHandler<EndPointEventArgs>? ConfigurationChanged { add { } remove { } }
        public event EventHandler<EndPointEventArgs>? ConfigurationChangedBroadcast { add { } remove { } }
        public event EventHandler<ServerMaintenanceEvent>? ServerMaintenanceEvent { add { } remove { } }
        public event EventHandler<HashSlotMovedEventArgs>? HashSlotMoved { add { } remove { } }
        public void RegisterProfiler(Func<ProfilingSession?> profilingSessionProvider) { }
        public ServerCounters GetCounters() => throw new NotSupportedException();
        public EndPoint[] GetEndPoints(bool configuredOnly = false) => [];
        public void Wait(Task task) => task.GetAwaiter().GetResult();
        public T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();
        public void WaitAll(params Task[] tasks) => Task.WaitAll(tasks);
        public int HashSlot(RedisKey key) => 0;
        public int HashSlot(RedisChannel channel) => 0;
        public ISubscriber GetSubscriber(object? asyncState = null) => throw new NotSupportedException();
        public IDatabase GetDatabase(int db = -1, object? asyncState = null) => null!;
        public IServer GetServer(string host, int port, object? asyncState = null) => throw new NotSupportedException();
        public IServer GetServer(string hostAndPort, object? asyncState = null) => throw new NotSupportedException();
        public IServer GetServer(IPAddress host, int port) => throw new NotSupportedException();
        public IServer GetServer(EndPoint endpoint, object? asyncState = null) => throw new NotSupportedException();
        public IServer GetServer(RedisKey key, object? asyncState = null, CommandFlags flags = CommandFlags.None) => throw new NotSupportedException();
        public IServer[] GetServers() => [];
        public override string ToString() => "fake";
        public Task<bool> ConfigureAsync(TextWriter? log = null) => Task.FromResult(true);
        public bool Configure(TextWriter? log = null) => true;
        public string GetStatus() => "";
        public void GetStatus(TextWriter log) { }
        public void Close(bool allowCommandsToComplete = true) { }
        public Task CloseAsync(bool allowCommandsToComplete = true) => Task.CompletedTask;
        public string? GetStormLog() => null;
        public void ResetStormLog() { }
        public long PublishReconfigure(CommandFlags flags = CommandFlags.None) => 0;
        public Task<long> PublishReconfigureAsync(CommandFlags flags = CommandFlags.None) => Task.FromResult(0L);
        public int GetHashSlot(RedisKey key) => 0;
        public void ExportConfiguration(Stream destination, ExportOptions options = ExportOptions.All) { }
        public void AddLibraryNameSuffix(string suffix) { }
        public void Dispose() => Disposed = true;
        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return DisposeError is not null ? ValueTask.FromException(DisposeError) : ValueTask.CompletedTask;
        }
    }
}
