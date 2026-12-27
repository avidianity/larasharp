using Larasharp.Framework.Redis;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using StackExchange.Redis;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Redis;

public sealed class RedisValidationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ValidatesOptionsConnectionRegistrationsAndDisposal()
    {
        Assert.Throws<ArgumentNullException>(() => new RedisManager(null!));
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions(" ", "localhost:6379")));
        Assert.Throws<ArgumentException>(() => new RedisManager(new RedisConnectionOptions("default", " ")));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisManager(new RedisConnectionOptions("default", "localhost:6379", Database: -2)));

        var host = new InMemoryRedisHost();
        var manager = new RedisManager(new RedisConnectionOptions("default", "localhost:6379"), sharedDefaultMultiplexer: null, connector: _ => host.CreateMultiplexer());
        await using var lifetime = manager.ConfigureAwait(true);

        var defaultSharedHost = new InMemoryRedisHost();
        var defaultSharedManager = new RedisManager(new RedisConnectionOptions("default", "localhost:6379"), defaultSharedHost.CreateMultiplexer());
        await using (defaultSharedManager.ConfigureAwait(true))
            Assert.Equal("", defaultSharedManager.Connection().KeyPrefix);

        Assert.Throws<ArgumentNullException>(() => manager.AddConnection(null!));
        Assert.Empty(manager.Connections());

        manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379", Database: 1, KeyPrefix: "a:"));
        Assert.Throws<InvalidOperationException>(() =>
            manager.AddConnection(new RedisConnectionOptions("analytics", "localhost:6379")));
        Assert.Throws<KeyNotFoundException>(() => manager.Connection("missing"));

        var defaultConn = manager.Connection();
        Assert.Same(defaultConn, manager.Connection(""));
        Assert.Single(manager.Connections());

        await manager.DisposeAsync().ConfigureAwait(true);
        await manager.DisposeAsync().ConfigureAwait(true);
        Assert.Throws<ObjectDisposedException>(() => manager.Connection());
        Assert.Throws<ObjectDisposedException>(() => manager.Connections());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => manager.PurgeAsync().AsTask()).ConfigureAwait(true);
        Assert.Throws<ObjectDisposedException>(() =>
            manager.AddConnection(new RedisConnectionOptions("other", "localhost:6379")));
    }

    [Fact]
    public async Task PurgeDisposesOwnedMultiplexersPreservesSharedAndReconnects()
    {
        var sharedHost = new InMemoryRedisHost();
        var created = new List<InMemoryRedisHost>();
        var manager = new RedisManager(
            new RedisConnectionOptions("default", "default:6379", KeyPrefix: "d:"),
            sharedDefaultMultiplexer: sharedHost.CreateMultiplexer(),
            connector: _ =>
            {
                var next = new InMemoryRedisHost();
                created.Add(next);
                return next.CreateMultiplexer();
            });
        await using var lifetime = manager.ConfigureAwait(true);

        manager.AddConnection(new RedisConnectionOptions("jobs", "jobs:6379"));
        // Purging an uninitialized connection is a clean no-op.
        await manager.PurgeAsync("jobs").ConfigureAwait(true);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => manager.PurgeAsync("unknown").AsTask()).ConfigureAwait(true);

        var sharedConn = manager.Connection();
        var jobsFirst = manager.Connection("jobs");
        Assert.Equal(2, manager.Connections().Count);

        await manager.PurgeAsync("jobs").ConfigureAwait(true);
        Assert.True(created[0].Disposed);
        Assert.Single(manager.Connections());

        var jobsSecond = manager.Connection("jobs");
        Assert.NotSame(jobsFirst, jobsSecond);
        Assert.Equal(2, created.Count);

        // Purging shared default connection does not dispose the unowned shared multiplexer.
        await manager.PurgeAsync().ConfigureAwait(true);
        Assert.False(sharedHost.Disposed);
        var reconnectedDefault = manager.Connection();
        Assert.NotSame(sharedConn, reconnectedDefault);
        Assert.Equal(3, created.Count);
    }

    [Fact]
    public async Task DoesNotHoldGlobalLockAcrossNetworkConnectAndIsolatesDisposalErrors()
    {
        using var connectStarted = new ManualResetEventSlim(false);
        using var allowConnect = new ManualResetEventSlim(false);
        var host1 = new InMemoryRedisHost { DisposeError = new IOException("mux1 failed") };
        var host2 = new InMemoryRedisHost { DisposeError = new InvalidOperationException("mux2 failed") };
        var mux1 = host1.CreateMultiplexer();
        var mux2 = host2.CreateMultiplexer();

        var manager = new RedisManager(
            new RedisConnectionOptions("slow", "slow:6379"),
            connector: cs =>
            {
                if (cs == "slow:6379")
                {
                    connectStarted.Set();
                    Assert.True(allowConnect.Wait(TimeSpan.FromSeconds(60)));
                    return mux1;
                }
                return mux2;
            });
        await using var lifetime = manager.ConfigureAwait(true);
        manager.AddConnection(new RedisConnectionOptions("fast", "fast:6379"));

        var slowTask = Task.Run(() => manager.Connection("slow"), Token);
        Assert.True(connectStarted.Wait(TimeSpan.FromSeconds(60), Token));
        var concurrentSlowTask = Task.Run(() => manager.Connection("slow"), Token);

        var fastTask = Task.Run(() => manager.Connection("fast"), Token);
        var fastConn = await fastTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal("fast", fastConn.Name);

        allowConnect.Set();
        var slowConn = await slowTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        var slowConn2 = await concurrentSlowTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal("slow", slowConn.Name);
        Assert.Same(slowConn, slowConn2);

        var aggregate = await Assert.ThrowsAsync<AggregateException>(() => manager.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.True(host1.Disposed);
        Assert.True(host2.Disposed);

        var singleHost = new InMemoryRedisHost { DisposeError = new IOException("single failed") };
        var singleManager = new RedisManager(new RedisConnectionOptions("one", "one:6379"), connector: _ => singleHost.CreateMultiplexer());
        _ = singleManager.Connection();
        await using (singleManager.ConfigureAwait(true))
            await Assert.ThrowsAsync<IOException>(() => singleManager.DisposeAsync().AsTask()).ConfigureAwait(true);
        Assert.True(singleHost.Disposed);
    }

    [Fact]
    public async Task DisposesMultiplexerCreatedDuringConcurrentManagerDisposal()
    {
        using var connectStarted = new ManualResetEventSlim(false);
        using var allowFinish = new ManualResetEventSlim(false);
        var lateHost = new InMemoryRedisHost();
        var manager = new RedisManager(
            new RedisConnectionOptions("late", "late:6379"),
            connector: _ =>
            {
                connectStarted.Set();
                Assert.True(allowFinish.Wait(TimeSpan.FromSeconds(60)));
                return lateHost.CreateMultiplexer();
            });
        await using var lifetime = manager.ConfigureAwait(true);

        var connectTask = Task.Run(() => manager.Connection("late"), Token);
        Assert.True(connectStarted.Wait(TimeSpan.FromSeconds(60), Token));

        var disposeTask = Task.Run(() => manager.DisposeAsync().AsTask(), Token);
        var spinDeadline = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(spinDeadline) < TimeSpan.FromSeconds(60))
        {
            try
            {
                _ = manager.Connections();
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            await Task.Delay(5, Token).ConfigureAwait(true);
        }

        allowFinish.Set();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => connectTask).ConfigureAwait(true);
        await disposeTask.ConfigureAwait(true);
        Assert.True(lateHost.Disposed);
    }

    [Fact]
    public async Task RedisLimiterCapsSleepToRemainingTimeout()
    {
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var host = new InMemoryRedisHost { OnEvaluate = (_, _, _) => RedisResult.Create(0) };
        var connection = new RedisConnection("stub", host.CreateMultiplexer());
        var run = connection.Funnel("k").Limit(1).ReleaseAfter(TimeSpan.FromSeconds(1))
            .WithTime(clock)
            .Block(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(400))
            .RunAsync(_ => Task.FromResult(1), Token);
        clock.Advance(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAsync<TimeoutException>(() => run).ConfigureAwait(true);
    }
}
