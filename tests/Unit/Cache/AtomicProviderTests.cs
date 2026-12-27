using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Tests.Support.Queue;
using Larasharp.Framework.Configuration;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class AtomicProviderTests
{
    [Theory]
    [InlineData("sync", "pgsql", true, true, "none", "array", "jobs")]
    [InlineData("sync", "sqlite", true, true, "none", "array", "jobs")]
    [InlineData("redis", "pgsql", true, true, "queue", "array", "redis")]
    [InlineData("sync", "pgsql", true, true, "queue", "redis", "jobs")]
    [InlineData("sync", "sqlite", true, true, "cache", "redis", "jobs")]
    [InlineData("sync", "sqlite", true, true, "queue", "array", "redis")]
    [InlineData("sync", "sqlite", true, true, "queue", "custom", "custom")]
    [InlineData("shared", "sqlite", true, true, "none", "database", "error")]
    [InlineData("shared", "sqlite", true, true, "cache", "array", "redis")]
    [InlineData("shared", "sqlite", true, false, "none", "custom", "custom")]
    [InlineData("sync", "none", false, false, "none", "custom", "custom")]
    [InlineData("shared", "pgsql", false, true, "queue", "custom", "custom")]
    [InlineData("sync", "none", false, false, "cache", "null", "redis")]
    [InlineData("shared", "pgsql", false, true, "cache", "array", "redis")]
    [InlineData("sync", "pgsql", false, true, "queue", "database", "database")]
    [InlineData("sync", "sqlite", false, true, "cache", "database", "file")]
    [InlineData("sync", "sqlite", false, true, "queue", "database", "redis")]
    [InlineData("shared", "sqlite", false, true, "cache", "database", "redis")]
    [InlineData("shared", "pgsql", false, true, "none", "array", "database")]
    [InlineData("sync", "sqlite", false, true, "none", "null", "file")]
    [InlineData("shared", "sqlite", false, true, "none", "array", "error")]
    [InlineData("sync", "none", false, false, "none", "null", "memory")]
    [InlineData("sync", "pgsql", false, false, "none", "array", "memory")]
    [InlineData("shared", "none", false, false, "none", "array", "error")]
    [InlineData("shared", "pgsql", false, false, "none", "null", "error")]
    public async Task ChoosesStore(string queue, string database, bool jobs, bool cacheDatabase, string redis, string cache, string expected)
    {
        var services = new ServiceCollection();
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["QUEUE_CONNECTION"] = queue,
            ["CACHE_STORE"] = cache,
            ["REDIS_CONNECTION"] = redis == "none" ? "" : "localhost",
            ["DB_CONNECTION"] = database == "sqlite" ? "sqlite" : "pgsql",
            ["DB_DATABASE"] = "test.sqlite",
            ["DB_PASSWORD"] = database == "none" ? "" : "test",
        });
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System).AddSingleton<JobRegistry>().AddLogging();
        new CacheServiceProvider().Register(services);
        var queueProvider = new QueueServiceProvider();
        queueProvider.Register(services);
        new RedisServiceProvider(options).Register(services);
        new RedisCacheServiceProvider().Register(services);
        if (redis == "queue")
            new RedisQueueServiceProvider().Register(services);
        if (queue == "shared")
            services.AddSingleton(new QueueConnection("shared", new FakeQueueDriver { Reach = StoreReach.Everywhere }));
        if (database != "none")
        {
            services.AddSingleton<IDatabaseManager>(_ => database == "sqlite"
                ? new DatabaseManager(new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
                    new SqliteConnectionOptions("default", Path.Combine(fixture.Root, "test.sqlite")))
                : new DatabaseManager(new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() },
                    PostgresConnectionOptions.FromConnectionString("default", "Host=localhost;Database=test;Username=test")));
            services.AddSingleton<PackageSqlFiles>();
        }
        if (jobs)
            new DatabaseQueueServiceProvider().Register(services);
        if (cacheDatabase)
            new DatabaseCacheServiceProvider().Register(services);
        var custom = new CustomCache();
        services.AddKeyedSingleton<ICacheDriver>("custom", custom);
        await using var provider = services.BuildServiceProvider();
        if (expected == "error")
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                queueProvider.BootAsync(provider, TestContext.Current.CancellationToken)).ConfigureAwait(true);
            Assert.Contains("The queue connection 'shared'", error.Message, StringComparison.Ordinal);
            Assert.Contains("CACHE_STORE", error.Message, StringComparison.Ordinal);
            return;
        }
        Assert.Single(provider.GetServices<Framework.Foundation.AtomicStoreCandidate>(), candidate => candidate.Order == 6);
        var store = provider.GetRequiredService<IAtomicStore>();
        Assert.Equal(expected, Name(store));
    }

    private static string Name(IAtomicStore store) => store switch
    {
        Framework.Queue.Locks.DatabaseAtomicStore => "jobs",
        CacheAtomicStore { Driver: CustomCache } => "custom",
        Framework.Foundation.MemoryAtomicStore => "memory",
        CacheAtomicStore { Driver: DatabaseCache, Reach: StoreReach.Machine } => "file",
        CacheAtomicStore { Driver: DatabaseCache } => "database",
        CacheAtomicStore { Driver: RedisCache } or RedisScriptStore => "redis",
        _ => throw new InvalidOperationException(store.GetType().Name),
    };

    private sealed class CustomCache : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Everywhere;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<CacheEntry?>(null);
        }
    }
}
