using Larasharp.Tests.Support.Queue;
using System.Data.Common;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class DatabaseQueueContractTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    [Theory]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    [InlineData("acme")]
    public async Task StoresShareTheCentralTransactionAndTheDatabaseClock(string dialect)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        if (dialect == "pgsql")
        {
            await TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
                connection => ExerciseAsync(dialect, connection), Token);
            return;
        }
        using var workspace = new TempWorkspace();
        await ExerciseAsync(dialect, workspace.PathOf("jobs.sqlite"));
    }

    private static async Task ExerciseAsync(string dialect, string location)
    {
        var tenant = Open("sqlite", ":memory:");
        await using var tenantLifetime = tenant.ConfigureAwait(true);
        var services = new ServiceCollection().AddSingleton<ICurrentConnection>(new Tenant(tenant.CentralConnection()));
        var (provider, manager) = Create(dialect, location, services);
        await using var providerLifetime = provider.ConfigureAwait(true);
        Assert.Same(tenant.CentralConnection(), manager.Connection());
        await using var lifetime = manager.ConfigureAwait(true);
        var files = Sql(manager, dialect);
        await using var sqlLifetime = files.ConfigureAwait(true);
        if (dialect != "pgsql")
        {
            var source = (SqliteDataSource)manager.CentralConnection().WriteSource;
            source.EnsureDatabaseFileExists();
            var path = Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database/migrations/sqlite/20260101000001_jobs.sql");
            var migration = await File.ReadAllTextAsync(path, Token).ConfigureAwait(true);
            await manager.CentralConnection().ExecuteAsync(SqlQuery.Raw(Tables(migration.Split("-- +migrate Down")[0], dialect)), Token).ConfigureAwait(true);
        }
        var driver = new DatabaseQueueDriver(files, manager);
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "contract", Data = "{}" };
        var clock = new Larasharp.Framework.Support.Clock();
        clock.Freeze(DateTimeOffset.UtcNow.AddSeconds(5));
        var locks = new DatabaseAtomicStore(files, manager, clock);
        await PruneBacklogAsync(manager, files, dialect).ConfigureAwait(true);
        await Cache.CacheAtomicTests.VerifyAsync(time => new DatabaseAtomicStore(files, manager, time)).ConfigureAwait(true);
        if (dialect != "acme")
        {
            foreach (var row in dialect == "sqlite" ? new[] { "3" } : new[] { "13", "17" })
            {
                var winners = await Task.WhenAll(ClaimAsync(dialect, location, row), ClaimAsync(dialect, location, row)).ConfigureAwait(true);
                Assert.Equal([0, 10], winners.Order());
            }
        }
        Task RollBackAsync(IDatabaseConnection connection, string key) =>
            Assert.ThrowsAsync<InvalidOperationException>(() => connection.TransactionAsync(async _ =>
            {
                await driver.PushAsync(payload, TimeSpan.Zero, Token).ConfigureAwait(true);
                Assert.True(await locks.LockAsync(key, "owner", Lease, Token).ConfigureAwait(true));
                throw new InvalidOperationException("rollback");
            }, cancellationToken: Token));

        await RollBackAsync(manager.CentralConnection(), "rollback").ConfigureAwait(true);
        Assert.Equal(0, await driver.SizeAsync("default", Token).ConfigureAwait(true));
        Assert.True(await locks.LockAsync("rollback", "new", Lease, Token).ConfigureAwait(true));
        await locks.UnlockAsync("rollback", "other", Token).ConfigureAwait(true);
        Assert.False(await locks.LockAsync("rollback", "other", Lease, Token).ConfigureAwait(true));
        await manager.CentralConnection().TransactionAsync(_ => driver.PushAsync(payload, TimeSpan.Zero, Token), cancellationToken: Token).ConfigureAwait(true);
        var results = await Task.WhenAll(ClaimAsync(dialect, location), ClaimAsync(dialect, location)).ConfigureAwait(true);
        Assert.Equal([0, 10], results.Order());
        Assert.Null(await driver.PopAsync(["default"], Lease, Token).ConfigureAwait(true));
        await driver.ClearAsync("default", Token).ConfigureAwait(true);
        await driver.PushAsync(payload, TimeSpan.FromSeconds(4), Token).ConfigureAwait(true);
        Assert.Null(await driver.PopAsync(["default"], Lease, Token).ConfigureAwait(true));
        await driver.ClearAsync("default", Token).ConfigureAwait(true);
        await driver.PushAsync(payload, TimeSpan.Zero, Token).ConfigureAwait(true);
        var first = await driver.PopAsync(["default"], Lease, Token).ConfigureAwait(true);
        Assert.NotNull(first);
        await Task.Delay(100, Token).ConfigureAwait(true);
        var next = await driver.PopAsync(["default"], TimeSpan.FromMilliseconds(80), Token).ConfigureAwait(true);
        Assert.NotNull(next);
        Assert.Equal(2, next.Payload.Attempts);
        Assert.False(await driver.DeleteOwnedAsync(first, Token).ConfigureAwait(true));
        Assert.True(await driver.DeleteOwnedAsync(next, Token).ConfigureAwait(true));
        await RecordsAsync(files, manager, payload).ConfigureAwait(true);
        await RollBackAsync(manager.Connection(), "tenant").ConfigureAwait(true);
        Assert.Equal(1, await driver.SizeAsync("default", Token).ConfigureAwait(true));
        Assert.False(await locks.LockAsync("tenant", "other", Lease, Token).ConfigureAwait(true));
        await driver.ClearAsync("default", Token).ConfigureAwait(true);
        await FailedPushAsync(manager, driver, locks, dialect).ConfigureAwait(true);
        await driver.ClearAsync("default", Token).ConfigureAwait(true);
        await manager.CentralConnection().TransactionAsync(async _ =>
        {
            await manager.CentralConnection().ExecuteAsync(SqlQuery.Raw("select 1"), Token).ConfigureAwait(true);
            await Task.Delay(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);
            await driver.PushAsync(payload, TimeSpan.FromSeconds(1), Token).ConfigureAwait(true);
        }, cancellationToken: Token).ConfigureAwait(true);
        Assert.Null(await driver.PopAsync(["default"], Lease, Token).ConfigureAwait(true));
    }

    private static async Task PruneBacklogAsync(DatabaseManager manager, PackageSqlFiles files, string dialect)
    {
        var seed = dialect == "pgsql"
            ? """
              insert into framework.job_atomics (key, expires_at)
              select 'old-' || n, statement_timestamp() - interval '1 hour' from generate_series(1, 10001) n
              """
            : """
              with recursive numbers(n) as (values (1) union all select n + 1 from numbers where n < 10001)
              insert into job_atomics (key, expires_at) select 'old-' || n, 0 from numbers
              """;
        await manager.CentralConnection().ExecuteAsync(SqlQuery.Raw(Tables(seed, dialect)), Token).ConfigureAwait(true);
        var limited = new DatabaseAtomicStore(files, manager, new ExpiredBudget());
        Assert.Equal(5000, await limited.PruneAsync(Token).ConfigureAwait(true));
        using var stop = new CancellationTokenSource();
        var interrupted = new DatabaseAtomicStore(files, manager, new CancelBeforeSecondBatch(stop));
        Assert.Equal(5000, await interrupted.PruneAsync(stop.Token).ConfigureAwait(true));
        Assert.True(stop.IsCancellationRequested);
        var next = new DatabaseAtomicStore(files, manager, TimeProvider.System);
        Assert.Equal(1, await next.PruneAsync(Token).ConfigureAwait(true));
        Assert.Equal(0, await next.PruneAsync(Token).ConfigureAwait(true));
    }

    // The store reads the time at the start, after the first batch, and just before the second one.
    private sealed class CancelBeforeSecondBatch(CancellationTokenSource stop) : TimeProvider
    {
        private int reads;
        public override long GetTimestamp()
        {
            if (++reads == 3)
                stop.Cancel();
            return 0;
        }
    }

    private sealed class ExpiredBudget : TimeProvider
    {
        private long timestamp;
        public override long GetTimestamp() => Interlocked.Add(ref timestamp, 3 * TimestampFrequency);
    }

    private static Task FailedPushAsync(DatabaseManager manager, DatabaseQueueDriver driver, DatabaseAtomicStore locks, string dialect) =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            var files = new PackageSqlFiles(manager, [new(DatabaseQueueServiceProvider.Package, dialect,
                new SqlAssembly(($"{dialect}.queue_push", "insert into missing_jobs values (@queue, @payload, @attempts, @delay)")), SqlAssembly.Prefix)]);
            await using var lifetime = files.ConfigureAwait(true);
            var broken = harness.Manager(new DatabaseQueueDriver(files, manager), atomics: locks);
            var job = new UniqueJob { Key = "failed" };
            await manager.CentralConnection().TransactionAsync(async _ =>
            {
                await Assert.ThrowsAnyAsync<DbException>(() => broken.DispatchAsync(job, Token)).ConfigureAwait(true);
            }, cancellationToken: Token).ConfigureAwait(true);
            Assert.True(await harness.Manager(driver, atomics: locks).DispatchAsync(job, Token).ConfigureAwait(true));
        });

    private static async Task RecordsAsync(PackageSqlFiles files, DatabaseManager manager, JobPayload payload)
    {
        var failed = new DatabaseFailedJobStore(files, manager);
        await failed.LogAsync(new FailedJob(payload.Id, "database", "default", payload, "error", DateTimeOffset.UtcNow), Token).ConfigureAwait(true);
        var saved = Assert.Single(await failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.True(await failed.ForgetLoggedAsync(saved, Token).ConfigureAwait(true));
        IBatchStore batches = new DatabaseBatchStore(files, manager, TimeProvider.System);
        var id = Guid.NewGuid();
        await batches.CreateAsync(id, "batch", 1, new BatchOptions { AllowFailures = true }, Token).ConfigureAwait(true);
        await batches.RecordFailureAsync(id, payload.Id, false, Token).ConfigureAwait(true);
        await batches.RecordFailureAsync(id, payload.Id, false, Token).ConfigureAwait(true);
        Assert.Equal(1, (await batches.FindAsync(id, Token).ConfigureAwait(true))!.FailedJobs);
        await batches.RecordSuccessAsync(id, payload.Id, Token).ConfigureAwait(true);
        Assert.Equal(0, (await batches.FindAsync(id, Token).ConfigureAwait(true))!.FailedJobs);
    }

    private static async Task<int> ClaimAsync(string dialect, string location, string? row = null)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            ArgumentList = { typeof(Program).Assembly.Location, "--claim", dialect },
            Environment = { ["QUEUE_TEST_LOCATION"] = location, ["QUEUE_TEST_ROW"] = row },
        };
        process.Start();
        try
        {
            await process.WaitForExitAsync(Token).ConfigureAwait(true);
            return process.ExitCode;
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(true);
        }
    }

    internal static async Task<int> WorkerAsync(string dialect)
    {
        var manager = Open(dialect, Environment.GetEnvironmentVariable("QUEUE_TEST_LOCATION")!);
        if (Environment.GetEnvironmentVariable("QUEUE_TEST_ROW") is { Length: > 0 } row)
            return await LockRecoveryTests.ClaimAsync(manager, row).ConfigureAwait(false);
        await using var lifetime = manager.ConfigureAwait(false);
        var files = Sql(manager, dialect);
        await using var sqlLifetime = files.ConfigureAwait(false);
        var driver = new DatabaseQueueDriver(files, manager);
        return await driver.PopAsync(["default"], Lease, CancellationToken.None).ConfigureAwait(false) is null ? 0 : 10;
    }

    private sealed record Tenant(IDatabaseConnection Connection) : ICurrentConnection
    {
        public IDatabaseConnection Find() => Connection;
    }

    private static (ServiceProvider Provider, DatabaseManager Manager) Create(string dialect, string location, IServiceCollection services)
    {
        var (driver, options) = Settings(dialect, location);
        if (options is PostgresConnectionOptions server)
            options = server with { ReadConnectionString = "Host=127.0.0.1;Port=1;Username=replica;Database=old", Sticky = false };
        var provider = services.AddKeyedSingleton(dialect, driver).BuildServiceProvider();
        return (provider, new DatabaseManager(provider, options));
    }

    private static DatabaseManager Open(string dialect, string location)
    {
        var (driver, options) = Settings(dialect, location);
        return new DatabaseManager(new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { [dialect] = driver }, options);
    }

    private static (IDatabaseDriver, DatabaseConnectionOptions) Settings(string dialect, string location)
    {
        IDatabaseDriver driver = dialect switch
        {
            "pgsql" => new PostgresDatabaseDriver(),
            "sqlite" => new SqliteDatabaseDriver(),
            _ => new AcmeDriver(),
        };
        DatabaseConnectionOptions options = dialect == "pgsql"
            ? PostgresConnectionOptions.FromConnectionString("default", location)
            : new SqliteConnectionOptions("default", location) { Driver = dialect };
        return (driver, options);
    }

    private static PackageSqlFiles Sql(DatabaseManager manager, string dialect)
    {
        var files = DatabaseQueueServiceProvider.Files;
        if (dialect != "acme")
            return new PackageSqlFiles(manager, files);
        var sqlite = files.Single(item => item.Driver == "sqlite");
        var assembly = new SqlAssembly([.. sqlite.ListQueries().Select(name => ("acme." + name, Tables(sqlite.Read(name), dialect)))]);
        return new PackageSqlFiles(manager, [.. files, new(sqlite.Package, dialect, assembly, SqlAssembly.Prefix)]);
    }

    private static string Tables(string sql, string dialect) => dialect == "acme"
        ? System.Text.RegularExpressions.Regex.Replace(sql, @"\b(jobs|failed_jobs|job_batches|job_atomics)\b", "acme_$1")
        : sql;

    private sealed class AcmeDriver() : DelegatingDatabaseDriver(new SqliteDatabaseDriver(), "acme");
}
