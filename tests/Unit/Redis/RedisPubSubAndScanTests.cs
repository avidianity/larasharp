using Larasharp.Framework.Redis;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisPubSubAndScanTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PubSubHandlesLiteralMultiChannelAndPatternPrefixStripping()
    {
        var host = new InMemoryRedisHost();
        var redis = new RedisConnection("pubsub", host.CreateMultiplexer(), keyPrefix: "app:");

        var literalReceived = new List<(string Channel, string Message)>();
        var literalDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var literalSub = await redis.SubscribeAsync(["orders", "orders", "billing"], (ch, msg) =>
        {
            literalReceived.Add((ch, msg));
            if (literalReceived.Count == 2)
                literalDone.TrySetResult();
            return Task.CompletedTask;
        }).ConfigureAwait(true);

        var patternReceived = new TaskCompletionSource<(string Channel, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var patternSub = await redis.PatternSubscribeAsync("events:*", (ch, msg) =>
        {
            patternReceived.TrySetResult((ch, msg));
            return Task.CompletedTask;
        }).ConfigureAwait(true);

        Assert.Equal(3, host.SubscriptionCount);
        Assert.Equal(1, await redis.PublishAsync("orders", "o1").ConfigureAwait(true));
        Assert.Equal(1, await redis.PublishAsync("billing", "b1").ConfigureAwait(true));
        Assert.Equal(1, await redis.PublishAsync("events:created", "e1").ConfigureAwait(true));

        await literalDone.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal([("orders", "o1"), ("billing", "b1")], literalReceived);

        var patternEvent = await patternReceived.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal(("events:created", "e1"), patternEvent);

        await literalSub.DisposeAsync().ConfigureAwait(true);
        await literalSub.DisposeAsync().ConfigureAwait(true);
        await patternSub.DisposeAsync().ConfigureAwait(true);
        Assert.Equal(0, host.SubscriptionCount);
    }

    [Fact]
    public async Task PubSubHandlesUnprefixedPatternPartialRollbackHandlerErrorsAndReentrantDispose()
    {
        var host = new InMemoryRedisHost();
        var raw = new RedisConnection("raw", host.CreateMultiplexer());

        // Single literal subscribe + unprefixed pattern subscribe
        var rawPattern = new TaskCompletionSource<(string Channel, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (await raw.PatternSubscribeAsync(["alerts:*"], (ch, msg) =>
        {
            rawPattern.TrySetResult((ch, msg));
            return Task.CompletedTask;
        }).ConfigureAwait(true))
        {
            await raw.PublishAsync("alerts:cpu", "high").ConfigureAwait(true);
            Assert.Equal(("alerts:cpu", "high"), await rawPattern.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true));
        }

        // Partial subscribe failure rolls back prior channels
        host.SubscribeError = ch => ch.ToString() == "ch2" ? new IOException("subscribe failed") : null;
        await Assert.ThrowsAsync<IOException>(() =>
            raw.SubscribeAsync(["ch1", "ch2"], (_, _) => Task.CompletedTask)).ConfigureAwait(true);
        Assert.Equal(0, host.SubscriptionCount);
        host.SubscribeError = null;

        // Handler error is isolated and re-entrant DisposeAsync does not deadlock
        var secondMessage = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        IAsyncDisposable? selfSub = null;
        selfSub = await raw.SubscribeAsync("work", async (_, msg) =>
        {
            if (msg == "boom")
                throw new InvalidOperationException("handler boom");
            secondMessage.TrySetResult(msg);
            await selfSub!.DisposeAsync().ConfigureAwait(false);
        }).ConfigureAwait(true);

        await raw.PublishAsync("work", "boom").ConfigureAwait(true);
        await raw.PublishAsync("work", "ok").ConfigureAwait(true);
        Assert.Equal("ok", await secondMessage.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true));
        await selfSub.DisposeAsync().ConfigureAwait(true);

        // Unsubscribe errors: single and aggregate
        host.UnsubscribeError = _ => new IOException("unsub failed");
        var singleErrSub = await raw.SubscribeAsync("u1", (_, _) => Task.CompletedTask).ConfigureAwait(true);
        await Assert.ThrowsAsync<IOException>(() => singleErrSub.DisposeAsync().AsTask()).ConfigureAwait(true);

        var multiErrSub = await raw.SubscribeAsync(["u1", "u2"], (_, _) => Task.CompletedTask).ConfigureAwait(true);
        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => multiErrSub.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.Equal(2, aggregate.InnerExceptions.Count);

        // A multiplexer disposed first has already ended its subscriptions
        host.UnsubscribeError = _ => new ObjectDisposedException("multiplexer");
        var disposedSub = await raw.SubscribeAsync(["u1", "u2"], (_, _) => Task.CompletedTask).ConfigureAwait(true);
        await disposedSub.DisposeAsync().ConfigureAwait(true);
        host.UnsubscribeError = null;

        // Argument guards
        await Assert.ThrowsAsync<ArgumentException>(() => raw.PublishAsync(" ", "m")).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => raw.PublishAsync("c", null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => raw.SubscribeAsync(" ", (_, _) => Task.CompletedTask)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => raw.SubscribeAsync([], (_, _) => Task.CompletedTask)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => raw.SubscribeAsync(["c"], null!)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() => raw.PatternSubscribeAsync(" ", (_, _) => Task.CompletedTask)).ConfigureAwait(true);
    }

    [Fact]
    public async Task ScanStripsPrefixDeduplicatesPrefersPrimariesAndHandlesErrors()
    {
        var host = new InMemoryRedisHost();
        host.Servers.Add(host.CreateServer(connected: false, replica: false, ["app:offline"]));
        host.Servers.Add(host.CreateServer(connected: true, replica: true, ["app:replica-only"]));
        host.Servers.Add(host.CreateServer(connected: true, replica: false, ["app:u:1", "app:u:1", "other:x", "app:u:2"]));
        var redis = new RedisConnection("scan", host.CreateMultiplexer(), database: 1, keyPrefix: "app:");

        var keys = new List<string>();
        await foreach (var key in redis.ScanAsync("u:*", pageSize: 50, Token).ConfigureAwait(true))
            keys.Add(key);
        Assert.Equal(["u:1", "u:2"], keys);

        // Keys outside the connection prefix are ignored during wildcard scan
        var mismatchHost = new InMemoryRedisHost();
        mismatchHost.Servers.Add(mismatchHost.CreateServer(connected: true, replica: false, ["other:1", "app:mine"]));
        var prefixedScan = new RedisConnection("scan-prefix", mismatchHost.CreateMultiplexer(), keyPrefix: "app:");
        var filtered = new List<string>();
        await foreach (var key in prefixedScan.ScanAsync("*", pageSize: 10, Token).ConfigureAwait(true))
            filtered.Add(key);
        Assert.Equal(["mine"], filtered);

        // Replica fallback when only connected replicas exist (and empty prefix)
        var replicaHost = new InMemoryRedisHost();
        replicaHost.Servers.Add(replicaHost.CreateServer(connected: true, replica: true, ["k1", "k2"]));
        var unprefixed = new RedisConnection("replica", replicaHost.CreateMultiplexer());
        var replicaKeys = new List<string>();
        await foreach (var key in unprefixed.ScanAsync("*", 10, Token).ConfigureAwait(true))
            replicaKeys.Add(key);
        Assert.Equal(["k1", "k2"], replicaKeys);

        // No connected servers throws
        var emptyHost = new InMemoryRedisHost();
        var disconnected = new RedisConnection("empty", emptyHost.CreateMultiplexer());
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in disconnected.ScanAsync("*", 10, Token).ConfigureAwait(true))
                Assert.Fail("Should not yield keys.");
        }).ConfigureAwait(true);

        // Server iteration error propagates
        var failingHost = new InMemoryRedisHost();
        failingHost.Servers.Add(failingHost.CreateServer(connected: true, replica: false, ["k1", "k2"], new IOException("scan lost")));
        var failing = new RedisConnection("fail", failingHost.CreateMultiplexer());
        await Assert.ThrowsAsync<IOException>(async () =>
        {
            await foreach (var _ in failing.ScanAsync("*", 10, Token).ConfigureAwait(true))
            {
            }
        }).ConfigureAwait(true);

        // Validation guards
        await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await foreach (var _ in redis.ScanAsync(" ", 10, Token).ConfigureAwait(true))
            {
            }
        }).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
        {
            await foreach (var _ in redis.ScanAsync("*", 0, Token).ConfigureAwait(true))
            {
            }
        }).ConfigureAwait(true);
    }

    [Fact]
    public async Task EscapesGlobPrefixBoundsScanAndChannelPreservesRollbackErrorsAndSharesDisposalTask()
    {
        // Glob metacharacters in keyPrefix are escaped for both ScanAsync and PatternSubscribeAsync.
        var host = new InMemoryRedisHost();
        host.Servers.Add(host.CreateServer(connected: true, replica: false,
            ["app[1]*?\\:a", "app1XY\\:spoof", "app[1]*?\\:b", "app[1]*?\\:a"]));
        var mux = host.CreateMultiplexer();
        var redis = new RedisConnection("glob", mux, keyPrefix: "app[1]*?\\:");

        var scanned = new List<string>();
        await foreach (var key in redis.ScanAsync("*", pageSize: 10, Token).ConfigureAwait(true))
            scanned.Add(key);
        Assert.Equal(["a", "b"], scanned);
        Assert.Single(host.ScannedPatterns, p => p == @"app\[1\]\*\?\\:*");

        var patternReceived = new TaskCompletionSource<(string Channel, string Message)>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using (await redis.PatternSubscribeAsync("ev:*", (ch, msg) =>
        {
            patternReceived.TrySetResult((ch, msg));
            return Task.CompletedTask;
        }).ConfigureAwait(true))
        {
            Assert.Single(host.SubscribedPatterns, p => p == @"app\[1\]\*\?\\:ev:*");
            await mux.GetSubscriber().PublishAsync(RedisChannel.Literal("app1XY\\:ev:spoof"), "bad").ConfigureAwait(true);
            await redis.PublishAsync("ev:real", "good").ConfigureAwait(true);
            Assert.Equal(("ev:real", "good"), await patternReceived.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true));
        }

        // Bounded dedup evicts oldest keys once maxSeen is exceeded; maxSeen=0 disables dedup.
        var dupHost = new InMemoryRedisHost();
        dupHost.Servers.Add(dupHost.CreateServer(connected: true, replica: false, ["k1", "k2", "k3", "k1"]));
        var bounded = new List<string>();
        await foreach (var key in RedisScanner.ScanAsync("b", 0, "", dupHost.CreateMultiplexer(), "*", 10, Token, maxSeen: 2).ConfigureAwait(true))
            bounded.Add(key);
        Assert.Equal(["k1", "k2", "k3", "k1"], bounded);

        var unDeduped = new List<string>();
        await foreach (var key in RedisScanner.ScanAsync("u", 0, "", dupHost.CreateMultiplexer(), "*", 10, Token, maxSeen: 0).ConfigureAwait(true))
            unDeduped.Add(key);
        Assert.Equal(["k1", "k2", "k3", "k1"], unDeduped);

        // Rollback error during partial subscribe failure preserves both original and rollback exceptions.
        var rollbackHost = new InMemoryRedisHost
        {
            SubscribeError = ch => ch.ToString() == "ch2" ? new IOException("subscribe boom") : null,
            UnsubscribeError = _ => new InvalidOperationException("rollback boom"),
        };
        var rollbackRedis = new RedisConnection("rb", rollbackHost.CreateMultiplexer());
        var combined = await Assert.ThrowsAsync<AggregateException>(() =>
            rollbackRedis.SubscribeAsync(["ch1", "ch2"], (_, _) => Task.CompletedTask)).ConfigureAwait(true);
        Assert.Equal(2, combined.InnerExceptions.Count);
        Assert.IsType<IOException>(combined.InnerExceptions[0]);
        Assert.IsType<InvalidOperationException>(combined.InnerExceptions[1]);

        // Concurrent DisposeAsync calls share one disposal task and both await unsubscribe completion.
        var unsubEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowUnsub = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposeHost = new InMemoryRedisHost
        {
            OnUnsubscribe = _ =>
            {
                unsubEntered.TrySetResult();
                return allowUnsub.Task;
            },
        };
        var disposeSub = await RedisSubscription.CreateAsync("d", 0, "", disposeHost.CreateSubscriber(), ["c1"], false, (_, _) => Task.CompletedTask, channelCapacity: 2).ConfigureAwait(true);
        var firstDispose = disposeSub.DisposeAsync().AsTask();
        await unsubEntered.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        var secondDispose = disposeSub.DisposeAsync().AsTask();
        Assert.False(secondDispose.IsCompleted);
        allowUnsub.SetResult();
        await Task.WhenAll(firstDispose, secondDispose).ConfigureAwait(true);
    }
}
