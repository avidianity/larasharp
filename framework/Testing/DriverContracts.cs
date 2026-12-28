using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Testing.DriverChecks;

namespace Larasharp.Framework.Testing;

/// <summary>Reusable behavioral contract checks that driver authors can run against their own implementations.</summary>
public static class DriverContracts
{
    /// <summary>Verifies an <see cref="ICacheDriver"/> implementation against the framework cache contract.</summary>
    public static Task VerifyCacheDriverAsync(
        Func<ICacheDriver> createDriver,
        Func<TimeSpan, Task>? advanceTime = null,
        CancellationToken cancellationToken = default) =>
        CacheDriverContract.VerifyAsync(createDriver, advanceTime, cancellationToken);

    /// <summary>Verifies an <see cref="IAtomicStore"/> implementation against the framework lock and counter contract.</summary>
    public static Task VerifyAtomicStoreAsync(
        Func<TimeProvider, IAtomicStore> createStore,
        bool sharedClock = false,
        CancellationToken cancellationToken = default) =>
        AtomicStoreContract.VerifyAsync(createStore, sharedClock, cancellationToken);

    /// <summary>Verifies an <see cref="INotificationStore"/> implementation against the framework notification storage contract.</summary>
    public static Task VerifyNotificationStoreAsync(
        Func<INotificationStore> createStore,
        CancellationToken cancellationToken = default) =>
        NotificationStoreContract.VerifyAsync(createStore, cancellationToken);

    /// <summary>Verifies an <see cref="IDatabaseDriver"/> implementation through an open <see cref="IDatabaseConnection"/>.</summary>
    public static Task VerifyDatabaseDriverAsync(
        Func<IDatabaseConnection> createConnection,
        CancellationToken cancellationToken = default) =>
        DatabaseDriverContract.VerifyAsync(createConnection, cancellationToken);

    /// <summary>Verifies an <see cref="IQueueDriver"/> and optional failed-job and batch stores against the framework queue contract.</summary>
    public static Task VerifyQueueDriverAsync(
        Func<IQueueDriver> createDriver,
        Func<IFailedJobStore>? createFailedJobs = null,
        Func<IBatchStore>? createBatches = null,
        Func<TimeSpan, Task>? advanceTime = null,
        CancellationToken cancellationToken = default) =>
        QueueDriverContract.VerifyAsync(createDriver, createFailedJobs, createBatches, advanceTime, cancellationToken);
}
