using Larasharp.Framework.Configuration;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Queue.Database;

public sealed class DatabaseQueueAdapterUnitTests
{
    private static readonly string[] AllQueries =
    [
        "atomic_forget", "atomic_get", "atomic_get_count", "atomic_increment",
        "atomic_lock", "atomic_prune", "atomic_set", "atomic_unlock",
        "batch_add", "batch_cancel", "batch_failure", "batch_find",
        "batch_insert", "batch_lock", "batch_prune", "batch_success",
        "failed_forget", "failed_forget_logged", "failed_insert", "failed_insert_if_absent", "failed_list", "failed_prune",
        "queue_clear", "queue_delete", "queue_pop", "queue_postpone", "queue_push",
        "queue_release", "queue_size",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ServiceProviderAndBackendWireAllStoresOnlyWhenTheApplicationHasADatabase()
    {
        var module = new DatabaseQueueServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));

        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var withDb = central.AddTo(new ServiceCollection())
            .AddSingleton<TimeProvider>(new Clock());
        module.Register(withDb);
        module.Register(withDb);

        await using (var wiredProvider = withDb.BuildServiceProvider())
        {
            var wiredBackend = Assert.Single(wiredProvider.GetServices<IQueueBackend>());
            Assert.IsType<DatabaseQueueBackend>(wiredBackend);
            Assert.Equal(("database", StoreReach.Everywhere), wiredBackend.FindConnection(wiredProvider));

            var connection = wiredBackend.CreateConnection(wiredProvider);
            Assert.NotNull(connection);
            Assert.Equal("database", connection.Name);
            Assert.Equal("default", connection.Queue);
            Assert.Equal(TimeSpan.FromSeconds(90), connection.RetryAfter);
            Assert.False(connection.AfterCommit);
            Assert.IsType<DatabaseQueueDriver>(connection.Driver);
            Assert.IsType<DatabaseAtomicStore>(wiredProvider.GetRequiredService<IAtomicStore>());
            Assert.IsType<DatabaseFailedJobStore>(wiredBackend.CreateFailedStore(wiredProvider));
            Assert.IsType<DatabaseBatchStore>(wiredBackend.CreateBatchStore(wiredProvider));
        }

        await using var emptyProvider = new ServiceCollection().BuildServiceProvider();
        var standalone = new DatabaseQueueBackend();
        Assert.Null(standalone.CreateConnection(emptyProvider));
        Assert.Null(standalone.FindConnection(emptyProvider));
        Assert.Null(standalone.CreateFailedStore(emptyProvider));
        Assert.Null(standalone.CreateBatchStore(emptyProvider));
    }

    [Fact]
    public async Task BackendReadsConnectionOptionsFromSettingsAndOverridesAndRejectsInvalidValues()
    {
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);

        var settings = new SettingsStore(new Dictionary<string, string>
        {
            ["DB_QUEUE"] = "emails",
            ["DB_QUEUE_RETRY_AFTER"] = "45",
            ["DB_QUEUE_AFTER_COMMIT"] = "true",
        });
        var envConnection = await CreateConnectionWithConfigAsync(central, settings);
        Assert.Equal("emails", envConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(45), envConnection.RetryAfter);
        Assert.True(envConnection.AfterCommit);

        settings.Change<DatabaseQueueOptions>((_, _) => new(new("critical", 180)));
        var primaryConnection = await CreateConnectionWithConfigAsync(central, settings);
        Assert.Equal("critical", primaryConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(180), primaryConnection.RetryAfter);
        Assert.False(primaryConnection.AfterCommit);

        foreach (var invalid in new QueueDefaults[] { new("   "), new("valid", 0), new("valid", -10) })
        {
            settings.Change<DatabaseQueueOptions>((_, _) => new(invalid));
            await Assert.ThrowsAsync<InvalidDataException>(() => CreateConnectionWithConfigAsync(central, settings));
        }
    }

    [Fact]
    public void EveryQueryNamesItsParameters()
    {
        var files = Assert.Single(DatabaseQueueServiceProvider.Files, static item => item.Driver == "pgsql");
        var sqlite = Assert.Single(DatabaseQueueServiceProvider.Files, static item => item.Driver == "sqlite");
        Assert.Equal(AllQueries, sqlite.ListQueries().Order(StringComparer.Ordinal));
        Assert.Equal("pgsql", files.Driver);
        Assert.Equal(AllQueries, files.ListQueries().Order(StringComparer.Ordinal));
        Assert.All(AllQueries, name =>
        {
            var sql = files.Read(name);
            Assert.False(string.IsNullOrWhiteSpace(sql));
            // Pruning takes no time from the client: the clock of the database decides.
            Assert.Equal(name != "atomic_prune", sql.Contains('@', StringComparison.Ordinal));
            Assert.DoesNotContain("$", sql, StringComparison.Ordinal);
        });

        Assert.Contains("for update skip locked", files.Read("queue_pop"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("for update", files.Read("batch_lock"), StringComparison.OrdinalIgnoreCase);
        Assert.Throws<InvalidOperationException>(() => files.Read("nonexistent_query"));
    }

    [Fact]
    public async Task PostgresQueueStoresValidateArgumentsAndPreCancelledTokensWithoutConnecting()
    {
        var central = new CentralPostgres();
        await using var centralLifetime = central.ConfigureAwait(true);
        var clock = new Clock();
        var driver = new DatabaseQueueDriver(central.Files, central.Databases);
        var atomics = new DatabaseAtomicStore(central.Files, central.Databases, clock);
        var batches = new DatabaseBatchStore(central.Files, central.Databases, clock);
        var failed = new DatabaseFailedJobStore(central.Files, central.Databases);
        var tx = new ResourceTransaction(central.Source);

        Assert.True(driver.JoinsTransactions);
        Assert.True(driver.LockRollsBack(atomics, tx, new OperationCanceledException()));
        Assert.Throws<ArgumentNullException>(() => driver.JoinsTransaction(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PushAsync(null!, TimeSpan.Zero, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PopAsync(null!, TimeSpan.FromSeconds(5), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteOwnedAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.ReleaseAsync(null!, TimeSpan.Zero, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PostponeAsync(null!, TimeSpan.Zero, Token));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => atomics.LockAsync("k", "o", TimeSpan.Zero, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => atomics.IncrementAsync("k", TimeSpan.FromSeconds(-1), Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => atomics.SetAsync("k", 1, TimeSpan.Zero, Token));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => batches.AddJobsAsync(Guid.NewGuid(), 0, Token));
        Assert.Throws<ArgumentNullException>(() => batches.JoinsTransaction(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => batches.RunInTransactionAsync(null!, Token));

        await Assert.ThrowsAsync<ArgumentNullException>(() => failed.LogAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => failed.RunInTransactionAsync(null!, Token));

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => atomics.UnlockAsync("k", "o", cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => atomics.ForgetAsync("k", cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => atomics.GetAsync("k", cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => atomics.ReadCountAsync("k", cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => atomics.PruneAsync(cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => batches.FindAsync(Guid.NewGuid(), cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => batches.CancelAsync(Guid.NewGuid(), cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => batches.PruneAsync(DateTimeOffset.UtcNow, cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => failed.ListAsync(null, cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => failed.ForgetAsync(null, cancelled.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => failed.PruneAsync(DateTimeOffset.UtcNow, cancelled.Token));
    }

    private static async Task<QueueConnection> CreateConnectionWithConfigAsync(
        CentralPostgres central,
        SettingsStore settings)
    {
        var services = new ServiceCollection();
        central.AddTo(services);
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddSingleton(settings.Get<DatabaseQueueOptions>());
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var backend = new DatabaseQueueBackend();
            return backend.CreateConnection(provider) ?? throw new InvalidOperationException("Expected database connection.");
        }
    }

    private sealed class ResourceTransaction(object? resource) : ITransactionContext
    {
        public object? Resource => resource;
        public void AfterCommit(Func<CancellationToken, Task> callback) { }
        public void AfterRollback(Func<CancellationToken, Task> callback) { }
    }

    [Fact]
    public async Task DatabaseFailedJobStoreTryLogDoesNotOverwriteExistingRow()
    {
        var sqlitePath = Path.Combine(Path.GetTempPath(), $"failed-try-log-{Guid.NewGuid():N}.sqlite");
        try
        {
            await File.WriteAllBytesAsync(sqlitePath, [], Token).ConfigureAwait(true);
            var manager = new Larasharp.Framework.Database.DatabaseManager(
                new Dictionary<string, Larasharp.Framework.Database.Contracts.IDatabaseDriver>
                {
                    ["sqlite"] = new Larasharp.Framework.Database.Drivers.SqliteDatabaseDriver(),
                },
                new Larasharp.Framework.Database.SqliteConnectionOptions("default", sqlitePath));
            await using (manager.ConfigureAwait(true))
            {
                var sqlPackage = new Larasharp.Framework.Database.PackageSql(
                    DatabaseQueueServiceProvider.Package,
                    "sqlite",
                    typeof(DatabaseQueueServiceProvider).Assembly,
                    "Larasharp.Framework.Queue.Sql");
                var files = new Larasharp.Framework.Database.PackageSqlFiles(manager, [sqlPackage]);
                await using (files.ConfigureAwait(true))
                {
                    await manager.CentralConnection().ExecuteAsync(
                        Larasharp.Framework.Database.SqlQuery.Raw(
                            "create table failed_jobs (id integer primary key autoincrement, uuid text not null unique, connection text not null, queue text not null, payload text not null, exception text not null, failed_at text not null)"),
                        Token).ConfigureAwait(true);

                    var store = new DatabaseFailedJobStore(files, manager);
                    var payload = new JobPayload { Id = Guid.NewGuid(), Job = "example", Data = "{}", Attempts = 1, CreatedAt = DateTimeOffset.UnixEpoch };
                    var rival = new FailedJob(payload.Id, "main", "default", payload with { Attempts = 2 }, "rival", DateTimeOffset.UnixEpoch);
                    var stale = new FailedJob(payload.Id, "main", "default", payload, "stale", DateTimeOffset.UnixEpoch);

                    Assert.True(await store.TryLogAsync(rival, Token).ConfigureAwait(true));
                    Assert.False(await store.TryLogAsync(stale, Token).ConfigureAwait(true));
                    var stored = Assert.Single(await store.ListAsync(payload.Id, Token).ConfigureAwait(true));
                    Assert.Equal("rival", stored.Exception);
                }
            }
        }
        finally
        {
            if (File.Exists(sqlitePath))
                File.Delete(sqlitePath);
        }
    }
}
