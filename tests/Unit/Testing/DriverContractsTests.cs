using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Testing.DriverChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class DriverContractsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PassesForBuiltInMemoryAndSqliteImplementations()
    {
        using var cache = new ArrayCache();
        await DriverContracts.VerifyCacheDriverAsync(() => cache, Token);

        var atomics = new MemoryAtomicStore(TimeProvider.System);
        await DriverContracts.VerifyAtomicStoreAsync(_ => atomics, sharedClock: true, Token);

        await DriverContracts.VerifyNotificationStoreAsync(() => new MemoryNotificationStore(), Token);

        var dbDriver = new SqliteDatabaseDriver();
        var connection = new DatabaseConnection("default", dbDriver, dbDriver.CreateDataSource(new SqliteConnectionOptions("default", ":memory:")));
        await using var lifetime = connection.ConfigureAwait(true);
        await DriverContracts.VerifyDatabaseDriverAsync(() => connection, Token);
    }

    [Fact]
    public async Task ReportsFailedRuleNameWhenDriversViolateContracts()
    {
        var cacheError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyCacheDriverAsync(() => new BrokenCacheDriver(), Token));
        Assert.Contains("cache.ttl.range", cacheError.Message, StringComparison.Ordinal);

        var atomicError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyAtomicStoreAsync(_ => new BrokenAtomicStore(), sharedClock: true, Token));
        Assert.Contains("atomic.lock.concurrent", atomicError.Message, StringComparison.Ordinal);

        var notificationError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyNotificationStoreAsync(() => new BrokenNotificationStore(), Token));
        Assert.Contains("notifications.data.json", notificationError.Message, StringComparison.Ordinal);

        var queueError = await Assert.ThrowsAsync<TestAssertionException>(() =>
            DriverContracts.VerifyQueueDriverAsync(() => new NullQueueDriver(), cancellationToken: Token));
        Assert.Contains("queue.size", queueError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidatesFactoriesAndAssertionHelpers()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => DriverContracts.VerifyCacheDriverAsync(null!, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverContracts.VerifyCacheDriverAsync(() => null!, Token));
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
        var wrongType = await Assert.ThrowsAsync<TestAssertionException>(() =>
            ContractAssert.ThrowsAsync<FormatException>(() => Task.FromException(new InvalidOperationException("wrong")), "sample.throws"));
        Assert.Contains("sample.throws", wrongType.Message, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(wrongType.InnerException);
    }

    private sealed class BrokenCacheDriver : ICacheDriver
    {
        public StoreReach Reach => StoreReach.Process;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            Task.FromResult<CacheEntry?>(null);
    }

    private sealed class BrokenAtomicStore : IAtomicStore
    {
        public StoreReach Reach => StoreReach.Process;
        public Task<bool> LockAsync(string key, string owner, TimeSpan lifetime, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<AtomicCount?> ReadCountAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task SetAsync(string key, long value, TimeSpan lifetime, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<int> PruneAsync(CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class BrokenNotificationStore : INotificationStore
    {
        public Task SaveAsync(StoredNotification notification, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyList<StoredNotification>> ListAsync(string recipientType, string recipientId, bool unreadOnly, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<StoredNotification>>([]);
        public Task<bool> MarkAsReadAsync(Ulid id, string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<bool> MarkAsUnreadAsync(Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
        public Task<int> MarkAllAsReadAsync(string recipientType, string recipientId, DateTimeOffset readAt, CancellationToken cancellationToken) =>
            Task.FromResult(0);
        public Task<bool> DeleteAsync(Ulid id, string recipientType, string recipientId, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }
}
