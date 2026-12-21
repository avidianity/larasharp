using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class CacheStoreTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task RememberValidatesTtlBeforeReadingOrInvokingFactory(int seconds)
    {
        var driver = new SpyCacheDriver("cached");
        var cache = new CacheStore(driver, "unit", () => DateTimeOffset.UnixEpoch);
        var factoryCalled = false;
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () =>
            cache.RememberAsync("key", TimeSpan.FromSeconds(seconds), () =>
            {
                factoryCalled = true;
                return Task.FromResult("fresh");
            }));
        Assert.Equal(0, driver.Calls);
        Assert.False(factoryCalled);
    }

    [Fact]
    public async Task RejectsSubMillisecondTtlRegardlessOfClockPhase()
    {
        var driver = new SpyCacheDriver("cached");
        var cache = new CacheStore(driver, "unit", () => DateTimeOffset.UnixEpoch.AddTicks(9000));
        var subMillisecond = TimeSpan.FromTicks(2000);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.PutAsync("key", "value", subMillisecond));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.AddAsync("key", "value", subMillisecond));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.IncrementAsync("key", subMillisecond));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.DecrementAsync("key", subMillisecond));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.RememberAsync("key", subMillisecond, () => Task.FromResult("fresh")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.AcquireAsync("key", subMillisecond));
        Assert.Equal(0, driver.Calls);

        await cache.PutAsync("key", "value", TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, driver.Calls);
    }

    [Fact]
    public async Task ArrayCacheRejectsUnknownVerb()
    {
        using var cache = new ArrayCache();
        var operation = new CacheOperation("data:unit", "key", "bogus", "value", 0, 1000);
        await Assert.ThrowsAsync<ArgumentException>("operation", () => cache.ExecuteAsync(operation));
        Assert.Null(await cache.ExecuteAsync(new CacheOperation("data:unit", "key", "get", "", 0, 0)));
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
            await store.PutAsync("k1", "v1", TimeSpan.FromSeconds(10));
            Assert.Equal(1, cache.Count);
            clock.Advance(TimeSpan.FromSeconds(10));
            Assert.Null(await store.GetAsync("k1"));
            Assert.Equal(0, cache.Count);
        }

        using (var bounded = new ArrayCache(new MemoryCacheOptions { SizeLimit = 2 }))
        {
            var store = new CacheStore(bounded, "bounded", () => DateTimeOffset.UnixEpoch);
            var ttl = TimeSpan.FromMinutes(1);
            await store.PutAsync("a", "1", ttl);
            await store.PutAsync("b", "2", ttl);
            await store.PutAsync("c", "3", ttl);
            Assert.True(bounded.Count <= 2);
            Assert.Null(await store.GetAsync("c"));
        }

        var disposed = new ArrayCache();
        disposed.Dispose();
        disposed.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            disposed.ExecuteAsync(new CacheOperation("data:unit", "k", "get", "", 0, 0)));
        Assert.Throws<ObjectDisposedException>(() => disposed.Count);
    }

    [Fact]
    public async Task RedisCacheRejectsUnknownVerb()
    {
        var cache = new RedisCache(null!);
        var operation = new CacheOperation("data:unit", "key", "bogus", "value", 0, 1000);
        await Assert.ThrowsAsync<ArgumentException>("operation", () => cache.ExecuteAsync(operation));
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

        Assert.Equal(5, await store.IncrementAsync("hits", 5, ttl));
        Assert.Equal(3, await store.DecrementAsync("hits", 2, ttl));
        Assert.Equal(2, await store.DecrementAsync("hits", ttl));
        Assert.Equal(-1, await store.DecrementAsync("fresh", ttl));

        fake.AssertIncremented("hits", 5);
        fake.AssertDecremented("hits", 3);
        fake.AssertDecremented("hits", 2);
        fake.AssertDecremented("fresh", -1);
        Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("fresh"));
        await Assert.ThrowsAsync<OverflowException>(() => store.DecrementAsync("hits", long.MinValue, ttl));
    }

    [Theory]
    [InlineData("locks:unit", "get")]
    [InlineData("locks:unit", "put")]
    [InlineData("locks:unit", "forget")]
    [InlineData("locks:unit", "increment")]
    [InlineData("locks:unit", "clear")]
    [InlineData("data:unit", "release")]
    public async Task RedisCacheRejectsMismatchedVerbAndScope(string scope, string verb)
    {
        var cache = new RedisCache(null!);
        var operation = new CacheOperation(scope, "key", verb, "value", 0, 1000);
        await Assert.ThrowsAsync<ArgumentException>("operation", () => cache.ExecuteAsync(operation));
    }

    private sealed class SpyCacheDriver(string? value) : ICacheDriver
    {
        public int Calls { get; private set; }

        public Task<string?> ExecuteAsync(CacheOperation operation)
        {
            Calls++;
            return Task.FromResult(value);
        }
    }
}
