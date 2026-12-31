using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Unit.Redis;
using Microsoft.Extensions.Caching.Memory;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class CacheStoreTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(36_500 * 86_400L + 1)]
    public async Task RememberValidatesTtlBeforeReadingOrInvokingFactory(long seconds)
    {
        var driver = new SpyCacheDriver("cached");
        var cache = new CacheStore(driver, "unit", () => DateTimeOffset.UnixEpoch);
        var factoryCalled = false;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () =>
            cache.RememberAsync("key", TimeSpan.FromSeconds(seconds), () =>
            {
                factoryCalled = true;
                return Task.FromResult("fresh");
            }, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>("ttl", () => cache.Lock("key", TimeSpan.FromSeconds(seconds)));
        Assert.Equal(0, driver.Calls);
        Assert.False(factoryCalled);
    }

    [Fact]
    public async Task RejectsSubMillisecondTtlRegardlessOfClockPhase()
    {
        var driver = new SpyCacheDriver("cached");
        var cache = new CacheStore(driver, "unit", () => DateTimeOffset.UnixEpoch.AddTicks(9000));
        var subMillisecond = TimeSpan.FromTicks(2000);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.PutAsync("key", "value", subMillisecond, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.AddAsync("key", "value", subMillisecond, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.IncrementAsync("key", subMillisecond, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.DecrementAsync("key", subMillisecond, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.RememberAsync("key", subMillisecond, () => Task.FromResult("fresh"), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.AcquireAsync("key", subMillisecond, TestContext.Current.CancellationToken));
        Assert.Equal(0, driver.Calls);

        await cache.PutAsync("key", "value", TimeSpan.FromMilliseconds(1), TestContext.Current.CancellationToken);
        Assert.Equal(1, driver.Calls);
    }

    [Fact]
    public async Task ArrayCacheRejectsUnknownVerb()
    {
        using var cache = new ArrayCache();
        var operation = new CacheOperation("data:unit", "key", (CacheVerb)999, "value", TimeSpan.FromMilliseconds(1000));
        await Assert.ThrowsAsync<ArgumentException>("Verb", () => cache.ExecuteAsync(operation, TestContext.Current.CancellationToken));
        Assert.Null(await cache.ExecuteAsync(new CacheOperation("data:unit", "key", CacheVerb.Get, ""), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ArrayCacheSupportsTimeProviderSizeLimitAndDisposal()
    {
        Assert.Throws<ArgumentNullException>("options", () => new ArrayCache((MemoryCacheOptions)null!));

        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        using (var cache = new ArrayCache(clock))
        {
            var store = new CacheStore(cache, "unit", clock.Now);
            await store.PutAsync("k1", "v1", TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal(1, cache.Count);
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Null(await store.GetAsync("k1", TestContext.Current.CancellationToken));
            Assert.Equal(0, cache.Count);
        }

        using (var bounded = new ArrayCache(new MemoryCacheOptions { SizeLimit = 2 }))
        {
            var store = new CacheStore(bounded, "bounded", () => DateTimeOffset.UnixEpoch);
            var ttl = TimeSpan.FromMinutes(1);
            await store.PutAsync("a", "1", ttl, TestContext.Current.CancellationToken);
            await store.PutAsync("b", "2", ttl, TestContext.Current.CancellationToken);
            await store.PutAsync("c", "3", ttl, TestContext.Current.CancellationToken);
            Assert.True(bounded.Count <= 2);
            Assert.Null(await store.GetAsync("c", TestContext.Current.CancellationToken));
            Assert.False(await store.AddAsync("d", "4", ttl, TestContext.Current.CancellationToken));
            Assert.Equal(0, await store.IncrementAsync("e", ttl, TestContext.Current.CancellationToken));
            Assert.Null(await store.GetAsync("e", TestContext.Current.CancellationToken));

            // Locks live in a dedicated unbounded store so a full data cache never grants duplicate lock tokens.
            var firstLock = await store.AcquireAsync("exclusive-job", ttl, TestContext.Current.CancellationToken);
            Assert.NotNull(firstLock);
            Assert.Null(await store.AcquireAsync("exclusive-job", ttl, TestContext.Current.CancellationToken));
            Assert.True(await store.ReleaseAsync("exclusive-job", firstLock, TestContext.Current.CancellationToken));
            var reacquired = await store.AcquireAsync("exclusive-job", ttl, TestContext.Current.CancellationToken);
            Assert.NotNull(reacquired);
            Assert.True(await store.ReleaseAsync("exclusive-job", reacquired, TestContext.Current.CancellationToken));
        }

        var disposed = new ArrayCache();
        disposed.Dispose();
        disposed.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            disposed.ExecuteAsync(new CacheOperation("data:unit", "k", CacheVerb.Get, ""), TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => disposed.Count);
    }

    [Fact]
    public async Task RedisCacheRejectsUnknownVerb()
    {
        var cache = new RedisCache((StackExchange.Redis.IDatabase)null!);
        var operation = new CacheOperation("data:unit", "key", (CacheVerb)999, "value", TimeSpan.FromMilliseconds(1000));
        await Assert.ThrowsAsync<ArgumentException>("Verb", () => cache.ExecuteAsync(operation, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ConstructorRejectsNullBackendAndClock()
    {
        using var cache = new ArrayCache();
        Assert.Throws<ArgumentNullException>("backend", () => new CacheStore(null!, "unit", () => DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentNullException>("clock", () => new CacheStore(cache, "unit", null!));
    }

    [Fact]
    public async Task IncrementAndDecrementSupportCustomAmountsAndFakeAssertions()
    {
        using var fake = new CacheFake();
        var store = new CacheStore(fake, "unit", () => DateTimeOffset.UnixEpoch);
        var ttl = TimeSpan.FromMinutes(1);

        Assert.Equal(5, await store.IncrementAsync("hits", 5, ttl, TestContext.Current.CancellationToken));
        Assert.Equal(3, await store.DecrementAsync("hits", 2, ttl, TestContext.Current.CancellationToken));
        Assert.Equal(2, await store.DecrementAsync("hits", ttl, TestContext.Current.CancellationToken));
        Assert.Equal(-1, await store.DecrementAsync("fresh", ttl, TestContext.Current.CancellationToken));

        fake.AssertIncremented("hits", 5);
        fake.AssertDecremented("hits", 3);
        fake.AssertDecremented("hits", 2);
        fake.AssertDecremented("fresh", -1);
        Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("fresh"));
        await Assert.ThrowsAsync<OverflowException>(() => store.DecrementAsync("hits", long.MinValue, ttl, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("locks:unit")]
    [InlineData("claims:unit")]
    [InlineData("limits:unit")]
    public async Task RedisCacheRejectsClearOutsideData(string scope)
    {
        var cache = new RedisCache((StackExchange.Redis.IDatabase)null!);
        var operation = new CacheOperation(scope, "key", CacheVerb.Clear);
        await Assert.ThrowsAsync<ArgumentException>("Verb", () => cache.ExecuteAsync(operation, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RedisCacheUsesEvalShaWithNoScriptFallbackUnlinkAnd64BitIncrements()
    {
        var host = new InMemoryRedisHost { DefaultDatabase = 5 };
        host.OnEvaluate = (script, _, values) => RedisResult.Create(new RedisValue[] { values[2], 1000 });
        var services = new ServiceCollection();
        services.AddSingleton<IConnectionMultiplexer>(host.CreateMultiplexer());
        new RedisCacheServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        var driver = Assert.IsType<RedisCache>(provider.GetRequiredKeyedService<ICacheDriver>("redis"));
        Assert.Empty(host.RequestedDatabases);

        var op = new CacheOperation("data:unit", "counter", CacheVerb.Increment, "9007199254740995", TimeSpan.FromMilliseconds(1000));
        Assert.Equal("9007199254740995", (await driver.ExecuteAsync(op, TestContext.Current.CancellationToken))?.Value);
        Assert.Equal([-1], host.RequestedDatabases);
        Assert.Single(host.EvalShaHashes);
        Assert.Single(host.EvalScripts);
        Assert.Contains("UNLINK", host.EvalScripts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("'DEL'", host.EvalScripts[0], StringComparison.Ordinal);
        Assert.Contains("redis.call('HINCRBY', data, key, value)", host.EvalScripts[0], StringComparison.Ordinal);

        // Second call hits EVALSHA directly without re-sending script text.
        Assert.Equal("9007199254740995", (await driver.ExecuteAsync(op, TestContext.Current.CancellationToken))?.Value);
        Assert.Equal(2, host.EvalShaHashes.Count);
        Assert.Single(host.EvalScripts);

        // Explicit DB index is honored and < -1 is rejected.
        Assert.Throws<ArgumentOutOfRangeException>(() => new RedisCacheServiceProvider(-2));
        var explicitServices = new ServiceCollection();
        explicitServices.AddSingleton<IConnectionMultiplexer>(host.CreateMultiplexer());
        new RedisCacheServiceProvider(3).Register(explicitServices);
        await using var explicitProvider = explicitServices.BuildServiceProvider();
        await explicitProvider.GetRequiredKeyedService<ICacheDriver>("redis").ExecuteAsync(op, TestContext.Current.CancellationToken);
        Assert.Equal(3, host.RequestedDatabases[^1]);

        using var schemaStream = typeof(DatabaseCache).Assembly.GetManifestResourceStream("Larasharp.Framework.Cache.Sql.pgsql.migrations.1_cache.sql");
        using var schemaReader = new StreamReader(schemaStream!);
        Assert.Contains("create unlogged table if not exists framework.cache_entries", await schemaReader.ReadToEndAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PruneDelegatesToDriverAndDefaultsToZero()
    {
        var now = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        using var array = new ArrayCache();
        Assert.Equal(0, await new CacheStore(array, "unit", () => now).PruneAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, await new CacheStore(new NullCache(), "unit", () => now).PruneAsync(TestContext.Current.CancellationToken));

        var driver = new PrunableCacheDriver(deleted: 7);
        var store = new CacheStore(driver, "unit", () => now);
        using var cts = new CancellationTokenSource();
        var deleted = await store.PruneAsync(cts.Token);

        Assert.Equal(7, deleted);
        Assert.Equal(1, driver.Initializations);
        Assert.Equal(cts.Token, driver.LastToken);
    }

    [Fact]
    public async Task PropagatesCancellationTokenToDriverAcrossStoreLockAndRememberOperations()
    {
        var now = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        using var inner = new ArrayCache();
        var spy = new TokenRecordingDriver(inner);
        var store = new CacheStore(spy, "unit", () => now);
        using var cts = new CancellationTokenSource();
        var token = cts.Token;
        var ttl = TimeSpan.FromMinutes(1);

        await store.PutAsync("k", "v", ttl, token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.GetAsync("k", token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.AddAsync("k2", "v2", ttl, token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.IncrementAsync("cnt", ttl, token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.DecrementAsync("cnt", ttl, token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.ForgetAsync("k", token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        var handle = await store.Lock("l1", ttl).BlockAsync(TimeSpan.FromSeconds(1), cancellationToken: token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await handle.ReleaseAsync(token);
        Assert.Equal(token, spy.LastExecuteToken);

        spy.Reset();
        await store.RememberAsync("rem", ttl, _ => Task.FromResult("val"), token);
        Assert.NotEmpty(spy.ObservedExecuteTokens);
        Assert.All(spy.ObservedExecuteTokens, observed => Assert.Equal(token, observed));

        spy.Reset();
        await store.ClearAsync(token);
        Assert.Equal(token, spy.LastExecuteToken);
    }

    [Fact]
    public async Task CacheLockHandleAllowsRetryAndDisposeAfterCancelledOrFailedRelease()
    {
        var now = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        using var inner = new ArrayCache();
        var failNextRelease = false;
        var driver = new ReleaseFailingDriver(inner, () => failNextRelease);
        var store = new CacheStore(driver, "unit", () => now);
        var ttl = TimeSpan.FromMinutes(1);
        var token = TestContext.Current.CancellationToken;

        var cancelledHandle = await store.Lock("cancel-lock", ttl).AcquireAsync(token);
        Assert.NotNull(cancelledHandle);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledHandle.ReleaseAsync(cancelled.Token));
        Assert.False(cancelledHandle.Released);
        Assert.Null(await store.AcquireAsync("cancel-lock", ttl, token));

        await cancelledHandle.DisposeAsync();
        Assert.True(cancelledHandle.Released);
        var reacquired = await store.AcquireAsync("cancel-lock", ttl, token);
        Assert.NotNull(reacquired);
        Assert.True(await store.ReleaseAsync("cancel-lock", reacquired, token));

        var errorHandle = await store.Lock("error-lock", ttl).AcquireAsync(token);
        Assert.NotNull(errorHandle);
        failNextRelease = true;
        await Assert.ThrowsAsync<IOException>(() => errorHandle.ReleaseAsync(token));
        Assert.False(errorHandle.Released);
        Assert.Null(await store.AcquireAsync("error-lock", ttl, token));

        failNextRelease = false;
        await errorHandle.DisposeAsync();
        Assert.True(errorHandle.Released);
        var afterError = await store.AcquireAsync("error-lock", ttl, token);
        Assert.NotNull(afterError);
        Assert.True(await store.ReleaseAsync("error-lock", afterError, token));
    }

    private sealed class ReleaseFailingDriver(ICacheDriver inner, Func<bool> failRelease) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Release)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (failRelease())
                    throw new IOException("transient release failure");
            }
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class TokenRecordingDriver(ICacheDriver inner) : ICacheDriver, IInitializable
    {
        public StoreReach Reach => inner.Reach;
        public CancellationToken LastExecuteToken { get; private set; }
        public List<CancellationToken> ObservedExecuteTokens { get; } = [];

        public void Reset()
        {
            LastExecuteToken = default;
            ObservedExecuteTokens.Clear();
        }

        public Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            LastExecuteToken = cancellationToken;
            if (operation.Verb is not (CacheVerb.Put or CacheVerb.Release))
                ObservedExecuteTokens.Add(cancellationToken);
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class SpyCacheDriver(string? value) : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public int Calls { get; private set; }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(value is null ? null : new CacheEntry(value, TimeSpan.Zero));
        }
    }

    private sealed class PrunableCacheDriver(int deleted) : ICacheDriver, IInitializable
    {
        public StoreReach Reach => StoreReach.Process;
        public int Initializations { get; private set; }
        public CancellationToken LastToken { get; private set; }

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            Initializations++;
            return Task.CompletedTask;
        }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) => Task.FromResult<CacheEntry?>(null);

        public Task<int> PruneAsync(CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            return Task.FromResult(deleted);
        }
    }
}
