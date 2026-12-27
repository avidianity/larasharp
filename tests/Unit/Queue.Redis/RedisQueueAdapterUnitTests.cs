using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Queue.Redis;

public sealed class RedisQueueAdapterUnitTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ServiceProviderAndBackendWireLazyRedisConnectionAtomicsAndOptions()
    {
        var providerModule = new RedisQueueServiceProvider();
        Assert.Throws<ArgumentNullException>(() => providerModule.Register(null!));

        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nQUEUE_CONNECTION=sync\n", Token);
        var appOptions = ApplicationOptions.Load(fixture.PathName);

        var multiplexerRequested = 0;
        var withLazyRedis = new ServiceCollection()
            .AddSingleton(appOptions)
            .AddSingleton<TimeProvider>(new Clock())
            .AddSingleton<IConfigRepository>(new ConfigRepository(new Dictionary<string, object?>
            {
                ["REDIS_QUEUE"] = "notifications",
                ["REDIS_QUEUE_RETRY_AFTER"] = 75,
                ["REDIS_QUEUE_AFTER_COMMIT"] = true,
                ["queue.connections.redis.queue"] = "priority",
            }))
            .AddSingleton<ConnectionMultiplexer>(_ =>
            {
                multiplexerRequested++;
                throw new IOException("Must stay lazy while redis is not default.");
            });
        providerModule.Register(withLazyRedis);
        providerModule.Register(withLazyRedis);

        await using (var provider = withLazyRedis.BuildServiceProvider())
        {
            var backend = Assert.Single(provider.GetServices<IQueueBackend>());
            Assert.IsType<RedisQueueBackend>(backend);
            Assert.Equal(("redis", StoreReach.Everywhere), backend.FindConnection(provider));

            var connection = backend.CreateConnection(provider);
            Assert.NotNull(connection);
            Assert.Equal("redis", connection.Name);
            Assert.Equal("priority", connection.Queue);
            Assert.Equal(TimeSpan.FromSeconds(75), connection.RetryAfter);
            Assert.True(connection.AfterCommit);
            Assert.IsType<RedisQueueDriver>(connection.Driver);
            Assert.All(provider.GetServices<Framework.Foundation.AtomicStoreCandidate>(), candidate => Assert.Null(candidate.Reach(provider)));
            Assert.Equal(0, multiplexerRequested);
        }

        await using (var withoutRedis = new ServiceCollection().BuildServiceProvider())
        {
            var standalone = new RedisQueueBackend();
            Assert.Null(standalone.CreateConnection(withoutRedis));
            Assert.Null(standalone.FindConnection(withoutRedis));
        }

        var invalidConfig = new ServiceCollection();
        invalidConfig.AddSingleton(appOptions);
        invalidConfig.AddSingleton<TimeProvider>(new Clock());
        invalidConfig.AddSingleton<IConfigRepository>(new ConfigRepository(new Dictionary<string, object?>
        {
            ["REDIS_QUEUE_RETRY_AFTER"] = 0,
        }));
        invalidConfig.AddSingleton<ConnectionMultiplexer>(_ => throw new IOException("Unused"));
        await using var invalidProvider = invalidConfig.BuildServiceProvider();
        Assert.Throws<InvalidDataException>(() => new RedisQueueBackend().CreateConnection(invalidProvider));
    }

    [Theory]
    [InlineData("redis", true, StoreReach.Everywhere)]
    [InlineData("redis", false, null)]
    [InlineData("sync", true, null)]
    [InlineData(null, true, null)]
    public async Task LocksAreOfferedOnlyForAConfiguredDefaultRedisQueue(string? connection, bool hasRedis, StoreReach? expected)
    {
        var services = new ServiceCollection();
        if (connection is not null)
        {
            using var fixture = new Fixture();
            await File.AppendAllTextAsync(fixture.PathName, $"\nQUEUE_CONNECTION={connection}\nREDIS_CONNECTION=localhost\n", Token);
            services.AddSingleton(ApplicationOptions.Load(fixture.PathName));
        }
        if (hasRedis)
            services.AddSingleton<ConnectionMultiplexer>(_ => throw new IOException("The question must not connect."));
        new RedisQueueServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var candidate = Assert.Single(provider.GetServices<Framework.Foundation.AtomicStoreCandidate>());
        Assert.Equal(expected, candidate.Reach(provider));
    }

    [Fact]
    public void EmbeddedLuaScriptsLoadAndContainExpectedRedisCommands()
    {
        (string File, string Expected)[] checks =
        [
            ("migrate.lua", "'LIMIT', 0, 100"),
            ("migrate.lua", "zrangebyscore"),
            ("pop.lua", "lpop"),
            ("pop.lua", "\"attempts\":"),
            ("release.lua", "zrem"),
            ("size.lua", "llen"),
        ];

        foreach (var (file, expected) in checks)
            Assert.Contains(expected, QueueLua.Text(file), StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => QueueLua.Text("unknown_script.lua"));
    }

    [Fact]
    public async Task QueueDriverValidatesArgumentsPopsAcrossMultipleQueuesAndPropagatesScriptErrors()
    {
        var (now, clock, db, stub) = CreateFrozenDatabase();
        var driver = new RedisQueueDriver(db, clock, "svc:queues:");

        Assert.False(driver.JoinsTransactions);
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PushAsync(null!, TimeSpan.Zero, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PopAsync(null!, TimeSpan.FromSeconds(10), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteOwnedAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.ReleaseAsync(null!, TimeSpan.Zero, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PostponeAsync(null!, TimeSpan.Zero, Token));

        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = "SendInvoice",
            Data = "{\"id\":9}",
            Queue = "default",
            Attempts = 2,
            MaxTries = 5,
            CreatedAt = now,
        };
        var raw = PayloadJson.Write(payload);

        await driver.PushAsync(payload, TimeSpan.Zero, Token);
        await driver.PushAsync(payload, TimeSpan.FromSeconds(30), Token);
        Assert.Equal("svc:queues:{default}", stub.ListPushedKey);
        Assert.Equal("svc:queues:{default}:delayed", stub.SortedSetAddedKey);
        Assert.Equal(now.AddSeconds(30).ToUnixTimeMilliseconds(), stub.SortedSetAddedScore);

        stub.PopResults.Enqueue(RedisResult.Create(RedisValue.Null));
        stub.PopResults.Enqueue(RedisResult.Create((RedisValue)raw));
        var popped = await driver.PopAsync(["high", "default"], TimeSpan.FromSeconds(60), Token);

        Assert.NotNull(popped);
        Assert.Equal(payload.Id, popped.Payload.Id);
        Assert.Equal("SendInvoice", popped.Payload.Job);
        Assert.Equal(2, popped.Payload.Attempts);
        Assert.Equal(raw, popped.Raw);
        Assert.Equal(["svc:queues:{high}", "svc:queues:{default}"], stub.MigratedReadyKeys);

#pragma warning disable CS0618
        stub.ScriptError = new RedisServerException("NOSCRIPT No matching script.");
#pragma warning restore CS0618
        await Assert.ThrowsAsync<RedisServerException>(() => driver.PopAsync(["default"], TimeSpan.FromSeconds(60), Token));
    }

    [Fact]
    public async Task AtomicStoreAppliesCustomPrefixHandlesUnlockForgetNullGetAndNegativeReadCountTtl()
    {
        var (now, clock, db, stub) = CreateFrozenDatabase();
        var store = new RedisScriptStore(() => db, clock, "tenant");

        await store.UnlockAsync("mutex-1", "owner-a", Token);
        await store.ForgetAsync("counter-1", Token);

        Assert.Null(await store.GetAsync("missing-key", Token));

        stub.ReadCountResult = RedisResult.Create([RedisResult.Create(4L), RedisResult.Create(-1L)]);
        var count = await store.ReadCountAsync("rate-1", Token);
        Assert.NotNull(count);
        Assert.Equal(4L, count.Value);
        Assert.Equal(now, count.ResetAt);

        Assert.Equal("framework:20:locks::atomic:tenant:mutex-1", stub.LastUnlockKey);
        Assert.Equal("owner-a", stub.LastUnlockOwner);
        Assert.Equal("framework:20:locks::atomic:tenant:counter-1", stub.LastDeletedKey);
        Assert.Equal("framework:20:locks::atomic:tenant:missing-key", stub.LastStringGetKey);
        Assert.Equal("framework:20:locks::atomic:tenant:rate-1", stub.LastReadCountKey);

#pragma warning disable CS0618
        stub.ScriptError = new RedisServerException("NOSCRIPT Missing lua");
#pragma warning restore CS0618
        await Assert.ThrowsAsync<RedisServerException>(() => store.ReadCountAsync("rate-1", Token));
    }

    private static (DateTimeOffset Now, Clock Clock, IDatabase Database, DatabaseStub Stub) CreateFrozenDatabase()
    {
        var now = new DateTimeOffset(2027, 5, 1, 8, 30, 0, TimeSpan.Zero);
        var clock = new Clock();
        clock.Freeze(now);
        var proxy = DispatchProxy.Create<IDatabase, DatabaseStub>();
        return (now, clock, proxy, (DatabaseStub)(object)proxy);
    }

    [SuppressMessage("Performance", "CA1812:Avoid uninstantiated internal classes", Justification = "Instantiated dynamically by DispatchProxy.Create.")]
    [SuppressMessage("Performance", "CA1852:Seal internal types", Justification = "DispatchProxy requires a non-sealed proxy base class.")]
    private class DatabaseStub : DispatchProxy
    {
        public string? ListPushedKey { get; private set; }
        public string? SortedSetAddedKey { get; private set; }
        public double SortedSetAddedScore { get; private set; }
        public List<string> MigratedReadyKeys { get; } = [];
        public Queue<RedisResult> PopResults { get; } = new();
        public RedisResult ReadCountResult { get; set; } = RedisResult.Create(RedisValue.Null);
        public string? LastUnlockKey { get; private set; }
        public string? LastUnlockOwner { get; private set; }
        public string? LastDeletedKey { get; private set; }
        public string? LastStringGetKey { get; private set; }
        public string? LastReadCountKey { get; private set; }
        public Exception? ScriptError { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod is null || args is null)
                throw new NotSupportedException("Unexpected IDatabase invocation.");

            return targetMethod.Name switch
            {
                nameof(IDatabase.ListRightPushAsync) => HandleListPush(args),
                nameof(IDatabase.SortedSetAddAsync) => HandleSortedSetAdd(args),
                nameof(IDatabase.ScriptEvaluateAsync) => HandleScript(args),
                _ => throw new NotSupportedException($"Unexpected IDatabase call: {targetMethod.Name}"),
            };
        }

        private Task<long> HandleListPush(object?[] args)
        {
            ListPushedKey = ((RedisKey)args[0]!).ToString();
            return Task.FromResult(1L);
        }

        private Task<bool> HandleSortedSetAdd(object?[] args)
        {
            SortedSetAddedKey = ((RedisKey)args[0]!).ToString();
            SortedSetAddedScore = (double)args[2]!;
            return Task.FromResult(true);
        }

        private Task<RedisResult> HandleScript(object?[] args)
        {
            if (ScriptError is not null)
                return Task.FromException<RedisResult>(ScriptError);

            var script = args[0] as string ?? "";
            var keys = args.OfType<RedisKey[]>().First();
            var values = args.OfType<RedisValue[]>().FirstOrDefault() ?? [];

            if (script.Contains("zrangebyscore", StringComparison.Ordinal))
            {
                MigratedReadyKeys.Add(keys[0].ToString());
                return Task.FromResult(RedisResult.Create(true));
            }
            if (script.Contains("lpop", StringComparison.Ordinal))
                return Task.FromResult(PopResults.Count > 0 ? PopResults.Dequeue() : RedisResult.Create(RedisValue.Null));
            return values.Length == 6
                ? HandleAtomic(keys[0].ToString(), values)
                : Task.FromResult(RedisResult.Create(RedisValue.Null));
        }

        private Task<RedisResult> HandleAtomic(string key, RedisValue[] values)
        {
            switch (values[1].ToString())
            {
                case "release":
                    LastUnlockKey = key;
                    LastUnlockOwner = values[4].ToString();
                    break;
                case "forget":
                    LastDeletedKey = key;
                    break;
                case "get":
                    if (ReadCountResult.IsNull)
                        LastStringGetKey = key;
                    LastReadCountKey = key;
                    return Task.FromResult(ReadCountResult);
            }
            return Task.FromResult(RedisResult.Create(RedisValue.Null));
        }
    }
}
