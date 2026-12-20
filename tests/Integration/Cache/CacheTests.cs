using Larasharp.Framework.Cache.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Xunit;
using Npgsql;
using StackExchange.Redis;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CacheTests
{
    [Fact(DisplayName = "LS-007__cache")]
    public async Task ArrayContract()
    {
        await Contract(new ArrayCache());
    }

    public static bool DatabaseEnabled => Environment.GetEnvironmentVariable("DRIVER_POSTGRES") != null;
    public static bool RedisEnabled => Environment.GetEnvironmentVariable("DRIVER_REDIS") != null;

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task NamedDatabaseStoreWorksWithArrayDefault()
    {
        using var fixture = new Fixture();
        Assert.Equal("array", fixture.Config.Cache.Store);
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        services.AddSingleton(_ => NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!));
        var module = new CacheServiceProvider();
        module.Register(services);
        await using var provider = services.BuildServiceProvider();
        await module.BootAsync(provider, TestContext.Current.CancellationToken);
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<CacheManager>();
        var key = Guid.NewGuid().ToString();
        await manager.Store("database").PutAsync(key, "stored", TimeSpan.FromMinutes(1));
        Assert.Equal("stored", await manager.Store("database").GetAsync(key));
        Assert.Null(await manager.Store().GetAsync(key));
        Assert.True(await manager.Store("database").ForgetAsync(key));
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task DatabaseContract()
    {
        await using var source = NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!);
        var backend = new PostgresCache(source);
        await backend.InitializeAsync();
        await Contract(backend);
        var cache = new CacheStore(backend, Guid.NewGuid().ToString(), () => DateTimeOffset.UnixEpoch);
        await cache.PutAsync("expired", "value", TimeSpan.FromSeconds(1));
        Assert.True(await backend.PruneAsync(DateTimeOffset.UnixEpoch.AddSeconds(1),
            TestContext.Current.CancellationToken) > 0);
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task RedisContract()
    {
        using var connection = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        await Contract(new RedisCache(connection.GetDatabase()));
    }

    [Fact]
    public async Task NullDiscardsAndCannotClaimLocks()
    {
        var cache = new CacheStore(new NullCache(), "test", () => DateTimeOffset.UnixEpoch);
        var ttl = TimeSpan.FromMinutes(1);
        await cache.PutAsync("key", "value", ttl);
        Assert.Null(await cache.GetAsync("key"));
        Assert.False(await cache.AddAsync("key", "value", ttl));
        Assert.Null(await cache.AcquireAsync("key", ttl));
        Assert.Equal(0, await cache.IncrementAsync("key", ttl));
    }

    private static async Task Contract(ICacheDriver backend)
    {
        var now = DateTimeOffset.UnixEpoch;
        var scope = Guid.NewGuid().ToString();
        var cache = new CacheStore(backend, scope, () => now);
        var other = new CacheStore(backend, scope + "b", () => now);
        var ttl = TimeSpan.FromMinutes(1);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            cache.PutAsync("key", "value", TimeSpan.Zero)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.RememberAsync("key", ttl, () => throw new InvalidOperationException())).ConfigureAwait(true);
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        await cache.PutAsync("key", "value", ttl).ConfigureAwait(true);
        Assert.Equal("value", await cache.RememberAsync("key", ttl, () => throw new InvalidOperationException()).ConfigureAwait(true));
        now += ttl;
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        Assert.Equal("fresh", await cache.RememberAsync("key", ttl, () => Task.FromResult("fresh")).ConfigureAwait(true));
        Assert.True(await cache.ForgetAsync("key").ConfigureAwait(true));
        Assert.False(await cache.ForgetAsync("key").ConfigureAwait(true));
        var adds = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => cache.AddAsync("key", "0", ttl))).ConfigureAwait(true);
        Assert.Single(adds, success => success);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => cache.IncrementAsync("key", ttl))).ConfigureAwait(true);
        Assert.Equal("12", await cache.GetAsync("key").ConfigureAwait(true));
        now += TimeSpan.FromSeconds(30);
        Assert.Equal(13, await cache.IncrementAsync("key", ttl).ConfigureAwait(true));
        now += TimeSpan.FromSeconds(30);
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        Assert.Equal(1, await cache.IncrementAsync("key", ttl).ConfigureAwait(true));
        var owner = await cache.AcquireAsync("key", ttl).ConfigureAwait(true);
        Assert.NotNull(owner);
        Assert.Null(await cache.AcquireAsync("key", ttl).ConfigureAwait(true));
        if (backend is RedisCache)
        {
            Assert.True(await cache.ReleaseAsync("key", owner).ConfigureAwait(true));
            owner = await cache.AcquireAsync("key", TimeSpan.FromMilliseconds(1)).ConfigureAwait(true);
            Assert.NotNull(owner);
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }
        now += ttl;
        var replacement = await cache.AcquireAsync("key", ttl).ConfigureAwait(true);
        Assert.NotNull(replacement);
        Assert.False(await cache.ReleaseAsync("key", owner).ConfigureAwait(true));
        await other.PutAsync("key", "other", ttl).ConfigureAwait(true);
        await cache.PutAsync("key", "value", ttl).ConfigureAwait(true);
        await cache.ClearAsync().ConfigureAwait(true);
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        Assert.Equal("other", await other.GetAsync("key").ConfigureAwait(true));
        Assert.True(await cache.ReleaseAsync("key", replacement).ConfigureAwait(true));
        await other.ClearAsync().ConfigureAwait(true);
    }
}
