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
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

/// <summary>Proves that small broken drivers fail each contract with a named <see cref="TestAssertionException"/>.</summary>
public sealed class DriverContractMutationTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NotificationContractCatchesIdOnlyOrderingAndTypeIgnoringMarkUnreadAndMalformedJson()
    {
        var orderError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(orderByIdOnly: true), Token));
        Assert.Contains("notifications.list.order", orderError.Message, StringComparison.Ordinal);

        var unreadError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(ignoreTypeOnUnread: true), Token));
        Assert.Contains("notifications.isolation.mark_unread", unreadError.Message, StringComparison.Ordinal);

        var jsonError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyNotificationStoreAsync(() => new MutatedNotificationStore(corruptJson: true), Token));
        Assert.Contains("notifications.data.roundtrip", jsonError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CacheContractCatchesMalformedCounterAnswerAndSupportsClockAdvancement()
    {
        using var inner = new ArrayCache();
        var malformedError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyCacheDriverAsync(() => new MalformedCounterCacheDriver(inner), cancellationToken: Token));
        Assert.Contains("cache.increment.concurrent", malformedError.Message, StringComparison.Ordinal);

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
    public async Task AtomicQueueAndDatabaseContractsCatchTargetedDriverBugs()
    {
        var atomicStore = new OverPruningAtomicStore(new MemoryAtomicStore(TimeProvider.System));
        var atomicError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyAtomicStoreAsync(_ => atomicStore, sharedClock: true, Token));
        Assert.Contains("atomic.prune.keeps_live", atomicError.Message, StringComparison.Ordinal);

        var queueError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyQueueDriverAsync(() => new NullQueueDriver(), cancellationToken: Token));
        Assert.Contains("queue.size", queueError.Message, StringComparison.Ordinal);

        var sqlite = new SqliteDatabaseDriver();
        var connection = new DatabaseConnection("default", new BlindMissingTableDriver(sqlite),
            sqlite.CreateDataSource(new SqliteConnectionOptions("default", ":memory:")));
        await using var lifetime = connection.ConfigureAwait(true);
        var dbError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyDatabaseDriverAsync(() => connection, Token));
        Assert.Contains("database.missing_table", dbError.Message, StringComparison.Ordinal);
    }

    private sealed class MutatedNotificationStore(
        bool orderByIdOnly = false,
        bool ignoreTypeOnUnread = false,
        bool corruptJson = false) : INotificationStore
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

    private sealed class MalformedCounterCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            var result = await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
            return operation.Verb == CacheVerb.Increment && operation.Key == "key" && result is not null
                ? result with { Value = "not-an-int" }
                : result;
        }
    }

    private sealed class OverPruningAtomicStore(MemoryAtomicStore inner) : IAtomicStore
    {
        private string? lastLock;
        public StoreReach Reach => inner.Reach;
        public Task<bool> LockAsync(string key, string owner, TimeSpan lifetime, CancellationToken cancellationToken)
        {
            lastLock = key;
            return inner.LockAsync(key, owner, lifetime, cancellationToken);
        }
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => inner.UnlockAsync(key, owner, cancellationToken);
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => inner.IncrementAsync(key, window, cancellationToken);
        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) => inner.ReadCountAsync(key, cancellationToken);
        public Task SetAsync(string key, long value, TimeSpan lifetime, CancellationToken cancellationToken) => inner.SetAsync(key, value, lifetime, cancellationToken);
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => inner.ForgetAsync(key, cancellationToken);
        public async Task<int> PruneAsync(CancellationToken cancellationToken)
        {
            if (lastLock is not null)
                await inner.ForgetAsync(lastLock, cancellationToken).ConfigureAwait(false);
            return 1;
        }
    }

    private sealed class BlindMissingTableDriver(IDatabaseDriver inner) : IDatabaseDriver
    {
        public string Name => inner.Name;
        public IDatabaseMigrationDialect Migrations => inner.Migrations;
        public bool FailedStatementAbortsTransaction => inner.FailedStatementAbortsTransaction;
        public bool IsMissingTable(DbException exception) => false;
        public SqlQuery ListTables => inner.ListTables;
        public SqlQuery ReadAsText(string schema, string table) => inner.ReadAsText(schema, table);
        public DatabaseConnectionOptions ReadSettings(Larasharp.Framework.Configuration.Env env, string connection, string basePath) => throw new NotSupportedException();
        public StoreReach ReachOf(DatabaseConnectionOptions options) => throw new NotSupportedException();
        public DbDataSource CreateDataSource(DatabaseConnectionOptions options, bool useReadReplica = false) => throw new NotSupportedException();
        public string FormatParameter(int index) => inner.FormatParameter(index);
        public void BindParameter(DbParameter parameter, int index, object? value) => inner.BindParameter(parameter, index, value);
        public string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);
        public bool IsTransientFailure(Exception exception) => false;
        public Task<bool> ExistsAsync(IDatabaseConnection connection, DatabaseLookup lookup, CancellationToken cancellationToken) => inner.ExistsAsync(connection, lookup, cancellationToken);
        public Task ApplySessionContextAsync(DbConnection connection, DbTransaction transaction, DatabaseSessionContext? context, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<DatabaseSessionContext?> ReadSessionContextAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken = default) => Task.FromResult<DatabaseSessionContext?>(null);
    }
}
