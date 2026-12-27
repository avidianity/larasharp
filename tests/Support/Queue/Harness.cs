using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using System.Reflection;
using Larasharp.Framework.Support;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Support.Queue;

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
        Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        Driver = driver;
        services[typeof(Journal)] = Journal;
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Gets the durable drivers every shared contract test runs against.</summary>
    public static TheoryData<string> Durable => [Database, Redis];

    public string Driver { get; }

    public Clock Time { get; } = new();

    // Age persisted deadlines for tests whose job policies use whole minutes.
    public async Task AdvanceAsync(TimeSpan elapsed)
    {
        Time.Advance(elapsed);
        if (Driver != Database)
            return;

        await AgeAsync(DataSource!, elapsed).ConfigureAwait(true);
    }

    internal static async Task AgeAsync(System.Data.Common.DbDataSource source, TimeSpan elapsed)
    {
        var command = source.CreateCommand("""
            update framework.jobs set available_at = available_at - @elapsed, reserved_at = reserved_at - @elapsed;
            update framework.jobs set payload = jsonb_set(payload, '{retryUntil}', to_jsonb((payload->>'retryUntil')::timestamptz - @elapsed))
            where payload ? 'retryUntil';
            update framework.job_atomics set expires_at = expires_at - @elapsed;
            """);
        await using (command.ConfigureAwait(true))
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "elapsed";
            parameter.Value = elapsed;
            command.Parameters.Add(parameter);
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
        }
    }

    public Journal Journal { get; } = new();

    /// <summary>Gets the database of the test, or null when the test needs none.</summary>
    public CentralPostgres? Central { get; private set; }

    public NpgsqlDataSource? DataSource => Central?.Source;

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

    public QueueManager Manager(IQueueDriver? driver = null, TimeSpan? retryAfter = null, bool afterCommit = false, string instance = "", IAtomicStore? atomics = null, ILogger? logger = null)
    {
        var connection = new QueueConnection("main", driver ?? CreateDriver(instance))
        {
            RetryAfter = retryAfter ?? TimeSpan.FromSeconds(90),
            AfterCommit = afterCommit,
        };
        var entry = Assembly.GetEntryAssembly();
        var assemblies = entry is not null && entry != typeof(Harness).Assembly
            ? new[] { typeof(Harness).Assembly, entry }
            : new[] { typeof(Harness).Assembly };
        var manager = new QueueManager(new QueueSetup
        {
            Connections = [connection, new QueueConnection("sync", new SyncQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(assemblies),
            Time = Time,
            Atomics = atomics ?? CreateAtomics(),
            Failed = Central is null ? new NullFailedJobStore() : new DatabaseFailedJobStore(Central.Files, Central.Databases) { Prefix = QueuePrefix(instance) },
            Batches = Central is null ? null : new DatabaseBatchStore(Central.Files, Central.Databases, Time),
            Services = new ServiceMap(services),
            Instance = instance,
            Logger = logger ?? ErrorOutput.Instance,
            JobIsolation = services.GetValueOrDefault(typeof(IJobIsolation)) as IJobIsolation ?? new UnscopedJobs(),
        });
        services[typeof(QueueManager)] = manager;
        return manager;
    }

    public IQueueDriver CreateDriver(string instance = "") => Driver switch
    {
        Database => new DatabaseQueueDriver(Central!.Files, Central.Databases) { Prefix = QueuePrefix(instance) },
        Redis => new RedisQueueDriver(RedisDatabase!, Time, $"{Schema}:{QueuePrefix(instance)}queues:"),
        Sync => new SyncQueueDriver(),
        _ => new FakeQueueDriver(),
    };

    public IAtomicStore CreateAtomics() => Driver switch
    {
        Database => new DatabaseAtomicStore(Central!.Files, Central.Databases, Time),
        Redis => new Framework.Redis.RedisScriptStore(() => RedisDatabase!, Time, Schema),
        _ => MemoryAtomicStore.ForTests(Time),
    };

    public async Task<long> CountOrdersAsync()
    {
        var command = DataSource!.CreateCommand("select count(*) from orders");
        await using (command.ConfigureAwait(true))
            return (long)(await command.ExecuteScalarAsync(Token).ConfigureAwait(true))!;
    }

    public static async Task InsertOrderAsync(DatabaseTransaction transaction, int id)
    {
        using var command = transaction.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = "insert into orders (id) values ($1)";
        var parameter = command.CreateParameter();
        parameter.Value = id;
        command.Parameters.Add(parameter);
        await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }

    public async ValueTask DisposeAsync()
    {
        if (multiplexer is not null)
        {
            var server = multiplexer.GetServers()[0];
            await foreach (var key in server.KeysAsync(pattern: $"*{Schema}:*").ConfigureAwait(true))
                await RedisDatabase!.KeyDeleteAsync(key).ConfigureAwait(true);
            await multiplexer.DisposeAsync().ConfigureAwait(true);
        }
        if (Central is not null)
            await Central.DisposeAsync().ConfigureAwait(true);
    }

    internal static string Setting(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        Assert.SkipWhen(string.IsNullOrEmpty(value), $"Set {name} to a disposable server to run this test.");
        return value!;
    }

    private static string QueuePrefix(string instance) => instance.Length == 0 ? "" : instance + ":";

    private async Task OpenDatabaseAsync(string connection)
    {
        Central = new CentralPostgres(connection);
        var table = Central.Source.CreateCommand("create table orders (id int primary key)");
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
