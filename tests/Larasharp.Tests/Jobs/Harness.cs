using System.Collections.Concurrent;
using Larasharp.Platform.Jobs;
using Larasharp.Tests.Database;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Jobs;

/// <summary>Per-test services, a fixed clock and disposable PostgreSQL and Redis namespaces.</summary>
internal sealed class Harness : IAsyncDisposable
{
    public const string Database = "database";
    public const string Redis = "redis";
    public const string Sync = "sync";
    public const string Memory = "memory";

    private readonly Dictionary<Type, object> services = [];
    private ConnectionMultiplexer? multiplexer;

    private Harness(string driver)
    {
        Driver = driver;
        services[typeof(Journal)] = Journal;
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Gets the durable drivers every shared contract test runs against.</summary>
    public static TheoryData<string> Durable => [Database, Redis];

    public string Driver { get; }

    public ManualClock Time { get; } = new(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));

    public Journal Journal { get; } = new();

    public NpgsqlDataSource? DataSource { get; private set; }

    public IDatabase? RedisDatabase { get; private set; }

    public string Schema { get; } = $"jobs_{Guid.NewGuid():N}";

    public static Task QueueAsync(string driver, Func<Harness, QueueManager, Task> test) =>
        RunAsync(driver, harness => test(harness, harness.Manager()));

    public static async Task DispatchAsync(QueueManager queue, params Job[] jobs)
    {
        foreach (var job in jobs)
            await queue.DispatchAsync(job, Token).ConfigureAwait(true);
    }

    public static async Task<JobOutcome[]> StepsAsync(Worker worker, int count)
    {
        var outcomes = new JobOutcome[count];
        for (var index = 0; index < count; index++)
            outcomes[index] = await worker.RunNextAsync(Token).ConfigureAwait(true);
        return outcomes;
    }

    public static async Task RunAsync(string driver, Func<Harness, Task> test, bool database = false)
    {
        if (database || driver is Database or Redis)
        {
            await TemplateDatabase.RunAsync(Setting("TEST_DATABASE_URL"), RunTestAsync, Token).ConfigureAwait(true);
            return;
        }
        await RunTestAsync(null).ConfigureAwait(true);

        async Task RunTestAsync(string? connection)
        {
            var harness = new Harness(driver);
            await using (harness.ConfigureAwait(true))
            {
                if (connection is not null)
                    await harness.OpenDatabaseAsync(connection).ConfigureAwait(true);
                if (driver == Redis)
                    await harness.OpenRedisAsync().ConfigureAwait(true);
                await test(harness).ConfigureAwait(true);
            }
        }
    }

    public void Register(Type type, object service) => services[type] = service;

    public QueueManager Manager(IQueueDriver? driver = null, TimeSpan? retryAfter = null, bool afterCommit = false)
    {
        var connection = new QueueConnection("main", driver ?? CreateDriver())
        {
            RetryAfter = retryAfter ?? TimeSpan.FromSeconds(90),
            AfterCommit = afterCommit,
        };
        var manager = new QueueManager(new QueueSetup
        {
            Connections = [connection, new QueueConnection("sync", new SyncQueueDriver())],
            Default = "main",
            Registry = JobRegistry.Discover(typeof(Harness).Assembly),
            Time = Time,
            Atomics = CreateAtomics(),
            Failed = DataSource is null ? new NullFailedJobStore() : new DatabaseFailedJobStore(DataSource),
            Batches = DataSource is null ? null : new DatabaseBatchStore(DataSource, Time),
            Services = new ServiceMap(services),
        });
        services[typeof(QueueManager)] = manager;
        return manager;
    }

    public IQueueDriver CreateDriver() => Driver switch
    {
        Database => new DatabaseQueueDriver(DataSource!, Time),
        Redis => new RedisQueueDriver(RedisDatabase!, Time, $"{Schema}:queues:"),
        Sync => new SyncQueueDriver(),
        _ => new NullQueueDriver(),
    };

    public IAtomicStore CreateAtomics() => Driver switch
    {
        Database => new DatabaseAtomicStore(DataSource!, Time),
        Redis => new RedisAtomicStore(RedisDatabase!, Time, $"{Schema}:atomics:"),
        _ => new MemoryAtomicStore(Time),
    };

    public async Task<long> CountOrdersAsync()
    {
        var command = DataSource!.CreateCommand("select count(*) from orders");
        await using (command.ConfigureAwait(true))
            return (long)(await command.ExecuteScalarAsync(Token).ConfigureAwait(true))!;
    }

    public static async Task InsertOrderAsync(JobTransaction transaction, int id)
    {
        var command = new NpgsqlCommand("insert into orders (id) values (@id)", transaction.Connection, transaction.Transaction);
        await using (command.ConfigureAwait(true))
        {
            command.Parameters.AddWithValue("id", id);
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (multiplexer is not null)
        {
            var server = multiplexer.GetServers()[0];
            await foreach (var key in server.KeysAsync(pattern: $"{Schema}:*").ConfigureAwait(true))
                await RedisDatabase!.KeyDeleteAsync(key).ConfigureAwait(true);
            await multiplexer.DisposeAsync().ConfigureAwait(true);
        }
        if (DataSource is not null)
        {
            await DataSource.DisposeAsync().ConfigureAwait(true);
        }
    }

    private static string Setting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrEmpty(value), $"Set {name} to a disposable server to run this test.");
        return value!;
    }

    private async Task OpenDatabaseAsync(string connection)
    {
        DataSource = NpgsqlDataSource.Create(connection);
        var table = DataSource.CreateCommand("create table orders (id int primary key)");
        await using (table.ConfigureAwait(true))
            await table.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }

    private async Task OpenRedisAsync()
    {
        multiplexer = await ConnectionMultiplexer.ConnectAsync(Setting("DRIVER_REDIS") + ",allowAdmin=true").ConfigureAwait(true);
        RedisDatabase = multiplexer.GetDatabase();
    }

    private sealed class ServiceMap(Dictionary<Type, object> services) : IServiceProvider
    {
        public object? GetService(Type serviceType) => services.GetValueOrDefault(serviceType);
    }
}

/// <summary>Records what jobs and listeners did in one test.</summary>
internal sealed class Journal
{
    private readonly ConcurrentQueue<string> entries = new();

    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Never { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationTokenSource Shutdown { get; } = new();

    public IReadOnlyList<string> Entries => [.. entries];

    public void Add(string entry) => entries.Enqueue(entry);
}
