using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Cache.Database;

public sealed class DatabaseCacheAdapterUnitTests
{
    [Theory]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public void LockQueriesChangeOnlyTheTable(string dialect)
    {
        var assembly = typeof(DatabaseCache).Assembly;
        var prefix = $"Larasharp.Framework.Cache.Sql.{dialect}.";
        var queries = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(name => name[prefix.Length..]).Where(name => !name.StartsWith("lock_", StringComparison.Ordinal)
                && !name.StartsWith("migrations.", StringComparison.Ordinal) && name is not ("schema.sql" or "clear.sql"));
        Assert.NotEmpty(queries);
        foreach (var query in queries)
            Assert.Equal(Read(query).Replace("cache_entries", "cache_locks", StringComparison.Ordinal), Read("lock_" + query));

        string Read(string name)
        {
            using var stream = assembly.GetManifestResourceStream(prefix + name)!;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Trim();
        }
    }

    [Fact]
    public async Task ServiceProviderWiresDatabaseDriverValidatesNullsAndSupportsAddCacheDriverOverride()
    {
        var providerModule = new DatabaseCacheServiceProvider();
        Assert.Throws<ArgumentNullException>(() => providerModule.Register(null!));

        var overridden = new ServiceCollection();
        Assert.Throws<ArgumentException>(() => overridden.AddCacheDriver<CapturingCacheDriver>("   "));
        overridden.AddCacheDriver<CapturingCacheDriver>("database");
        providerModule.Register(overridden);
        await using (var custom = overridden.BuildServiceProvider())
            Assert.IsType<CapturingCacheDriver>(custom.GetRequiredKeyedService<ICacheDriver>("database"));

        var unconfigured = new ServiceCollection();
        providerModule.Register(unconfigured);
        await using (var broken = unconfigured.BuildServiceProvider())
            Assert.Throws<InvalidOperationException>(() => broken.GetRequiredKeyedService<ICacheDriver>("database"));

        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var configured = central.AddTo(new ServiceCollection());
        providerModule.Register(configured);
        await using var wired = configured.BuildServiceProvider();
        Assert.IsType<DatabaseCache>(wired.GetRequiredKeyedService<ICacheDriver>("database"));
    }

    [Theory]
    [InlineData(99)]
    [InlineData(100)]
    [InlineData(101)]
    [InlineData(102)]
    public async Task ExecuteAsyncRejectsNullOperationUnknownVerbsAndPreCancelledPrune(int badVerb)
    {
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var cache = new DatabaseCache(central.Files);

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.ExecuteAsync(null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.ExecuteAsync(new CacheOperation("data:app", "k", (CacheVerb)badVerb), TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.PruneAsync(cancelled.Token));
    }

    [Fact]
    public async Task CacheStoreIsolatesScopesAndLockNamespacesForDatabaseDriver()
    {
        var driver = new CapturingCacheDriver();
        var now = new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var root = new CacheStore(driver, "app:prod", () => now);

        Assert.Throws<ArgumentException>(() => new CacheStore(driver, " ", () => now));
        Assert.Throws<ArgumentException>(() => root.Scoped(" "));

        var tenantA = root.Scoped("tenant-a");
        var tenantB = root.Scoped("tenant-b");

        await tenantA.PutAsync("profile", "alice", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        await tenantB.GetAsync("profile", TestContext.Current.CancellationToken);
        await tenantA.AcquireAsync("profile", TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
        await tenantA.ClearAsync(TestContext.Current.CancellationToken);

        Assert.Equal(4, driver.Operations.Count);
        Assert.Equal("data:app:prod:tenant-a", driver.Operations[0].Scope);
        Assert.Equal(CacheVerb.Put, driver.Operations[0].Verb);
        Assert.Equal("data:app:prod:tenant-b", driver.Operations[1].Scope);
        Assert.Equal(CacheVerb.Get, driver.Operations[1].Verb);
        Assert.Equal("locks:app:prod:tenant-a", driver.Operations[2].Scope);
        Assert.Equal(CacheVerb.Add, driver.Operations[2].Verb);
        Assert.Equal("data:app:prod:tenant-a", driver.Operations[3].Scope);
        Assert.Equal(CacheVerb.Clear, driver.Operations[3].Verb);
    }

    private sealed class CapturingCacheDriver : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public List<CacheOperation> Operations { get; } = [];

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Operations.Add(operation);
            return Task.FromResult<CacheEntry?>(new CacheEntry(operation.Value, TimeSpan.Zero));
        }
    }
}
