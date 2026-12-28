using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Contracts;
using Larasharp.Framework.Logging.Contracts;
using Larasharp.Framework.Logging.Drivers;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Framework.Telemetry;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Unit.Events;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit;

public sealed class DriverProvidersTests
{
    [Fact]
    public void AmbientTransactionRestoresPreviousScopeAndIsIdempotentOnDispose()
    {
        Assert.Throws<ArgumentNullException>(() => AmbientTransaction.Enter(null!));
        Assert.Null(AmbientTransaction.Current);

        var outer = new FakeTransaction("outer");
        var inner = new FakeTransaction("inner");
        using (var outerScope = AmbientTransaction.Enter(outer))
        {
            Assert.Same(outer, AmbientTransaction.Current);
            var innerScope = AmbientTransaction.Enter(inner);
            Assert.Same(inner, AmbientTransaction.Current);
            innerScope.Dispose();
            Assert.Same(outer, AmbientTransaction.Current);
            innerScope.Dispose();
            Assert.Same(outer, AmbientTransaction.Current);
            outerScope.Dispose();
            Assert.Null(AmbientTransaction.Current);
        }
        Assert.Null(AmbientTransaction.Current);
    }

    [Fact]
    public async Task AzureFilesystemProviderValidatesConfigurationAndResolvesDriver()
    {
        var missing = new ServiceCollection();
        missing.AddSingleton(EventDeferralTests.LocalOptions("FILESYSTEM_DISK=array"));
        new AzureFilesystemServiceProvider().Register(missing);
        await using (var root = missing.BuildServiceProvider())
        {
            var error = Assert.Throws<InvalidDataException>(() => root.GetRequiredKeyedService<IFilesystemDriver>("azure"));
            Assert.Equal("AZURE_STORAGE_CONNECTION is required.", error.Message);
        }

        var configured = new ServiceCollection();
        configured.AddSingleton(EventDeferralTests.LocalOptions(
            "FILESYSTEM_DISK=azure\nAZURE_STORAGE_CONNECTION=UseDevelopmentStorage=true\nAZURE_STORAGE_CONTAINER=uploads"));
        new AzureFilesystemServiceProvider().Register(configured);
        await using var provider = configured.BuildServiceProvider();
        Assert.IsType<AzureStorage>(provider.GetRequiredKeyedService<IFilesystemDriver>("azure"));
    }

    [Fact]
    public async Task PostgresAndRedisCacheProvidersResolveKeyedDrivers()
    {
        var services = new ServiceCollection();
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        central.AddTo(services);
        services.AddSingleton<ConnectionMultiplexer>(_ => throw new IOException("Redis unavailable"));
        new DatabaseCacheServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<DatabaseCache>(provider.GetRequiredKeyedService<ICacheDriver>("database"));
        var redis = provider.GetRequiredKeyedService<ICacheDriver>("redis");
        await Assert.ThrowsAsync<IOException>(() => redis.ExecuteAsync(new("data:test", "key", CacheVerb.Get), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueueBackendsWirePostgresStoresAndExplicitAtomicOverride()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(EventDeferralTests.LocalOptions("QUEUE_CONNECTION=sync"));
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddSingleton(new JobRegistry());
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        central.AddTo(services);
        new QueueServiceProvider().Register(services);
        new DatabaseQueueServiceProvider().Register(services);
        new RedisQueueServiceProvider().Register(services);

        await using (var provider = services.BuildServiceProvider())
        {
            var setup = provider.GetRequiredService<QueueSetup>();
            Assert.Contains(setup.Connections, c => c.Name == "database" && c.Driver is DatabaseQueueDriver);
            Assert.IsType<DatabaseAtomicStore>(setup.Atomics);
            Assert.IsType<DatabaseFailedJobStore>(setup.Failed);
            Assert.IsType<DatabaseBatchStore>(setup.Batches);
            Assert.Throws<InvalidOperationException>(() => QueueLua.Text("missing.lua"));
        }

        var overrideAtomics = new MemoryAtomicStore(new Clock());
        services.AddSingleton<IAtomicStore>(overrideAtomics);
        await using var withOverride = services.BuildServiceProvider();
        Assert.Same(overrideAtomics, withOverride.GetRequiredService<QueueSetup>().Atomics);
    }

    [Fact]
    public async Task PostgresQueueTransactionPredicatesHonorResourceIdentity()
    {
        var first = new CentralPostgres();
        await using var firstLifetime = first.ConfigureAwait(true);
        var second = new CentralPostgres();
        await using var secondLifetime = second.ConfigureAwait(true);
        var clock = new Clock();
        var driver = new DatabaseQueueDriver(first.Files, first.Databases);
        var otherDriver = new DatabaseQueueDriver(second.Files, second.Databases);
        var batches = new DatabaseBatchStore(first.Files, first.Databases, clock);
        var failed = new DatabaseFailedJobStore(first.Files, first.Databases);
        var atomics = new DatabaseAtomicStore(first.Files, first.Databases, clock);
        var txFirst = new FakeTransaction(first.Source);
        var txSecond = new FakeTransaction(second.Source);

        var otherAtomics = new DatabaseAtomicStore(second.Files, second.Databases, clock);
        var memoryAtomics = new MemoryAtomicStore(clock);
        var pgError = new PostgresException("unique violation", "ERROR", "ERROR", "23505");

        Assert.True(driver.JoinsTransaction(txFirst));
        Assert.False(driver.JoinsTransaction(txSecond));
        Assert.False(driver.LockRollsBack(atomics, txFirst, new InvalidOperationException()));
        Assert.False(driver.LockRollsBack(memoryAtomics, txFirst, pgError));
        Assert.False(driver.LockRollsBack(otherAtomics, txFirst, pgError));
        Assert.False(driver.LockRollsBack(atomics, txSecond, pgError));
        Assert.False(driver.LockRollsBack(atomics, null, pgError));
        Assert.True(driver.LockRollsBack(atomics, txFirst, pgError));
        Assert.True(batches.JoinsTransaction(txFirst));
        Assert.False(batches.JoinsTransaction(txSecond));
        Assert.True(batches.SharesTransaction(driver));
        Assert.False(batches.SharesTransaction(otherDriver));
        Assert.True(failed.SharesTransaction(driver));
        Assert.False(failed.SharesTransaction(otherDriver));
    }

    [Fact]
    public async Task TelemetryServiceProviderRegistersOpenTelemetryLogChannels()
    {
        Assert.Throws<ArgumentNullException>(() => new OpenTelemetryLogDriver(null!));
        var services = new ServiceCollection();
        services.AddSingleton(EventDeferralTests.LocalOptions("LOG_CHANNEL=otel\nOTEL_EXPORTER_OTLP_ENDPOINT=http://127.0.0.1:4317"));
        new TelemetryServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        var otel = provider.GetRequiredKeyedService<ILogDriver>("otel");
        var opentelemetry = provider.GetRequiredKeyedService<ILogDriver>("opentelemetry");
        Assert.IsType<OpenTelemetryLogDriver>(otel);
        Assert.IsType<OpenTelemetryLogDriver>(opentelemetry);
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            otel.WriteAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BootstrapServiceProviderRegistersPostgresHttpStoresForDatabaseCache()
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, "\nCACHE_STORE=database\nDB_PASSWORD=secret\n", TestContext.Current.CancellationToken);
        var options = SettingsStore.Load(fixture.PathName);
        var services = new ServiceCollection();
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        central.AddTo(services);
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddOptions<HttpOptions>();
        new BootstrapServiceProvider(options).Register(services);
        new DatabaseCacheServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();

        Assert.IsType<CacheThrottleStore>(provider.GetRequiredService<IThrottleStore>());
        Assert.IsType<CacheIdempotencyClaimStore>(provider.GetRequiredService<IIdempotencyClaimStore>());
    }

    private sealed class FakeTransaction(object? resource) : ITransactionContext
    {
        public object? Resource => resource;
        public void AfterCommit(Func<CancellationToken, Task> callback) { }
        public void AfterRollback(Func<CancellationToken, Task> callback) { }
    }
}
