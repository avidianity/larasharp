using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class CacheManagerTests
{
    [Fact]
    public async Task DefaultDriverBootsAndNamedStoresRemainIsolated()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        using var custom = new CustomCache();
        services.AddKeyedSingleton<ICacheDriver>(fixture.Config.Get<CacheOptions>().Store, custom);
        var module = new CacheServiceProvider();
        module.Register(services);
        services.AddCacheDriver<ArrayCache>("scratch");
        using var provider = services.BuildServiceProvider();
        await module.BootAsync(provider, TestContext.Current.CancellationToken);
        using var scope = provider.CreateScope();
        var manager = scope.ServiceProvider.GetRequiredService<CacheManager>();
        var store = scope.ServiceProvider.GetRequiredService<CacheStore>();
        var ttl = TimeSpan.FromMinutes(1);
        await store.PutAsync("id", "default", ttl, TestContext.Current.CancellationToken);
        await manager.Store("scratch").PutAsync("id", "scratch", ttl, TestContext.Current.CancellationToken);
        Assert.Equal("default", await manager.Store().GetAsync("id", TestContext.Current.CancellationToken));
        Assert.Equal("scratch", await manager.Store("scratch").GetAsync("id", TestContext.Current.CancellationToken));
        Assert.Null(await manager.Store("null").GetAsync("id", TestContext.Current.CancellationToken));
    }

    private sealed class CustomCache : ICacheDriver, IInitializable, IDisposable
    {
        public StoreReach Reach => StoreReach.Process;
        private ArrayCache? cache;

        public Task InitializeAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            cache = new ArrayCache();
            return Task.CompletedTask;
        }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            (cache ?? throw new InvalidOperationException()).ExecuteAsync(operation, cancellationToken);

        public void Dispose() => cache?.Dispose();
    }
}
