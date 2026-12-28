using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Testing.DriverChecks;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class DriverContractsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    internal static async Task<(TempWorkspace Workspace, DatabaseManager Databases, PackageSqlFiles Files, DatabaseQueueDriver Queue)> CreateSqliteQueueAsync(
        string prefix,
        CancellationToken token)
    {
        var workspace = new TempWorkspace(prefix);
        var dbPath = workspace.PathOf("queue.sqlite");
        await File.WriteAllBytesAsync(dbPath, [], token).ConfigureAwait(true);
        var dbDriver = new SqliteDatabaseDriver();
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = dbDriver },
            new SqliteConnectionOptions("default", dbPath));
        var jobsSql = await File.ReadAllTextAsync(
            Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), "database/migrations/sqlite/20260101000001_jobs.sql"), token).ConfigureAwait(true);
        await databases.CentralConnection().ExecuteAsync(SqlQuery.Raw(jobsSql.Split("-- +migrate Down")[0]), token).ConfigureAwait(true);
        var files = new PackageSqlFiles(databases, DatabaseQueueServiceProvider.Files);
        return (workspace, databases, files, new DatabaseQueueDriver(files, databases));
    }

    [Fact]
    public async Task AllFiveContractsPassTwiceSequentiallyAndTwiceConcurrentlyWithoutTouchingForeignData()
    {
        var (workspace, databases, files, queue) = await CreateSqliteQueueAsync("contracts-", Token);
        using var workspaceLifetime = workspace;
        await using var dbLifetime = databases.ConfigureAwait(true);
        await using var filesLifetime = files.ConfigureAwait(true);
        var connection = databases.CentralConnection();
        var dbDriver = connection.Driver;
        await connection.ExecuteAsync(SqlQuery.Raw("create table foreign_keep (id integer primary key)"), Token);

        // Seed foreign records in every store to prove contract checks touch only their own data.
        using var cache = new ArrayCache();
        await cache.ExecuteAsync(new("data:foreign", "keep", CacheVerb.Put, "stay", TimeSpan.FromMinutes(5)), Token);

        var atomics = new MemoryAtomicStore(TimeProvider.System);
        Assert.True(await atomics.LockAsync("foreign-lock", "owner", TimeSpan.FromMinutes(5), Token));

        var notifications = new MemoryNotificationStore();
        var foreignNotificationId = Ulid.New();
        await notifications.SaveAsync(new StoredNotification(foreignNotificationId, "user", "foreign", "alert", """{"keep":true}""", DateTimeOffset.UtcNow), Token);

        var failedJobs = new DatabaseFailedJobStore(files, databases);
        IBatchStore batches = new DatabaseBatchStore(files, databases, TimeProvider.System);
        var foreignFailedId = Guid.NewGuid();
        var foreignPayload = new JobPayload { Id = foreignFailedId, Queue = "foreign", Job = "keep", Data = "{}" };
        await failedJobs.LogAsync(new FailedJob(foreignFailedId, "database", "foreign", foreignPayload, "err", DateTimeOffset.UtcNow), Token);
        var foreignBatchId = Guid.NewGuid();
        await batches.CreateAsync(foreignBatchId, "foreign-batch", 1, new BatchOptions(), Token);
        _ = await batches.RecordSuccessAsync(foreignBatchId, Guid.NewGuid(), Token);

        // Run each contract twice sequentially, then twice concurrently against the same store.
        await RunTwiceAndConcurrentlyAsync(() => DriverContracts.VerifyCacheDriverAsync(() => cache, cancellationToken: Token));
        await RunTwiceAndConcurrentlyAsync(() => DriverContracts.VerifyAtomicStoreAsync(_ => atomics, sharedClock: true, Token));
        await RunTwiceAndConcurrentlyAsync(() => DriverContracts.VerifyNotificationStoreAsync(() => notifications, Token));
        await RunTwiceAndConcurrentlyAsync(() => DriverContracts.VerifyDatabaseDriverAsync(() => connection, Token));
        await RunTwiceAndConcurrentlyAsync(() => DriverContracts.VerifyQueueDriverAsync(() => queue, () => failedJobs, () => batches, cancellationToken: Token));

        // Verify all foreign records survived untouched.
        Assert.Equal("stay", (await cache.ExecuteAsync(new("data:foreign", "keep", CacheVerb.Get), Token))?.Value);
        Assert.False(await atomics.LockAsync("foreign-lock", "other", TimeSpan.FromMinutes(1), Token));
        Assert.Single(await notifications.ListAsync("user", "foreign", unreadOnly: false, Token));
        Assert.Single(await failedJobs.ListAsync(foreignFailedId, Token));
        Assert.NotNull(await batches.FindAsync(foreignBatchId, Token));
        var tables = await connection.QueryAsync(dbDriver.ListTables, static row => row.GetString(1), Token);
        Assert.Contains("foreign_keep", tables);
    }

    [Fact]
    public async Task ValidatesFactoriesAndAssertionHelpers()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyCacheDriverAsync(null!, cancellationToken: Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyCacheDriverAsync(() => null!, cancellationToken: Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyAtomicStoreAsync(null!, false, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyAtomicStoreAsync(_ => null!, true, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyNotificationStoreAsync(null!, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyNotificationStoreAsync(() => null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyDatabaseDriverAsync(null!, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyDatabaseDriverAsync(() => null!, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyQueueDriverAsync(null!, cancellationToken: Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyQueueDriverAsync(() => null!, cancellationToken: Token));

        var thatError = Assert.Throws<TestAssertionException>(() => ContractAssert.That(false, "sample.rule", "broken"));
        Assert.Contains("sample.rule", thatError.Message, StringComparison.Ordinal);
        var rangeError = Assert.Throws<TestAssertionException>(() => ContractAssert.InRange(TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "sample.range"));
        Assert.Contains("sample.range", rangeError.Message, StringComparison.Ordinal);
        var parseError = Assert.Throws<TestAssertionException>(() => ContractAssert.ParseInt("bad", "sample.int"));
        Assert.Contains("sample.int", parseError.Message, StringComparison.Ordinal);
        var jsonError = Assert.Throws<TestAssertionException>(() => ContractAssert.JsonEqual("{}", "{bad", "sample.json"));
        Assert.Contains("sample.json", jsonError.Message, StringComparison.Ordinal);
        var wrongType = await Assert.ThrowsAsync<TestAssertionException>(() =>
            ContractAssert.ThrowsAsync<FormatException>(() => Task.FromException(new InvalidOperationException("wrong")), "sample.throws"));
        Assert.Contains("sample.throws", wrongType.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(wrongType.InnerException);
    }

    private static async Task RunTwiceAndConcurrentlyAsync(Func<Task> run)
    {
        await run().ConfigureAwait(true);
        await run().ConfigureAwait(true);
        await Task.WhenAll(run(), run()).ConfigureAwait(true);
    }
}
