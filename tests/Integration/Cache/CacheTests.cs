using Larasharp.Framework.Configuration;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;
using StackExchange.Redis;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CacheTests
{
    [Fact(DisplayName = "LS-007__cache")]
    public async Task ArrayContract()
    {
        using var cache = new ArrayCache();
        await Contract(cache);
    }

    public static bool DatabaseEnabled => Environment.GetEnvironmentVariable("DRIVER_POSTGRES") != null;
    public static bool RedisEnabled => Environment.GetEnvironmentVariable("DRIVER_REDIS") != null;

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task NamedDatabaseStoreWorksWithArrayDefault()
    {
        using var fixture = new Fixture();
        Assert.Equal("array", fixture.Config.Get<CacheOptions>().Store);
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        var central = await CacheSchema.OpenAsync();
        await using var centralLifetime = central.ConfigureAwait(true);
        central.AddTo(services);
        var module = new CacheServiceProvider();
        module.Register(services);
        new DatabaseCacheServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        await module.BootAsync(provider, TestContext.Current.CancellationToken);
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<CacheManager>();
        var key = Guid.NewGuid().ToString();
        await manager.Store("database").PutAsync(key, "stored", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        Assert.Equal("stored", await manager.Store("database").GetAsync(key, TestContext.Current.CancellationToken));
        Assert.Null(await manager.Store().GetAsync(key, TestContext.Current.CancellationToken));
        Assert.True(await manager.Store("database").ForgetAsync(key, TestContext.Current.CancellationToken));
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task DatabaseContract()
    {
        var central = await CacheSchema.OpenAsync();
        await using var centralLifetime = central.ConfigureAwait(true);
        var backend = new DatabaseCache(central.Files);
        await backend.InitializeAsync(TestContext.Current.CancellationToken);
        await Contract(backend);
        var scope = Guid.NewGuid().ToString();
        var cache = new CacheStore(backend, scope, () => DateTimeOffset.UnixEpoch);
        await cache.PutAsync("once", "value", TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        var later = new CacheStore(backend, scope, () => DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.Null(await later.GetAsync("once", TestContext.Current.CancellationToken));
        Assert.Null(await cache.GetAsync("once", TestContext.Current.CancellationToken));
        await cache.PutAsync("expired", "value", TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        Assert.True(await backend.PruneAsync(
            TestContext.Current.CancellationToken) > 0);
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public Task ReachableDatabaseWithoutCacheTablesFailsCacheHealthCheck() => WithoutCacheTables(async (central, backend, token) =>
    {
        using var command = central.Source.CreateCommand("SELECT 1");
        Assert.Equal(1, await command.ExecuteScalarAsync(token).ConfigureAwait(true));

        var health = await backend.CheckHealthAsync(new HealthCheckContext(), token).ConfigureAwait(true);

        Assert.Equal(HealthStatus.Unhealthy, health.Status);
        Assert.Contains("framework.cache_entries", health.Description, StringComparison.Ordinal);
    });

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public Task DatabasePruneRequiresPublishedTables() => WithoutCacheTables(async (_, backend, token) =>
    {
        Assert.Null(await backend.ExecuteAsync(new CacheOperation("data:empty", "key", CacheVerb.Get), token).ConfigureAwait(true));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => backend.PruneAsync(token)).ConfigureAwait(true);
        Assert.Equal("The table framework.cache_entries is missing. Run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- migrate'.", error.Message);
    });

    private static Task WithoutCacheTables(Func<CentralPostgres, DatabaseCache, CancellationToken, Task> test) =>
        TemplateDatabase.RunFreshAsync(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
        {
            var central = new CentralPostgres(database);
            await using var lifetime = central.ConfigureAwait(true);
            await test(central, new DatabaseCache(central.Files), TestContext.Current.CancellationToken).ConfigureAwait(true);
        }, TestContext.Current.CancellationToken);

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public Task DatabaseInitializeIsSafeUnderConcurrentColdStart() => TemplateDatabase.RunAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!,
        async database =>
        {
            var central = new CentralPostgres(database);
            await using (central.ConfigureAwait(true))
            {
                await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => new DatabaseCache(central.Files).InitializeAsync(TestContext.Current.CancellationToken))).ConfigureAwait(true);
            }
        },
        TestContext.Current.CancellationToken);

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task DatabaseEntryStaysWhenTheCallerRollsBack()
    {
        var central = await CacheSchema.OpenAsync();
        await using var centralLifetime = central.ConfigureAwait(true);
        var cache = new CacheStore(new DatabaseCache(central.Files), Guid.NewGuid().ToString(), () => DateTimeOffset.UnixEpoch);

        await Assert.ThrowsAsync<InvalidOperationException>(() => central.Databases.CentralConnection().TransactionAsync<bool>(async _ =>
        {
            await cache.PutAsync("key", "value", TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            throw new InvalidOperationException("roll back");
        }, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("value", await cache.GetAsync("key", TestContext.Current.CancellationToken));
        await cache.ClearAsync(TestContext.Current.CancellationToken);
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(DatabaseEnabled))]
    public async Task DatabaseForgetRemovesExpiredRow()
    {
        var central = await CacheSchema.OpenAsync();
        await using var centralLifetime = central.ConfigureAwait(true);
        var backend = new DatabaseCache(central.Files);
        var scope = Guid.NewGuid().ToString();
        var cache = new CacheStore(backend, scope, () => DateTimeOffset.UnixEpoch);
        await cache.PutAsync("stale", "value", TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        await Task.Delay(60, TestContext.Current.CancellationToken);
        var later = new CacheStore(backend, scope, () => DateTimeOffset.UnixEpoch.AddSeconds(1));
        Assert.False(await later.ForgetAsync("stale", TestContext.Current.CancellationToken));
        using var count = central.Source.CreateCommand("SELECT COUNT(*) FROM framework.cache_entries WHERE scope = $1 AND key = $2");
        count.Parameters.AddWithValue("data:" + scope);
        count.Parameters.AddWithValue("stale");
        Assert.Equal(0L, (long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task RedisContract()
    {
        using var connection = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        var backend = new RedisCache(connection.GetDatabase());
        await Contract(backend);
        using var other = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        var scope = Guid.NewGuid().ToString();
        var first = new CacheStore(backend, scope, () => DateTimeOffset.UnixEpoch);
        var fast = new CacheStore(new RedisCache(other.GetDatabase()), scope, () => DateTimeOffset.UnixEpoch.AddSeconds(61));
        var window = TimeSpan.FromSeconds(2);
        Assert.True(await first.AddAsync("claim", "owner", window, TestContext.Current.CancellationToken));
        Assert.False(await fast.AddAsync("claim", "other", window, TestContext.Current.CancellationToken));
        var ttl = TimeSpan.FromMinutes(1);
        const long largeBase = 1L << 55;
        await first.PutAsync("big", largeBase.ToString(System.Globalization.CultureInfo.InvariantCulture), ttl, TestContext.Current.CancellationToken);
        Assert.Equal(largeBase + 1, await first.IncrementAsync("big", 1, ttl, TestContext.Current.CancellationToken));
        var owner = await first.AcquireAsync("lease", ttl, TestContext.Current.CancellationToken);
        Assert.NotNull(owner);
        Assert.Null(await fast.AcquireAsync("lease", ttl, TestContext.Current.CancellationToken));
        Assert.True(await first.ReleaseAsync("lease", owner, TestContext.Current.CancellationToken));
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task IsolatesRedisApplicationKeys()
    {
        await using var first = RedisServices();
        await using var second = RedisServices();
        using var firstScope = first.CreateScope();
        using var secondScope = second.CreateScope();
        var one = firstScope.ServiceProvider.GetRequiredService<IDatabase>();
        var two = secondScope.ServiceProvider.GetRequiredService<IDatabase>();
        await one.StringSetAsync("status", "one", TimeSpan.FromMinutes(1));
        await two.StringSetAsync("status", "two", TimeSpan.FromMinutes(1));
        Assert.Equal("one", (string?)await one.StringGetAsync("status"));
        Assert.Equal("two", (string?)await two.StringGetAsync("status"));
        await one.KeyDeleteAsync("status");
        await two.KeyDeleteAsync("status");
    }

    [Trait("Category", "Integration")]
    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(RedisEnabled))]
    public async Task RedisHealthCheckReportsHealthy()
    {
        await using var provider = RedisServices(enableHealthCheck: true);
        var health = provider.GetRequiredService<HealthCheckService>();
        var report = await health.CheckHealthAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, report.Status);
        Assert.Equal(HealthStatus.Healthy, report.Entries["redis"].Status);
    }

    private static ServiceProvider RedisServices(bool enableHealthCheck = false)
    {
        using var fixture = new Fixture();
        var settings = File.ReadAllText(fixture.PathName)
            .Replace("APP_NAME=Larasharp", $"APP_NAME={Guid.NewGuid():N}", StringComparison.Ordinal)
            .Replace("# REDIS_CONNECTION=localhost:6379", "REDIS_CONNECTION=" + Environment.GetEnvironmentVariable("DRIVER_REDIS"), StringComparison.Ordinal);
        if (enableHealthCheck)
        {
            settings = settings.Replace("CACHE_STORE=array", "CACHE_STORE=redis", StringComparison.Ordinal);
        }

        File.WriteAllText(fixture.PathName, settings);
        var services = new ServiceCollection();
        services.AddLogging();
        var options = SettingsStore.Load(fixture.PathName);
        new ConfigurationServiceProvider(options).Register(services);
        new RedisServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task NullDiscardsAndCannotClaimLocks()
    {
        var cache = new CacheStore(new NullCache(), "test", () => DateTimeOffset.UnixEpoch);
        var ttl = TimeSpan.FromMinutes(1);
        await cache.PutAsync("key", "value", ttl, TestContext.Current.CancellationToken);
        Assert.Null(await cache.GetAsync("key", TestContext.Current.CancellationToken));
        Assert.False(await cache.AddAsync("key", "value", ttl, TestContext.Current.CancellationToken));
        Assert.Null(await cache.AcquireAsync("key", ttl, TestContext.Current.CancellationToken));
        Assert.Equal(0, await cache.IncrementAsync("key", ttl, TestContext.Current.CancellationToken));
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
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            cache.RememberAsync("key", TimeSpan.Zero, () => throw new InvalidOperationException())).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            backend.ExecuteAsync(new CacheOperation("data:" + scope, "key", (CacheVerb)999, "", TimeSpan.FromMilliseconds(1000)))).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.RememberAsync("key", ttl, () => throw new InvalidOperationException())).ConfigureAwait(true);
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        await cache.PutAsync("key", "value", TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        Assert.Equal("value", await cache.RememberAsync("key", ttl, () => throw new InvalidOperationException()).ConfigureAwait(true));
        await Task.Delay(TimeSpan.FromMilliseconds(1100), TestContext.Current.CancellationToken).ConfigureAwait(true);
        now += ttl;
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        Assert.Equal("fresh", await cache.RememberAsync("key", ttl, () => Task.FromResult("fresh")).ConfigureAwait(true));
        Assert.True(await cache.ForgetAsync("key").ConfigureAwait(true));
        Assert.False(await cache.ForgetAsync("key").ConfigureAwait(true));
        var adds = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => cache.AddAsync("key", "0", TimeSpan.FromSeconds(2)))).ConfigureAwait(true);
        Assert.Single(adds, success => success);
        await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => cache.IncrementAsync("key", ttl))).ConfigureAwait(true);
        Assert.Equal("12", await cache.GetAsync("key").ConfigureAwait(true));
        now += TimeSpan.FromSeconds(1);
        Assert.Equal(13, await cache.IncrementAsync("key", ttl).ConfigureAwait(true));
        Assert.Equal(18, await cache.IncrementAsync("key", 5, ttl).ConfigureAwait(true));
        Assert.Equal(15, await cache.DecrementAsync("key", 3, ttl).ConfigureAwait(true));
        Assert.Equal(14, await cache.DecrementAsync("key", ttl).ConfigureAwait(true));
        await Task.Delay(TimeSpan.FromMilliseconds(2100), TestContext.Current.CancellationToken).ConfigureAwait(true);
        now += TimeSpan.FromSeconds(1);
        Assert.Null(await cache.GetAsync("key").ConfigureAwait(true));
        Assert.Equal(1, await cache.IncrementAsync("key", ttl).ConfigureAwait(true));
        var owner = await cache.AcquireAsync("key", ttl).ConfigureAwait(true);
        Assert.NotNull(owner);
        Assert.Null(await cache.AcquireAsync("key", ttl).ConfigureAwait(true));
        Assert.True(await cache.ReleaseAsync("key", owner).ConfigureAwait(true));
        owner = await cache.AcquireAsync("key", TimeSpan.FromMilliseconds(500)).ConfigureAwait(true);
        Assert.NotNull(owner);
        await Task.Delay(TimeSpan.FromMilliseconds(600), TestContext.Current.CancellationToken).ConfigureAwait(true);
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
