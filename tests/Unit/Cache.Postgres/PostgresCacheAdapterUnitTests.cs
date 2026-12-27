using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Cache.Postgres;

public sealed class PostgresCacheAdapterUnitTests
{
    [Fact]
    public async Task ServiceProviderWiresDatabaseDriverValidatesNullsAndSupportsAddCacheDriverOverride()
    {
        var providerModule = new PostgresCacheServiceProvider();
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
        Assert.IsType<PostgresCache>(wired.GetRequiredKeyedService<ICacheDriver>("database"));
    }

    [Theory]
    [InlineData("delete")]
    [InlineData("set")]
    [InlineData("PUT")]
    [InlineData("")]
    public async Task ExecuteAsyncRejectsNullOperationUnknownVerbsAndPreCancelledPrune(string badVerb)
    {
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var cache = new PostgresCache(central.Files);

        await Assert.ThrowsAsync<ArgumentNullException>(() => cache.ExecuteAsync(null!));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            cache.ExecuteAsync(new CacheOperation("data:app", "k", badVerb, "", 1000, 2000)));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            cache.PruneAsync(DateTimeOffset.UnixEpoch, cancelled.Token));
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

        await tenantA.PutAsync("profile", "alice", TimeSpan.FromMinutes(5));
        await tenantB.GetAsync("profile");
        await tenantA.AcquireAsync("profile", TimeSpan.FromSeconds(15));
        await tenantA.ClearAsync();

        Assert.Equal(4, driver.Operations.Count);
        Assert.Equal("data:app:prod:tenant-a", driver.Operations[0].Scope);
        Assert.Equal("put", driver.Operations[0].Verb);
        Assert.Equal("data:app:prod:tenant-b", driver.Operations[1].Scope);
        Assert.Equal("get", driver.Operations[1].Verb);
        Assert.Equal("locks:app:prod:tenant-a", driver.Operations[2].Scope);
        Assert.Equal("add", driver.Operations[2].Verb);
        Assert.Equal("data:app:prod:tenant-a", driver.Operations[3].Scope);
        Assert.Equal("clear", driver.Operations[3].Verb);
    }

    private sealed class CapturingCacheDriver : ICacheDriver
    {
        public List<CacheOperation> Operations { get; } = [];

        public Task<string?> ExecuteAsync(CacheOperation operation)
        {
            Operations.Add(operation);
            return Task.FromResult<string?>(operation.Value);
        }
    }
}
