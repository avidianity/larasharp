using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Tests.Unit.Events;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class QueueDriversHardeningTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LockRollsBackCoversNpgsqlAndCancellationErrorsInSameTransaction()
    {
        var clock = new Clock();
        await using var primary = CreateDataSource("primary");
        await using var secondary = CreateDataSource("secondary");
        var driver = new DatabaseQueueDriver(primary, clock);
        var matchingTx = new StubTransaction(primary);
        var sameAtomics = new DatabaseAtomicStore(primary, clock);

        Exception[] rollingBack =
        [
            new PostgresException("unique violation", "ERROR", "ERROR", "23505"),
            new NpgsqlException("connection broken"),
            new OperationCanceledException("cancelled"),
            new TaskCanceledException("task cancelled"),
        ];
        Assert.All(rollingBack, error => Assert.True(driver.LockRollsBack(sameAtomics, matchingTx, error)));

        Assert.False(driver.LockRollsBack(sameAtomics, matchingTx, new InvalidOperationException()));
        Assert.False(driver.LockRollsBack(new MemoryAtomicStore(clock), matchingTx, rollingBack[1]));
        Assert.False(driver.LockRollsBack(new DatabaseAtomicStore(secondary, clock), matchingTx, rollingBack[1]));
        Assert.False(driver.LockRollsBack(sameAtomics, new StubTransaction(secondary), rollingBack[2]));
        Assert.False(driver.LockRollsBack(sameAtomics, null, rollingBack[2]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task DatabaseAtomicStoreRejectsNonPositiveTtlAndWindow(int seconds)
    {
        await using var dataSource = CreateDataSource("atomics");
        var store = new DatabaseAtomicStore(dataSource, new Clock());
        var duration = TimeSpan.FromSeconds(seconds);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => store.LockAsync("k", "o", duration, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("ttl", () => store.SetAsync("k", 1, duration, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("window", () => store.IncrementAsync("k", duration, Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task DatabaseBatchStoreAddJobsRejectsNonPositiveCount(int additionalJobs)
    {
        await using var dataSource = CreateDataSource("batches");
        var store = new DatabaseBatchStore(dataSource, new Clock());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(nameof(additionalJobs), () =>
            store.AddJobsAsync(Guid.NewGuid(), additionalJobs, Token));
    }

    [Fact]
    public async Task RedisQueueOffersLazyAtomicStoreWithoutDialingAtStartup()
    {
        var services = new ServiceCollection();
        services.AddSingleton(EventDeferralTests.LocalOptions("QUEUE_CONNECTION=sync"));
        services.AddSingleton<TimeProvider>(new Clock());
        var dialCount = 0;
        services.AddSingleton<ConnectionMultiplexer>(_ =>
        {
            dialCount++;
            throw new IOException("Redis unavailable");
        });

        new RedisQueueServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var atomics = provider.GetRequiredService<IAtomicStore>();

        Assert.IsType<RedisAtomicStore>(atomics);
        Assert.Equal(0, dialCount);
        await Assert.ThrowsAsync<IOException>(() => atomics.GetAsync("ping", Token));
        Assert.Equal(1, dialCount);
    }

    [Fact]
    public async Task QueueBackendsReadConnectionOptionsFromConfigRepositoryAndValidate()
    {
        await using var dataSource = CreateDataSource("configured");
        var config = new ConfigRepository(new Dictionary<string, object?>
        {
            ["DB_QUEUE"] = "emails",
            ["DB_QUEUE_RETRY_AFTER"] = 180,
            ["DB_QUEUE_AFTER_COMMIT"] = true,
            ["queue.connections.redis.queue"] = "fast",
            ["queue.connections.redis.retry_after"] = 45,
            ["queue.connections.redis.after_commit"] = true,
        });
        var services = new ServiceCollection();
        services.AddSingleton(EventDeferralTests.LocalOptions("QUEUE_CONNECTION=sync"));
        services.AddSingleton<IConfigRepository>(config);
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddSingleton(dataSource);
        services.AddSingleton<ConnectionMultiplexer>(_ => throw new IOException("unused"));

        await using var provider = services.BuildServiceProvider();
        var pgConnection = new PostgresQueueBackend().CreateConnection(provider);
        Assert.NotNull(pgConnection);
        Assert.Equal("emails", pgConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(180), pgConnection.RetryAfter);
        Assert.True(pgConnection.AfterCommit);

        var redisConnection = new RedisQueueBackend().CreateConnection(provider);
        Assert.NotNull(redisConnection);
        Assert.Equal("fast", redisConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(45), redisConnection.RetryAfter);
        Assert.True(redisConnection.AfterCommit);

        config.Set("queue.connections.database.queue", "   ");
        Assert.Throws<InvalidDataException>(() => new PostgresQueueBackend().CreateConnection(provider));

        config.Set("queue.connections.database.queue", "valid");
        config.Set("queue.connections.database.retry_after", 0);
        Assert.Throws<InvalidDataException>(() => new PostgresQueueBackend().CreateConnection(provider));

        // Falls back to defaults when IConfigRepository has no queue keys or is absent.
        var emptyConfigServices = new ServiceCollection();
        emptyConfigServices.AddSingleton<IConfigRepository>(new ConfigRepository());
        emptyConfigServices.AddSingleton<TimeProvider>(new Clock());
        emptyConfigServices.AddSingleton(dataSource);
        await using var emptyConfigProvider = emptyConfigServices.BuildServiceProvider();
        var defaultPg = new PostgresQueueBackend().CreateConnection(emptyConfigProvider);
        Assert.NotNull(defaultPg);
        Assert.Equal("default", defaultPg.Queue);
        Assert.Equal(TimeSpan.FromSeconds(90), defaultPg.RetryAfter);
        Assert.False(defaultPg.AfterCommit);

        var noConfigServices = new ServiceCollection();
        noConfigServices.AddSingleton<TimeProvider>(new Clock());
        noConfigServices.AddSingleton(dataSource);
        await using var noConfigProvider = noConfigServices.BuildServiceProvider();
        var noConfigPg = new PostgresQueueBackend().CreateConnection(noConfigProvider);
        Assert.NotNull(noConfigPg);
        Assert.Equal("default", noConfigPg.Queue);
    }

    private static NpgsqlDataSource CreateDataSource(string database) =>
        NpgsqlDataSource.Create($"Host=127.0.0.1;Port=1;Database={database};Username=test");

    private sealed class StubTransaction(object? resource) : ITransactionContext
    {
        public object? Resource => resource;

        public void AfterCommit(Func<CancellationToken, Task> callback) { }

        public void AfterRollback(Func<CancellationToken, Task> callback) { }
    }
}
