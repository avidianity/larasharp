using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Broadcasting;
using Larasharp.Framework.Broadcasting.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Redis.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

public sealed class AppInstanceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void InstanceIsEmptyByDefaultAndKeysKeepTheirNames()
    {
        using var fixture = new Fixture();

        Assert.Equal("", fixture.Config.Get<AppOptions>().Instance);
        Assert.Equal("Larasharp:local", fixture.Config.Get<AppOptions>().KeyScope);
        Assert.DoesNotContain("APP_INSTANCE", fixture.Config.Display.Keys);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("Cell")]
    [InlineData("1cell")]
    [InlineData("-cell")]
    [InlineData("cell_a")]
    [InlineData("cell:a")]
    [InlineData("cell a")]
    [InlineData("a234567890123456789012345678901x")]
    public void RefusesNamesThatAreNotSafeInKeys(string instance)
    {
        var error = Assert.Throws<InvalidDataException>(() => Options(instance).Get<AppOptions>());
        Assert.Equal("APP_INSTANCE", error.Message);
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("cell-2")]
    [InlineData("a23456789012345678901234567890x")]
    public void AcceptsSafeNames(string instance) => Assert.Equal(instance, Options(instance).Get<AppOptions>().Instance);

    [Fact]
    public void ApplicationCodeThatReplacesTheOptionsCannotLoseTheInstance()
    {
        var options = Options("cell-a").Configure(config => config.Change<AppOptions>((_, _) => new AppOptions("Renamed", "testing")));

        Assert.Equal("cell-a", options.Get<AppOptions>().Instance);
        Assert.Equal("Renamed:testing@cell-a", options.Get<AppOptions>().KeyScope);
    }

    [Fact]
    public async Task CacheAndMaintenanceKeysCarryTheInstanceOnlyWhenItIsSet()
    {
        Assert.Equal(["data:Larasharp:local", "data:maintenance:Larasharp:local"], await CacheScopesAsync(""));
        Assert.Equal(["data:Larasharp:local@cell-a", "data:maintenance:Larasharp:local@cell-a"], await CacheScopesAsync("cell-a"));
    }

    [Theory]
    [InlineData("", "app:")]
    [InlineData("cell-a", "app:cell-a:")]
    public async Task BroadcastChannelsCarryTheInstanceOnlyWhenItIsSet(string instance, string prefix)
    {
        var redis = new FakeRedisConnection();
        var services = new ServiceCollection();
        services.AddSingleton(Options(instance, "BROADCAST_CONNECTION=redis\nREDIS_CONNECTION=localhost:6379\nBROADCAST_REDIS_PREFIX=app:\n"));
        services.AddSingleton(new AppOptions("Demo", "testing"));
        services.AddSingleton<IRedisConnection>(redis);
        new RedisBroadcastingServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredKeyedService<IBroadcastDriver>("redis")
            .BroadcastAsync(BroadcastMessage.Prepare(["news"], "Ping", new Dictionary<string, object?>()), Token);
        await provider.GetRequiredService<IBroadcastBackplane>()
            .PublishAsync(new BroadcastBackplaneMessage("n1", ["news"], "Ping", "{}", null), Token);

        Assert.Equal([prefix + "news", prefix + RedisBroadcastBackplane.DefaultChannel], redis.Published.Select(item => item.Channel));
    }

    [Fact]
    public async Task KeyIdentityKeepsLockScopeWhileRuntimeEnvironmentChanges()
    {
        var recorder = new ScopeRecorder();
        var services = new ServiceCollection().AddSingleton(Options("cell-a"));
        services.AddKeyedSingleton<ICacheDriver>("array", recorder);
        new CacheServiceProvider().Register(services);
        services.AddSingleton(new AppOptions("Demo", "testing"));
        await using var provider = services.BuildServiceProvider();
        Assert.True(provider.RequireSettings<AppOptions>().IsTesting);
        Assert.Equal("cell-a", provider.KeyIdentity()?.Instance);
        await provider.GetRequiredService<IAtomicStore>().ForgetAsync("key", Token);
        Assert.Equal("locks::atomic:Larasharp:local", Assert.Single(recorder.Scopes));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ResolvingCacheOrIdentityFreezesTheInstallation(bool cache)
    {
        var store = Options("cell-a");
        var services = new ServiceCollection().AddSingleton(store).AddSingleton(new Clock());
        new CacheServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        if (cache)
            await scope.ServiceProvider.GetRequiredService<CacheStore>().PutAsync("key", "kept", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
        else
            Assert.Equal("cell-a", scope.ServiceProvider.KeyIdentity()?.Instance);
        Assert.Throws<InvalidOperationException>(() => store.Change<AppOptions>((app, _) => app with { Name = "Changed" }));
        if (cache)
        {
            using var next = provider.CreateScope();
            Assert.Equal("kept", await next.ServiceProvider.GetRequiredService<CacheStore>().GetAsync("key", TestContext.Current.CancellationToken));
        }
    }

    private static SettingsStore Options(string instance, string extra = "")
    {
        using var fixture = new Fixture();
        File.AppendAllText(fixture.PathName, $"\nAPP_INSTANCE={instance}\n{extra}");
        return SettingsStore.Load(fixture.PathName);
    }

    private static async Task<string[]> CacheScopesAsync(string instance)
    {
        var recorder = new ScopeRecorder();
        var services = new ServiceCollection();
        services.AddSingleton(Options(instance, "MAINTENANCE_DRIVER=cache\n"));
        services.AddSingleton(new Clock());
        services.AddKeyedSingleton<ICacheDriver>("array", recorder);
        new CacheServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var disposal = provider.ConfigureAwait(false);
        var scope = provider.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
            await scope.ServiceProvider.GetRequiredService<CacheStore>().GetAsync("id").ConfigureAwait(false);
        await provider.GetRequiredService<IMaintenanceMode>().IsActiveAsync(Token).ConfigureAwait(false);
        return [.. recorder.Scopes];
    }

    private sealed class ScopeRecorder : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public List<string> Scopes { get; } = [];

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Scopes.Add(operation.Scope);
            return Task.FromResult<CacheEntry?>(null);
        }
    }
}
