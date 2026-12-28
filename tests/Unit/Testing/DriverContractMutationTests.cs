using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

/// <summary>Proves that small broken drivers fail each contract with a named <see cref="TestAssertionException"/> and slow drivers pass.</summary>
public sealed class DriverContractMutationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task AssertRuleFailsAsync(Func<Task> run, string rule)
    {
        var error = await Assert.ThrowsAsync<TestAssertionException>(run).ConfigureAwait(true);
        Assert.Contains(rule, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NotificationContractCatchesOrderTypeIsolationMalformedJsonAndWrongType()
    {
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(orderByIdOnly: true), Token),
            "notifications.list.order");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(ignoreTypeOnUnread: true), Token),
            "notifications.isolation.mark_unread");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(corruptJson: true), Token),
            "notifications.data.roundtrip");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(corruptType: true), Token),
            "notifications.list.fields");
    }

    [Fact]
    public async Task CacheContractCatchesAllBadIncrementsAndSupportsSlowDriverWithClock()
    {
        using var inner = new ArrayCache();
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyCacheDriverAsync(() => new MalformedCounterCacheDriver(inner, onlyKeyNamedKey: true), cancellationToken: Token),
            "cache.increment.concurrent");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyCacheDriverAsync(() => new MalformedCounterCacheDriver(inner, onlyKeyNamedKey: false), cancellationToken: Token),
            "cache.increment.start");

        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UtcNow);
        using var clocked = new ArrayCache(clock);
        await DriverContracts.VerifyCacheDriverAsync(
            () => new SlowClockCacheDriver(clocked, clock, TimeSpan.FromSeconds(4)),
            advanceTime: delay =>
            {
                clock.Advance(delay);
                return Task.CompletedTask;
            },
            cancellationToken: Token);
    }

    [Fact]
    public async Task AtomicAndDatabaseContractsCatchPruneAndNullFilterBugs()
    {
        var lockPruningStore = new OverPruningAtomicStore(new MemoryAtomicStore(TimeProvider.System), deleteLock: true);
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyAtomicStoreAsync(_ => lockPruningStore, sharedClock: true, Token),
            "atomic.prune.keeps_live");

        var counterPruningStore = new OverPruningAtomicStore(new MemoryAtomicStore(TimeProvider.System), deleteLock: false);
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyAtomicStoreAsync(_ => counterPruningStore, sharedClock: true, Token),
            "atomic.prune.keeps_live_counter");

        var sqlite = new SqliteDatabaseDriver();
        var missingConn = new DatabaseConnection("default", new MutatedDatabaseDriver(sqlite, hideMissingTable: true),
            sqlite.CreateDataSource(new SqliteConnectionOptions("default", ":memory:")));
        await using var missingLifetime = missingConn.ConfigureAwait(true);
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyDatabaseDriverAsync(() => missingConn, Token),
            "database.missing_table");

        var nullFilterConn = new DatabaseConnection("default", new MutatedDatabaseDriver(sqlite, ignoreNullFilter: true),
            sqlite.CreateDataSource(new SqliteConnectionOptions("default", ":memory:")));
        await using var nullFilterLifetime = nullFilterConn.ConfigureAwait(true);
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyDatabaseDriverAsync(() => nullFilterConn, Token),
            "database.exists.null_filter");
    }

    [Fact]
    public async Task QueueContractCatchesClearIsolationPayloadCorruptionAndSupportsSlowDriver()
    {
        var (workspace, databases, files, queue) = await DriverContractsTests.CreateSqliteQueueAsync("queue-mut-", Token);
        using var workspaceLifetime = workspace;
        await using var dbLifetime = databases.ConfigureAwait(true);
        await using var filesLifetime = files.ConfigureAwait(true);

        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyQueueDriverAsync(() => new NullQueueDriver(), cancellationToken: Token),
            "queue.size");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyQueueDriverAsync(() => new MutatedQueueDriver(queue, clearAllQueues: true), cancellationToken: Token),
            "queue.clear.isolation");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyQueueDriverAsync(() => new MutatedQueueDriver(queue, corruptJobName: true), cancellationToken: Token),
            "queue.pop.payload");
        await AssertRuleFailsAsync(
            () => DriverContracts.VerifyQueueDriverAsync(
                () => queue,
                createFailedJobs: () => new EmptiedFailedJobStore(),
                cancellationToken: Token),
            "queue.failed.payload");

        var slow = new MutatedQueueDriver(queue, popPause: TimeSpan.FromMilliseconds(160));
        await DriverContracts.VerifyQueueDriverAsync(() => slow, cancellationToken: Token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var cancelling = new MutatedQueueDriver(queue, cancelOnFirstPop: cts);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DriverContracts.VerifyQueueDriverAsync(() => cancelling, cancellationToken: cts.Token));
        foreach (var name in cancelling.SeenQueues)
            Assert.Equal(0L, await queue.SizeAsync(name, Token));
    }

    private sealed class MutatedNotificationStore(
        bool orderByIdOnly = false,
        bool ignoreTypeOnUnread = false,
        bool corruptJson = false,
        bool corruptType = false) : INotificationStore
    {
        private readonly MemoryNotificationStore inner = new();
        public Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken) => inner.SaveAsync(notification, cancellationToken);
        public async Task<IReadOnlyList<StoredNotification>> ListAsync(string recipientType, string recipientId, bool unreadOnly, CancellationToken cancellationToken)
        {
            var items = await inner.ListAsync(recipientType, recipientId, unreadOnly, cancellationToken).ConfigureAwait(false);
            if (orderByIdOnly)
                items = [.. items.OrderByDescending(static n => n.Id)];
            if (corruptJson)
                items = [.. items.Select(static n => n with { Data = "{broken" })];
            if (corruptType)
                items = [.. items.Select(static n => n with { Type = "wrong-type" })];
            return items;
        }
        public Task<bool> MarkAsReadAsync(Ulid id, string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken) =>
            inner.MarkAsReadAsync(id, recipientType, recipientId, readAt, cancellationToken);
        public async Task<bool> MarkAsUnreadAsync(Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
            await inner.MarkAsUnreadAsync(id, recipientType, recipientId, cancellationToken).ConfigureAwait(false)
            || (ignoreTypeOnUnread && await inner.MarkAsUnreadAsync(id, "user", recipientId, cancellationToken).ConfigureAwait(false));
        public Task<int> MarkAllAsReadAsync(string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken) =>
            inner.MarkAllAsReadAsync(recipientType, recipientId, readAt, cancellationToken);
        public Task<bool> DeleteAsync(Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
            inner.DeleteAsync(id, recipientType, recipientId, cancellationToken);
    }

    private sealed class SlowClockCacheDriver(ICacheDriver inner, Clock clock, TimeSpan latency) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Key is "claim" or "hits")
                clock.Advance(latency);
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class MalformedCounterCacheDriver(ICacheDriver inner, bool onlyKeyNamedKey) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            var result = await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
            if (operation.Verb == CacheVerb.Increment && result is not null && (!onlyKeyNamedKey || operation.Key == "key"))
                return result with { Value = "bad" };
            return result;
        }
    }

    private sealed class OverPruningAtomicStore(MemoryAtomicStore inner, bool deleteLock) : IAtomicStore
    {
        private string? lastLock;
        private string? lastCounter;
        public StoreReach Reach => inner.Reach;
        public Task<bool> LockAsync(string key, string owner, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            lastLock = key;
            return inner.LockAsync(key, owner, lifetime, cancellationToken);
        }
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => inner.UnlockAsync(key, owner, cancellationToken);
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken)
        {
            lastCounter = key;
            return inner.IncrementAsync(key, window, cancellationToken);
        }
        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) => inner.ReadCountAsync(key, cancellationToken);
        public Task SetAsync(string key, long value, TimeSpan lifetime, CancellationToken cancellationToken) => inner.SetAsync(key, value, lifetime, cancellationToken);
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => inner.ForgetAsync(key, cancellationToken);
        public async Task<int> PruneAsync(CancellationToken cancellationToken)
        {
            var victim = deleteLock ? lastLock : lastCounter;
            if (victim is not null)
                await inner.ForgetAsync(victim, cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private sealed class MutatedDatabaseDriver(IDatabaseDriver inner, bool hideMissingTable = false, bool ignoreNullFilter = false) : IDatabaseDriver
    {
        public string Name => inner.Name;
        public IDatabaseMigrationDialect Migrations => inner.Migrations;
        public bool FailedStatementAbortsTransaction => inner.FailedStatementAbortsTransaction;
        public bool IsMissingTable(DbException exception) => !hideMissingTable && inner.IsMissingTable(exception);
        public SqlQuery ListTables => inner.ListTables;
        public SqlQuery ReadAsText(string schema, string table) => inner.ReadAsText(schema, table);
        public DatabaseConnectionOptions ReadSettings(Larasharp.Framework.Configuration.Env env, string connection, string basePath) => throw new NotSupportedException();
        public StoreReach ReachOf(DatabaseConnectionOptions options) => throw new NotSupportedException();
        public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) => throw new NotSupportedException();
        public string FormatParameter(int index) => inner.FormatParameter(index);
        public void BindParameter(DbParameter parameter, int index, object? value) => inner.BindParameter(parameter, index, value);
        public string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
        public bool IsTransientFailure(Exception exception) => false;
        public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) =>
            ignoreNullFilter
                ? inner.ExistsAsync(connection, lookup with { Filters = [.. lookup.Filters.Where(static f => f.Value is not null)] }, cancellationToken)
                : inner.ExistsAsync(connection, lookup, cancellationToken);
        public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) => Task.FromResult<DatabaseSessionContext?>(null);
    }

    private sealed class MutatedQueueDriver(
        IQueueDriver inner,
        bool clearAllQueues = false,
        bool corruptJobName = false,
        TimeSpan? popPause = null,
        CancellationTokenSource? cancelOnFirstPop = null) : IQueueDriver
    {
        private readonly HashSet<string> queues = new(StringComparer.Ordinal);
        public IReadOnlyCollection<string> SeenQueues => queues;
        public StoreReach Reach => inner.Reach;
        public bool JoinsTransactions => inner.JoinsTransactions;
        public Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
        {
            queues.Add(payload.Queue);
            return inner.PushAsync(payload, delay, cancellationToken);
        }
        public async Task<ReservedJob?> PopAsync(IReadOnlyList<string> queueNames, TimeSpan lease, CancellationToken cancellationToken)
        {
            if (cancelOnFirstPop is not null)
            {
                await cancelOnFirstPop.CancelAsync().ConfigureAwait(false);
                cancelOnFirstPop.Token.ThrowIfCancellationRequested();
            }
            if (popPause is { } pause)
                await Task.Delay(pause, cancellationToken).ConfigureAwait(false);
            var job = await inner.PopAsync(queueNames, lease, cancellationToken).ConfigureAwait(false);
            return job is not null && corruptJobName ? job with { Payload = job.Payload with { Job = "wrong.job" } } : job;
        }
        public async Task ClearAsync(string queue, CancellationToken cancellationToken)
        {
            if (!clearAllQueues)
            {
                await inner.ClearAsync(queue, cancellationToken).ConfigureAwait(false);
                return;
            }
            foreach (var name in queues.ToArray())
                await inner.ClearAsync(name, cancellationToken).ConfigureAwait(false);
        }
        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => inner.SizeAsync(queue, cancellationToken);
        public Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => inner.PostponeAsync(job, delay, cancellationToken);
        public Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => inner.ReleaseAsync(job, delay, cancellationToken);
        public Task<bool> DeleteOwnedAsync(ReservedJob job, CancellationToken cancellationToken) => inner.DeleteOwnedAsync(job, cancellationToken);
        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => inner.DeleteAsync(job, cancellationToken);
    }

    private sealed class EmptiedFailedJobStore : IFailedJobStore
    {
        private readonly List<FailedJob> items = [];
        public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
        {
            items.Add(job);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken)
        {
            var matched = id is { } target ? items.Where(j => j.Id == target) : items;
            return Task.FromResult<IReadOnlyList<FailedJob>>([.. matched.Select(static j => j with { Payload = j.Payload with { Data = "{}" } })]);
        }
        public Task<bool> ForgetLoggedAsync(FailedJob job, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(j => j.Id == job.Id) > 0);
        public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
            Task.FromResult(id is { } target ? items.RemoveAll(j => j.Id == target) : 0);
        public Task<int> PruneAsync(DateTimeOffset cutoff, CancellationToken cancellationToken) =>
            Task.FromResult(items.RemoveAll(j => j.FailedAt < cutoff));
    }
}
