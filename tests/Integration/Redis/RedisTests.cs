using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Tests.Support.Core;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Redis;

[Trait("Category", "Integration")]
public sealed class RedisTests
{
    private static string? RedisAddress => Environment.GetEnvironmentVariable("DRIVER_REDIS");
    public static bool RedisEnabled => !string.IsNullOrEmpty(RedisAddress);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(RedisEnabled))]
    public async Task SupportsStringsJsonHashesListsSetsPubSubScriptingAndPipelining()
    {
        var prefix = $"test:{Guid.NewGuid():N}:";
        var manager = new RedisManager(new RedisConnectionOptions("default", RedisAddress!, KeyPrefix: prefix));
        await using var lifetime = manager.ConfigureAwait(true);
        manager.AddConnection(new RedisConnectionOptions("secondary", RedisAddress!, KeyPrefix: prefix + "sec:"));

        var redis = manager.Connection();
        Assert.Same(redis, manager.Connection(""));
        Assert.Equal("default", redis.Name);
        Assert.Equal(prefix, redis.KeyPrefix);
        Assert.True(await redis.PingAsync(Token).ConfigureAwait(true) >= TimeSpan.Zero);

        // Strings & typed JSON
        Assert.Null(await redis.GetAsync("missing").ConfigureAwait(true));
        Assert.Null(await redis.GetJsonAsync<SamplePayload>("missing").ConfigureAwait(true));
        Assert.True(await redis.SetAsync("k1", "v1", TimeSpan.FromMinutes(1)).ConfigureAwait(true));
        Assert.False(await redis.SetAsync("k1", "v2", TimeSpan.FromMinutes(1), onlyIfAbsent: true).ConfigureAwait(true));
        Assert.Equal("v1", await redis.GetAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.ExistsAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.ExpireAsync("k1", TimeSpan.FromSeconds(30)).ConfigureAwait(true));
        Assert.NotNull(await redis.TimeToLiveAsync("k1").ConfigureAwait(true));
        Assert.True(await redis.PersistAsync("k1").ConfigureAwait(true));
        Assert.Null(await redis.TimeToLiveAsync("k1").ConfigureAwait(true));

        Assert.True(await redis.MSetAsync(new Dictionary<string, string> { ["mk1"] = "mv1", ["mk2"] = "mv2" }).ConfigureAwait(true));
        var multi = await redis.MGetAsync(["mk1", "mk2", "missing"]).ConfigureAwait(true);
        Assert.Equal("mv1", multi["mk1"]);
        Assert.Equal("mv2", multi["mk2"]);
        Assert.Null(multi["missing"]);

        var payload = new SamplePayload(7, "ada");
        Assert.True(await redis.SetJsonAsync("json", payload, TimeSpan.FromMinutes(1)).ConfigureAwait(true));
        Assert.Equal(payload, await redis.GetJsonAsync<SamplePayload>("json").ConfigureAwait(true));

        Assert.Equal(5, await redis.IncrementAsync("counter", 5).ConfigureAwait(true));
        Assert.Equal(3, await redis.DecrementAsync("counter", 2).ConfigureAwait(true));

        // Hashes
        Assert.True(await redis.HashSetAsync("h1", "a", "1").ConfigureAwait(true));
        Assert.True(await redis.HashSetAsync("h1", "b", "2").ConfigureAwait(true));
        Assert.Equal("1", await redis.HashGetAsync("h1", "a").ConfigureAwait(true));
        Assert.Null(await redis.HashGetAsync("h1", "missing").ConfigureAwait(true));
        var all = await redis.HashGetAllAsync("h1").ConfigureAwait(true);
        Assert.Equal(2, all.Count);
        Assert.Equal("2", all["b"]);
        Assert.True(await redis.HashDeleteAsync("h1", "a").ConfigureAwait(true));

        // Lists
        Assert.Equal(1, await redis.ListPushLeftAsync("l1", "first").ConfigureAwait(true));
        Assert.Equal(2, await redis.ListPushRightAsync("l1", "second").ConfigureAwait(true));
        Assert.Equal(["first", "second"], await redis.ListRangeAsync("l1").ConfigureAwait(true));
        Assert.Equal("first", await redis.ListPopLeftAsync("l1").ConfigureAwait(true));
        Assert.Equal("second", await redis.ListPopRightAsync("l1").ConfigureAwait(true));
        Assert.Null(await redis.ListPopLeftAsync("l1").ConfigureAwait(true));
        Assert.Null(await redis.ListPopRightAsync("l1").ConfigureAwait(true));

        // Sets
        Assert.True(await redis.SetAddAsync("s1", "m1").ConfigureAwait(true));
        Assert.True(await redis.SetAddAsync("s1", "m2").ConfigureAwait(true));
        Assert.True(await redis.SetContainsAsync("s1", "m1").ConfigureAwait(true));
        Assert.Equal(2, (await redis.SetMembersAsync("s1").ConfigureAwait(true)).Count);
        Assert.True(await redis.SetRemoveAsync("s1", "m1").ConfigureAwait(true));

        // Pub/Sub
        var received = new TaskCompletionSource<(string Channel, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var subscription = await redis.SubscribeAsync("events", (ch, msg) =>
        {
            received.TrySetResult((ch, msg));
            return Task.CompletedTask;
        }).ConfigureAwait(true);
        await using (subscription.ConfigureAwait(true))
        {
            var delivered = await redis.PublishAsync("events", "hello").ConfigureAwait(true);
            Assert.True(delivered >= 1);
            var message = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), Token).ConfigureAwait(true);
            Assert.Equal(("events", "hello"), message);
        }
        await subscription.DisposeAsync().ConfigureAwait(true);

        // Pattern Pub/Sub
        var patternReceived = new TaskCompletionSource<(string Channel, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (await redis.PatternSubscribeAsync("pat:*", (ch, msg) =>
        {
            patternReceived.TrySetResult((ch, msg));
            return Task.CompletedTask;
        }).ConfigureAwait(true))
        {
            await redis.PublishAsync("pat:created", "ok").ConfigureAwait(true);
            Assert.Equal(("pat:created", "ok"), await patternReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), Token).ConfigureAwait(true));
        }

        // Lua scripting, pipelining, transactions, and scanning
        var eval = await redis.EvaluateAsync("return tonumber(ARGV[1]) + 1", ["eval-key"], [41]).ConfigureAwait(true);
        Assert.Equal(42, (int)eval);

        Task<bool> pipeSet = null!;
        Task<RedisValue> pipeGet = null!;
        redis.Pipeline(batch =>
        {
            pipeSet = batch.StringSetAsync("pipe", "ok", TimeSpan.FromMinutes(1));
            pipeGet = batch.StringGetAsync("pipe");
        });
        Assert.True(await pipeSet.ConfigureAwait(true));
        Assert.Equal("ok", (await pipeGet.ConfigureAwait(true)).ToString());

        Assert.True(await redis.TransactionAsync(tx => _ = tx.StringSetAsync("tx-key", "tx-val", TimeSpan.FromMinutes(1))).ConfigureAwait(true));
        Assert.Equal("tx-val", await redis.GetAsync("tx-key").ConfigureAwait(true));

        var scanned = new List<string>();
        await foreach (var key in redis.ScanAsync("mk*", pageSize: 50, Token).ConfigureAwait(true))
            scanned.Add(key);
        Assert.Contains("mk1", scanned);
        Assert.Contains("mk2", scanned);

        // Named secondary connection is isolated by prefix
        var secondary = manager.Connection("secondary");
        Assert.Null(await secondary.GetAsync("k1").ConfigureAwait(true));

        // Delete & DeleteMany
        Assert.True(await redis.DeleteAsync("k1").ConfigureAwait(true));
        Assert.Equal(0, await redis.DeleteManyAsync([]).ConfigureAwait(true));
        Assert.True(await redis.DeleteManyAsync(["json", "counter", "h1", "s1", "pipe", "tx-key", "mk1", "mk2"]).ConfigureAwait(true) >= 6);

        // Unprefixed connection works too
        using var rawMux = await ConnectionMultiplexer.ConnectAsync(RedisAddress!).ConfigureAwait(true);
        var noPrefix = new RedisConnection("raw", rawMux);
        Assert.Equal("", noPrefix.KeyPrefix);
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisConnection("bad", redis.Database.Multiplexer, database: -2));
    }

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(RedisEnabled))]
    public async Task ThrottleAndFunnelEnforceRateAndConcurrencyLimits()
    {
        var prefix = $"limit:{Guid.NewGuid():N}:";
        var manager = new RedisManager(new RedisConnectionOptions("default", RedisAddress!, KeyPrefix: prefix));
        await using var lifetime = manager.ConfigureAwait(true);
        var redis = manager.Connection();

        var throttle = redis.Throttle("api").Allow(2).Every(TimeSpan.FromSeconds(2)).Block(TimeSpan.Zero);
        Assert.Equal(1, await throttle.RunAsync(_ => Task.FromResult(1), Token).ConfigureAwait(true));
        Assert.Equal(2, await throttle.RunAsync(_ => Task.FromResult(2), Token).ConfigureAwait(true));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            throttle.RunAsync(_ => Task.FromResult(3), Token)).ConfigureAwait(true);

        // Blocking waits for a separate short window to expire and then succeeds.
        var shortThrottle = redis.Throttle("api-recover").Allow(1).Every(TimeSpan.FromMilliseconds(150)).Block(TimeSpan.Zero);
        Assert.Equal(1, await shortThrottle.RunAsync(_ => Task.FromResult(1), Token).ConfigureAwait(true));
        var recovered = await redis.Throttle("api-recover")
            .Allow(1)
            .Every(TimeSpan.FromMilliseconds(150))
            .Block(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(20))
            .RunAsync(_ => Task.FromResult(3), Token).ConfigureAwait(true);
        Assert.Equal(3, recovered);

        // Funnel enforces max concurrency and releases automatically on completion.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holder = redis.Funnel("jobs").Limit(1).ReleaseAfter(TimeSpan.FromSeconds(5)).RunAsync(async _ =>
        {
            entered.SetResult();
            await gate.Task.ConfigureAwait(false);
            return "first";
        }, Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);

        await Assert.ThrowsAsync<TimeoutException>(() =>
            redis.Funnel("jobs").Limit(1).ReleaseAfter(TimeSpan.FromSeconds(5)).Block(TimeSpan.Zero)
                .RunAsync(_ => Task.FromResult("blocked"), Token)).ConfigureAwait(true);

        var waiter = redis.Funnel("jobs").Limit(1).ReleaseAfter(TimeSpan.FromSeconds(5))
            .Block(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(15))
            .RunAsync(_ => Task.FromResult("second"), Token);
        gate.SetResult();
        Assert.Equal("first", await holder.ConfigureAwait(true));
        Assert.Equal("second", await waiter.ConfigureAwait(true));

        // Non-generic RunAsync overloads on both throttle and funnel.
        var throttleRan = false;
        await redis.Throttle("void-throttle").Allow(1).Every(TimeSpan.FromSeconds(1))
            .RunAsync(_ => { throttleRan = true; return Task.CompletedTask; }, Token).ConfigureAwait(true);
        Assert.True(throttleRan);

        var funnelRan = false;
        await redis.Funnel("void-funnel").Limit(1).ReleaseAfter(TimeSpan.FromSeconds(5))
            .RunAsync(_ => { funnelRan = true; return Task.CompletedTask; }, Token).ConfigureAwait(true);
        Assert.True(funnelRan);

        // A shorter concurrent ReleaseAfter must not shorten an existing longer funnel key TTL.
        var ttlEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ttlRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var longSlot = redis.Funnel("ttl-preserve").Limit(2).ReleaseAfter(TimeSpan.FromSeconds(30)).RunAsync(async _ =>
        {
            ttlEntered.SetResult();
            await ttlRelease.Task.ConfigureAwait(false);
        }, Token);
        await ttlEntered.Task.WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);
        await redis.Funnel("ttl-preserve").Limit(2).ReleaseAfter(TimeSpan.FromSeconds(1)).RunAsync(_ => Task.CompletedTask, Token).ConfigureAwait(true);
        var remainingTtl = await redis.TimeToLiveAsync("funnel:{ttl-preserve}").ConfigureAwait(true);
        ttlRelease.SetResult();
        await longSlot.ConfigureAwait(true);
        Assert.NotNull(remainingTtl);
        Assert.True(remainingTtl > TimeSpan.FromSeconds(10));

        // ServiceProvider registers IRedisManager and IRedisConnection sharing the multiplexer.
        using var fixture = new Fixture();
        var settings = (await File.ReadAllTextAsync(fixture.PathName, Token).ConfigureAwait(true))
            .Replace("# REDIS_CONNECTION=localhost:6379", "REDIS_CONNECTION=" + RedisAddress, StringComparison.Ordinal);
        await File.WriteAllTextAsync(fixture.PathName, settings, Token).ConfigureAwait(true);
        var services = new ServiceCollection();
        new RedisServiceProvider(ApplicationOptions.Load(fixture.PathName)).Register(services);
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var providerLifetime = provider.ConfigureAwait(true);
        using var scope = provider.CreateScope();
        var diRedis = scope.ServiceProvider.GetRequiredService<IRedisConnection>();
        Assert.True(await diRedis.PingAsync(Token).ConfigureAwait(true) >= TimeSpan.Zero);
    }

    [Fact(Skip = "Requires disposable Redis service", SkipUnless = nameof(RedisEnabled))]
    public async Task SubscriptionDisposesCleanlyAfterItsMultiplexer()
    {
        var manager = new RedisManager(new RedisConnectionOptions("default", RedisAddress!, KeyPrefix: $"dispose:{Guid.NewGuid():N}:"));
        await using var lifetime = manager.ConfigureAwait(true);
        var subscription = await manager.Connection().SubscribeAsync("events", (_, _) => Task.CompletedTask).ConfigureAwait(true);

        await manager.DisposeAsync().ConfigureAwait(true);
        await subscription.DisposeAsync().ConfigureAwait(true);
    }

    private sealed record SamplePayload(int Id, string Name);
}
