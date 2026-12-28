using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Redis;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Unit.Configuration;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class LockStartupTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EitherPackageAloneOffersProcessLocks(bool queue)
    {
        IServiceProviderModule module = queue ? new QueueServiceProvider() : new CacheServiceProvider();
        var services = new ServiceCollection();
        module.Register(services);
        using var provider = services.BuildServiceProvider();
        Assert.Equal(StoreReach.Process, provider.GetRequiredService<IAtomicStore>().Reach);
    }

    [Fact]
    public async Task TestHostCanExerciseSharedFeatures()
    {
        var app = TestApplication.Create().Build();
        await using var lifetime = app.ConfigureAwait(true);
        Assert.Equal(StoreReach.Everywhere, app.Services.GetRequiredService<IAtomicStore>().Reach);
    }

    [Theory]
    [InlineData("QUEUE_CONNECTION", "database")]
    [InlineData("QUEUE_CONNECTION", "redis")]
    [InlineData("CACHE_STORE", "database")]
    [InlineData("CACHE_STORE", "redis")]
    public async Task MissingPackageNamesTheSetting(string setting, string value)
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [setting] = value,
            ["DB_PASSWORD"] = "test",
            ["REDIS_CONNECTION"] = "localhost",
        });
        var services = new ServiceCollection().AddSingleton(options).AddSingleton(TimeProvider.System).AddLogging().AddSingleton<JobRegistry>();
        IServiceProviderModule module = setting == "CACHE_STORE" ? new CacheServiceProvider() : new QueueServiceProvider();
        module.Register(services);
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => module.BootAsync(provider, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        Assert.Contains($"{setting}={value}", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("QUEUE_CONNECTION", "redis", "REDIS_CONNECTION")]
    [InlineData("CACHE_STORE", "redis", "REDIS_CONNECTION")]
    public void MissingServerNamesTheSetting(string setting, string value, string missing)
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName,
            new Dictionary<string, string>(StringComparer.Ordinal) { [setting] = value, [missing] = "", ["DB_CONNECTION"] = "pgsql" });
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new RedisServiceProvider(options).Register(services);
        new RedisCacheServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);
        new DatabaseCacheServiceProvider().Register(services);
        new DatabaseQueueServiceProvider().Register(services);
        new CacheServiceProvider().Register(services);
        new QueueServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidDataException>(() => ConfigurationServiceProvider.CheckSettings(provider, TestContext.Current.CancellationToken));
        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("QUEUE_CONNECTION")]
    [InlineData("CACHE_STORE")]
    public async Task MissingDatabasePasswordStopsTheStartup(string setting)
    {
        using var fixture = new Fixture();
        var options = ApplicationOptions.Load(fixture.PathName,
            new Dictionary<string, string>(StringComparer.Ordinal) { [setting] = "database", ["DB_PASSWORD"] = "", ["DB_CONNECTION"] = "pgsql" });
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => DatabaseSettingsTests.StartAsync(options, includePackages: true)).ConfigureAwait(true);
        Assert.Contains("DB_PASSWORD", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NamedConnectionFailsAtBootEvenWithExplicitStore()
    {
        using var fixture = new Fixture();
        var services = new ServiceCollection().AddSingleton(ApplicationOptions.Load(fixture.PathName))
            .AddSingleton(TimeProvider.System).AddLogging().AddSingleton<JobRegistry>();
        var queue = new QueueServiceProvider();
        queue.Register(services);
        services.AddSingleton(new QueueConnection("orders", new FakeQueueDriver { Reach = StoreReach.Everywhere }));
        services.AddSingleton<IAtomicStore>(new Framework.Foundation.MemoryAtomicStore(TimeProvider.System));
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(true);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.BootAsync(provider, TestContext.Current.CancellationToken)).ConfigureAwait(true);
        Assert.Contains("orders", error.Message, StringComparison.Ordinal);
    }
}
