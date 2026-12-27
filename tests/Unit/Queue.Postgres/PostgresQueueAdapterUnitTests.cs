using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Queue.Postgres;

public sealed class PostgresQueueAdapterUnitTests
{
    private static readonly string[] AllSqlFiles =
    [
        "atomic_forget.sql", "atomic_get.sql", "atomic_get_count.sql", "atomic_increment.sql",
        "atomic_lock.sql", "atomic_prune.sql", "atomic_set.sql", "atomic_unlock.sql",
        "batch_add.sql", "batch_cancel.sql", "batch_failure.sql", "batch_find.sql",
        "batch_insert.sql", "batch_lock.sql", "batch_prune.sql", "batch_success.sql",
        "failed_forget.sql", "failed_insert.sql", "failed_list.sql", "failed_prune.sql",
        "queue_clear.sql", "queue_delete.sql", "queue_pop.sql", "queue_push.sql",
        "queue_release.sql", "queue_size.sql",
    ];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ServiceProviderAndBackendWireAllStoresOnlyWhenDataSourceIsRegistered()
    {
        var module = new PostgresQueueServiceProvider();
        Assert.Throws<ArgumentNullException>(() => module.Register(null!));

        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=q_test;Username=test");
        var withDb = new ServiceCollection()
            .AddSingleton(dataSource)
            .AddSingleton<TimeProvider>(new Clock());
        module.Register(withDb);
        module.Register(withDb);

        await using (var wiredProvider = withDb.BuildServiceProvider())
        {
            var wiredBackend = Assert.Single(wiredProvider.GetServices<IQueueBackend>());
            Assert.IsType<PostgresQueueBackend>(wiredBackend);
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
        var standalone = new PostgresQueueBackend();
        Assert.Null(standalone.CreateConnection(emptyProvider));
        Assert.Null(standalone.FindConnection(emptyProvider));
        Assert.Null(standalone.CreateFailedStore(emptyProvider));
        Assert.Null(standalone.CreateBatchStore(emptyProvider));
    }

    [Fact]
    public async Task BackendReadsConnectionOptionsFromConfigPrimaryKeysEnvFallbacksAndRejectsInvalidValues()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=q_test;Username=test");

        var envConnection = await CreateConnectionWithConfigAsync(dataSource, new Dictionary<string, object?>
        {
            ["DB_QUEUE"] = "emails",
            ["DB_QUEUE_RETRY_AFTER"] = 45,
            ["DB_QUEUE_AFTER_COMMIT"] = true,
        });
        Assert.Equal("emails", envConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(45), envConnection.RetryAfter);
        Assert.True(envConnection.AfterCommit);

        var primaryConnection = await CreateConnectionWithConfigAsync(dataSource, new Dictionary<string, object?>
        {
            ["DB_QUEUE"] = "emails",
            ["DB_QUEUE_RETRY_AFTER"] = 45,
            ["DB_QUEUE_AFTER_COMMIT"] = true,
            ["queue.connections.database.queue"] = "critical",
            ["queue.connections.database.retry_after"] = 180,
            ["queue.connections.database.after_commit"] = false,
        });
        Assert.Equal("critical", primaryConnection.Queue);
        Assert.Equal(TimeSpan.FromSeconds(180), primaryConnection.RetryAfter);
        Assert.False(primaryConnection.AfterCommit);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CreateConnectionWithConfigAsync(dataSource, new Dictionary<string, object?> { ["DB_QUEUE"] = "   " }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CreateConnectionWithConfigAsync(dataSource, new Dictionary<string, object?> { ["DB_QUEUE_RETRY_AFTER"] = 0 }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            CreateConnectionWithConfigAsync(dataSource, new Dictionary<string, object?> { ["queue.connections.database.retry_after"] = -10 }));
    }

    [Fact]
    public void EmbeddedSqlFilesLoadAndContainExpectedPositionalPlaceholders()
    {
        Assert.All(AllSqlFiles, static file =>
        {
            var sql = QueueSql.Text(file);
            Assert.False(string.IsNullOrWhiteSpace(sql));
            // Pruning takes no time from the client: the clock of the database decides.
            Assert.Equal(file != "atomic_prune.sql", sql.Contains("$1", StringComparison.Ordinal));
        });

        Assert.Contains("for update skip locked", QueueSql.Text("queue_pop.sql"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$3", QueueSql.Text("queue_pop.sql"), StringComparison.Ordinal);
        Assert.Contains("for update", QueueSql.Text("batch_lock.sql"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$3", QueueSql.Text("batch_success.sql"), StringComparison.Ordinal);
        Assert.Contains("$4", QueueSql.Text("batch_failure.sql"), StringComparison.Ordinal);
        Assert.Contains("select value, expires_at", QueueSql.Text("atomic_get_count.sql"), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("$2", QueueSql.Text("atomic_get_count.sql"), StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => QueueSql.Text("nonexistent_query.sql"));
    }

    [Fact]
    public async Task PostgresQueueStoresValidateArgumentsAndPreCancelledTokensWithoutConnecting()
    {
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=q_test;Username=test");
        var clock = new Clock();
        var driver = new DatabaseQueueDriver(dataSource, clock);
        var atomics = new DatabaseAtomicStore(dataSource, clock);
        var batches = new DatabaseBatchStore(dataSource, clock);
        var failed = new DatabaseFailedJobStore(dataSource);
        var tx = new ResourceTransaction(dataSource);

        Assert.True(driver.JoinsTransactions);
        Assert.True(driver.LockRollsBack(atomics, tx, new OperationCanceledException()));
        Assert.Throws<ArgumentNullException>(() => driver.JoinsTransaction(null!));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PushAsync(null!, DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PopAsync(null!, TimeSpan.FromSeconds(5), Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.DeleteOwnedAsync(null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.ReleaseAsync(null!, DateTimeOffset.UtcNow, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => driver.PostponeAsync(null!, DateTimeOffset.UtcNow, Token));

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
        NpgsqlDataSource dataSource,
        Dictionary<string, object?> configValues)
    {
        var services = new ServiceCollection();
        services.AddSingleton(dataSource);
        services.AddSingleton<TimeProvider>(new Clock());
        services.AddSingleton<IConfigRepository>(new ConfigRepository(configValues));
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var backend = new PostgresQueueBackend();
            return backend.CreateConnection(provider) ?? throw new InvalidOperationException("Expected database connection.");
        }
    }

    private sealed class ResourceTransaction(object? resource) : ITransactionContext
    {
        public object? Resource => resource;
        public void AfterCommit(Func<CancellationToken, Task> callback) { }
        public void AfterRollback(Func<CancellationToken, Task> callback) { }
    }
}
