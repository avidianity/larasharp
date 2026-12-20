using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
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
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.RememberAsync("key", subMillisecond, () => Task.FromResult("fresh")));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => cache.AcquireAsync("key", subMillisecond));
        Assert.Equal(0, driver.Calls);

        await cache.PutAsync("key", "value", TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, driver.Calls);
    }

    [Fact]
    public async Task ArrayCacheRejectsUnknownVerb()
    {
        var cache = new ArrayCache();
        var operation = new CacheOperation("data:unit", "key", "bogus", "value", 0, 1000);
        await Assert.ThrowsAsync<ArgumentException>("operation", () => cache.ExecuteAsync(operation));
        Assert.Null(await cache.ExecuteAsync(new CacheOperation("data:unit", "key", "get", "", 0, 0)));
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
        Assert.Throws<ArgumentNullException>("backend", () => new CacheStore(null!, "unit", () => DateTimeOffset.UnixEpoch));
        Assert.Throws<ArgumentNullException>("clock", () => new CacheStore(new ArrayCache(), "unit", null!));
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
