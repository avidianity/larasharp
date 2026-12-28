using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Notifications;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed partial class QueueFakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task SelectiveFakeWrapsBackendConnection()
    {
        var services = JobProviderTests.Services();
        var driver = new RecordingDriver();
        services.AddSingleton<IQueueBackend>(new Backend(driver));
        var fake = QueueFake.Register(services).Except(typeof(RecordJob));
        await using var root = services.BuildServiceProvider();
        var queue = root.GetRequiredService<QueueManager>();
        Assert.Throws<ArgumentException>(() => queue.Connection("redis"));
        Assert.Throws<ArgumentException>(() => queue.Connection("database"));
        var options = new DispatchOptions { Connection = "custom" };
        await queue.DispatchAsync(new ControlJob(), options, Token);
        fake.AssertPushedOn<ControlJob>("priority");
        await queue.DispatchAsync(new RecordJob { Name = "forward" }, options, Token);
        Assert.Equal("priority", Assert.Single(driver.Pushed).Queue);
        fake.AssertPushedCount(1);
    }

    private sealed class Backend(RecordingDriver driver) : IQueueBackend
    {
        public (string Name, StoreReach Reach)? FindConnection(IServiceProvider services) => ("custom", driver.Reach);

        public QueueConnection CreateConnection(IServiceProvider services) => new("custom", driver) { Queue = "priority" };
    }

    [Fact]
    public async Task QueueFakeRegisterReplacesConnectionsPreservesOptionsAndSupportsAssertions()
    {
        var services = JobProviderTests.Services("redis");
        services.AddSingleton<StackExchange.Redis.ConnectionMultiplexer>(_ => throw new IOException("Unexpected Redis connection."));
        services.AddSingleton(new QueueConnection("database", new RecordingDriver()));
        var clock = new Clock();
        clock.Freeze(Now);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(new QueueConnection("audit", new NullQueueDriver()) { Queue = "invoices", AfterCommit = true });

        var fake = QueueFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        await new QueueServiceProvider().BootAsync(root, Token);
        Assert.Same(fake, root.GetRequiredService<QueueFake>());

        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        fake.AssertNothingPushed();
        fake.AssertNothingBatched();
        fake.AssertBatchCount(0);
        Assert.Throws<InvalidOperationException>(() => fake.AssertBatched());
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushed<RecordJob>());

        await queue.DispatchAsync(new RecordJob { Name = "first" }, new DispatchOptions { Queue = "emails", Delay = TimeSpan.FromSeconds(30) }, Token);
        await queue.DispatchAsync(new RecordJob { Name = "second" }, new DispatchOptions { Connection = "audit" }, Token);
        await queue.DispatchAsync(new ControlJob(), new DispatchOptions { Connection = "database" }, Token);

        fake.AssertPushed<RecordJob>();
        fake.AssertPushedTimes<RecordJob>(2);
        fake.AssertPushedTimes<RecordJob>(1, job => job.Name == "first");
        fake.AssertNotPushed<FlakyJob>();
        fake.AssertNotPushed<RecordJob>(job => job.Name == "missing");
        fake.AssertPushedOn<RecordJob>("emails", job => job.Name == "first");
        fake.AssertPushedOn<RecordJob>("invoices", job => job.Name == "second");
        fake.AssertPushedOnConnection<RecordJob>("redis", job => job.Name == "first");
        fake.AssertPushedOnConnection<RecordJob>("audit", job => job.Name == "second");
        fake.AssertPushedOnConnection<ControlJob>("database");
        fake.AssertPushedDelayed<RecordJob>(TimeSpan.FromSeconds(30), job => job.Name == "first");
        fake.AssertPushedCount(3);

        Assert.Equal(1, await queue.SizeAsync("emails", "redis", Token));
        Assert.Equal(1, await queue.SizeAsync("invoices", "audit", Token));
        Assert.Equal(3, fake.Payloads.Count);
        Assert.Equal(Now.AddSeconds(30), fake.AvailableAt(fake.Payloads[0].Id));

        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedTimes<RecordJob>(1));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotPushed<RecordJob>());
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedOn<RecordJob>("other"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedOnConnection<RecordJob>("sync"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedDelayed<RecordJob>(TimeSpan.FromMinutes(1)));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedCount(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => fake.AssertPushedDelayed<RecordJob>(TimeSpan.Zero));

        await queue.Connection("audit").Driver.ClearAsync("invoices", Token);
        Assert.Equal(0, await queue.SizeAsync("invoices", "audit", Token));
        fake.AssertPushedCount(2);
    }

    [Fact]
    public async Task QueueFakeSupportsChainBatchAndNotificationAssertionsWithoutDatabase()
    {
        await using var root = BuildFrozenFake("sync");
        var fake = root.GetRequiredService<QueueFake>();
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        var notifier = scope.ServiceProvider.GetRequiredService<Notifier>();

        // Chains
        await queue.ChainAsync([new RecordJob { Name = "a" }, new ControlJob(), new FlakyJob { Name = "c" }], new DispatchOptions(), null, Token);
        await queue.DispatchAsync(new RecordJob { Name = "solo" }, Token);
        fake.AssertChained([typeof(RecordJob), typeof(ControlJob), typeof(FlakyJob)]);
        fake.AssertPushedWithChain<RecordJob>([typeof(ControlJob), typeof(FlakyJob)], job => job.Name == "a");
        fake.AssertPushedWithoutChain<RecordJob>(job => job.Name == "solo");

        Assert.Throws<InvalidOperationException>(() => fake.AssertChained([typeof(RecordJob), typeof(FlakyJob)]));
        Assert.Throws<InvalidOperationException>(() => fake.AssertChained([typeof(RecordJob), typeof(FlakyJob), typeof(ControlJob)]));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedWithChain<RecordJob>([typeof(ControlJob)]));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedWithoutChain<RecordJob>(job => job.Name == "a"));
        Assert.Throws<ArgumentException>(() => fake.AssertChained([]));
        Assert.Throws<ArgumentException>(() => fake.AssertChained([typeof(RecordJob), null!]));

        // Batches without PostgreSQL
        var batchId = await queue.BatchAsync(
            new BatchDispatch("exports", [new RecordJob { Name = "b1" }, new UniqueJob { Key = "u1" }, new UniqueJob { Key = "u1" }])
            {
                Then = new ControlJob(),
            },
            new DispatchOptions { Queue = "batches" },
            Token);

        fake.AssertBatched();
        fake.AssertBatched(batch => batch.Id == batchId && batch.Name == "exports" && batch.TotalJobs == 3 && batch.Options.Then is not null);
        fake.AssertBatchCount(1);
        fake.AssertBatchCount(1, batch => batch.Name == "exports");
        Assert.Throws<InvalidOperationException>(fake.AssertNothingBatched);
        Assert.Throws<InvalidOperationException>(() => fake.AssertBatchCount(2));
        Assert.Throws<InvalidOperationException>(() => fake.AssertBatched(batch => batch.Name == "other"));

        // Duplicate unique job completed via IBatchStore.RecordSuccessAsync; 2 unique payloads pushed in batch.
        var batchJobs = fake.BatchJobs(batchId);
        Assert.Equal(2, batchJobs.Count);
        var storedBatch = await queue.Batches!.FindAsync(batchId, Token);
        Assert.NotNull(storedBatch);
        Assert.Equal(2, storedBatch.PendingJobs);

        // Notifications
        var buyer = new Recipient("buyer-1") { Email = "buyer@example.test", Phone = "+15550100" };
        await notifier.SendAsync(buyer, new InvoiceReady { DueAt = Now }, Token);
        fake.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Mail);
        fake.AssertNotificationQueued<InvoiceReady>(buyer, Notification.Text);
        fake.AssertNotificationNotQueued<InvoiceReady>(buyer, Notification.Database);
        fake.AssertNotificationNotQueued<InvoiceReady>(new Recipient("other"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotificationNotQueued<InvoiceReady>(buyer));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotificationNotQueued<InvoiceReady>(buyer, Notification.Mail));
        Assert.Throws<ArgumentNullException>(() => fake.AssertNotificationQueued<InvoiceReady>(null!, Notification.Mail));
        Assert.Throws<ArgumentNullException>(() => fake.AssertNotificationNotQueued<InvoiceReady>(null!));
    }

    [Fact]
    public async Task QueueFakeBatchStoreHandlesCancelFailurePruneAndFactoryRegistry()
    {
        var clock = new Clock();
        clock.Freeze(Now);
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(clock);
        new QueueServiceProvider().Register(services);
        services.AddSingleton(_ => JobDiscovery.Discover(typeof(QueueFakeTests).Assembly, typeof(Harness).Assembly));
        var fake = QueueFake.Register(services);

        // Before DI builds QueueSetup, reading jobs throws a clear error.
        Assert.Throws<InvalidOperationException>(() => fake.Pushed<RecordJob>());

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        var batchId = await queue.BatchAsync(
            new BatchDispatch("work", [new RecordJob { Name = "j1" }, new RecordJob { Name = "j2" }]),
            new DispatchOptions(),
            Token);

        // Cancel is idempotent and ignores unknown IDs; failure cancels when requested and marks batch finished.
        await fake.CancelAsync(Guid.NewGuid(), Token);
        await fake.CancelAsync(batchId, Token);
        await fake.CancelAsync(batchId, Token);
        var cancelled = await fake.FindAsync(batchId, Token);
        Assert.NotNull(cancelled?.CancelledAt);

        IBatchStore store = fake;
        Assert.Null(await store.RecordSuccessAsync(Guid.NewGuid(), Guid.NewGuid(), Token));
        var unknown = await store.RecordFailureAsync(Guid.NewGuid(), Guid.NewGuid(), cancel: true, Token);
        Assert.Null(unknown);

        var singleBatchId = await queue.BatchAsync(
            new BatchDispatch("single", [new RecordJob { Name = "only" }]),
            new DispatchOptions(),
            Token);
        var done = await store.RecordSuccessAsync(singleBatchId, Guid.NewGuid(), Token);
        Assert.NotNull(done);
        Assert.True(done.NewlyCompleted);
        Assert.True(done.NewlyFinished);

        var uncancelledFailBatchId = await queue.BatchAsync(
            new BatchDispatch("fail-cancel", [new RecordJob { Name = "f1" }]),
            new DispatchOptions(),
            Token);
        var failCancel = await store.RecordFailureAsync(uncancelledFailBatchId, Guid.NewGuid(), cancel: true, Token);
        Assert.NotNull(failCancel);
        Assert.True(failCancel.FirstFailure);
        Assert.True(failCancel.NewlyFinished);
        Assert.NotNull((await fake.FindAsync(uncancelledFailBatchId, Token))?.CancelledAt);

        var unfinishedBatchId = await queue.BatchAsync(
            new BatchDispatch("still-running", [new RecordJob { Name = "r1" }]),
            new DispatchOptions(),
            Token);

        var twoJobBatchId = await queue.BatchAsync(
            new BatchDispatch("two-job", [new RecordJob { Name = "a1" }, new RecordJob { Name = "a2" }]),
            new DispatchOptions(),
            Token);

        var firstFail = await store.RecordFailureAsync(twoJobBatchId, Guid.NewGuid(), cancel: false, Token);
        Assert.NotNull(firstFail);
        Assert.True(firstFail.FirstFailure);
        Assert.False(firstFail.NewlyFinished);

        var secondFail = await store.RecordFailureAsync(twoJobBatchId, Guid.NewGuid(), cancel: true, Token);
        Assert.NotNull(secondFail);
        Assert.True(secondFail.NewlyFinished);

        // Cancelling a multi-job batch on first failure (allowFailures: false) fires NewlyFinished once.
        var cancelFirstBatchId = await queue.BatchAsync(
            new BatchDispatch("cancel-first", [new RecordJob { Name = "c1" }, new RecordJob { Name = "c2" }]),
            new DispatchOptions(),
            Token);
        var cancelFirst = await store.RecordFailureAsync(cancelFirstBatchId, Guid.NewGuid(), cancel: true, Token);
        Assert.NotNull(cancelFirst);
        Assert.True(cancelFirst.FirstFailure);
        Assert.True(cancelFirst.NewlyFinished);
        var cancelSecond = await store.RecordFailureAsync(cancelFirstBatchId, Guid.NewGuid(), cancel: true, Token);
        Assert.NotNull(cancelSecond);
        Assert.False(cancelSecond.NewlyFinished);

        Assert.Equal(0, await fake.PruneAsync(Now, Token));
        Assert.Equal(4, await fake.PruneAsync(Now.AddSeconds(1), Token));
        Assert.Null(await fake.FindAsync(twoJobBatchId, Token));
        Assert.Null(await fake.FindAsync(cancelFirstBatchId, Token));
        Assert.NotNull(await fake.FindAsync(unfinishedBatchId, Token));
    }

    [Fact]
    public async Task StandaloneQueueFakeSupportsSizeClearAndConcurrency()
    {
        var registry = JobDiscovery.Discover(typeof(QueueFakeTests).Assembly, typeof(Harness).Assembly);
        var fake = new QueueFake(registry);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", fake)],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(TimeProvider.System),
            Batches = fake,
        });

        await Task.WhenAll(Enumerable.Range(0, 16)
            .Select(i => queue.DispatchAsync(new RecordJob { Name = $"job-{i}" }, Token)));

        fake.AssertPushedTimes<RecordJob>(16);
        Assert.Equal(16, await fake.SizeAsync("default", Token));
        await fake.ClearAsync("default", Token);
        Assert.Equal(0, await fake.SizeAsync("default", Token));
        fake.AssertNothingPushed();

        // Register with explicit registry and without TimeProvider falls back to TimeProvider.System.
        var minimal = new ServiceCollection();
        new QueueServiceProvider().Register(minimal);
        minimal.AddSingleton(registry);
        var minimalFake = QueueFake.Register(minimal, registry);
        await using var minimalRoot = minimal.BuildServiceProvider(validateScopes: true);
        using var minimalScope = minimalRoot.CreateScope();
        await minimalScope.ServiceProvider.GetRequiredService<QueueManager>().DispatchAsync(new RecordJob { Name = "min" }, Token);
        minimalFake.AssertPushed<RecordJob>(job => job.Name == "min");
    }

    [Fact]
    public async Task QueueFakeRegisterReplacesIBatchStoreInDi()
    {
        var services = JobProviderTests.Services("sync");
        var clock = new Clock();
        clock.Freeze(Now);
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IBatchStore>(new QueueFake(JobDiscovery.Discover(typeof(QueueFakeTests).Assembly, typeof(Harness).Assembly)));

        var fake = QueueFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        var injectedStore = root.GetRequiredService<IBatchStore>();
        Assert.Same(fake, injectedStore);

        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        var batchId = await queue.BatchAsync(new BatchDispatch("direct", [new RecordJob { Name = "a" }]), new DispatchOptions(), Token);
        var found = await injectedStore.FindAsync(batchId, Token);
        Assert.NotNull(found);
        Assert.Equal("direct", found.Name);
        Assert.Equal(Now, found.CreatedAt);
    }

    [Fact]
    public async Task QueueManagerAddToBatchGrowsFakeBatchAndRecordsAddedJobs()
    {
        await using var root = BuildFrozenFake("redis");
        var fake = root.GetRequiredService<QueueFake>();
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();
        var batchId = await queue.BatchAsync(
            new BatchDispatch("growing", [new RecordJob { Name = "first" }]), new DispatchOptions { Queue = "batches" }, Token);

        var updated = await queue.AddToBatchAsync(
            batchId,
            [new RecordJob { Name = "second" }, new RecordJob { Name = "third" }],
            new DispatchOptions { Queue = "batches" },
            Token);

        Assert.NotNull(updated);
        Assert.Equal(batchId, updated.Id);
        Assert.Equal(3, updated.TotalJobs);
        Assert.Equal(3, updated.PendingJobs);
        var stored = Assert.Single(fake.Batches);
        Assert.Equal(3, stored.TotalJobs);
        Assert.Equal(3, stored.PendingJobs);
        Assert.Equal(["first", "second", "third"], fake.BatchJobs(batchId).Cast<RecordJob>().Select(job => job.Name));
        Assert.Equal(3, fake.Payloads.Count);
        Assert.All(fake.Payloads, payload => Assert.Equal(batchId, payload.BatchId));
        fake.AssertPushedOn<RecordJob>("batches", job => job.Name == "third");

        await fake.CancelAsync(batchId, Token);
        Assert.Null(await queue.AddToBatchAsync(batchId, [new RecordJob { Name = "late" }], Token));
        Assert.Equal(3, fake.Payloads.Count);
    }

    [Fact]
    public async Task FakeBatchStoreMatchesDatabaseSemanticsForCancelDeduplicationSuccessPruneAndAddJobs()
    {
        var clock = new Clock();
        clock.Freeze(Now);
        var registry = JobDiscovery.Discover(typeof(QueueFakeTests).Assembly, typeof(Harness).Assembly);
        var fake = new QueueFake(registry, null, clock);
        IBatchStore store = fake;

        // Cancel sets both CancelledAt and FinishedAt, and PruneAsync protects active cancelled batches with PendingJobs > FailedJobs.
        var activeCancelId = Guid.NewGuid();
        await store.CreateAsync(activeCancelId, "active-cancel", 2, new BatchOptions(), Token);
        await fake.CancelAsync(activeCancelId, Token);
        var afterCancel = await fake.FindAsync(activeCancelId, Token);
        Assert.NotNull(afterCancel);
        Assert.Equal(Now, afterCancel.CancelledAt);
        Assert.Equal(Now, afterCancel.FinishedAt);
        Assert.Equal(0, await fake.PruneAsync(Now.AddSeconds(1), Token));

        // AddJobs rejects missing, cancelled, and finished batches, and rejects <= 0 counts.
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fake.AddJobsAsync(activeCancelId, 0, Token));
        Assert.Null(await fake.AddJobsAsync(Guid.NewGuid(), 1, Token));
        Assert.Null(await fake.AddJobsAsync(activeCancelId, 1, Token));

        // Active batch accepts AddJobsAsync.
        var growId = Guid.NewGuid();
        await store.CreateAsync(growId, "grow", 2, new BatchOptions(), Token);
        var grown = await fake.AddJobsAsync(growId, 3, Token);
        Assert.NotNull(grown);
        Assert.Equal(5, grown.TotalJobs);
        Assert.Equal(5, grown.PendingJobs);

        // RecordFailureAsync deduplicates jobId and only finishes on cancel or when pending - failed == 0.
        var dedupId = Guid.NewGuid();
        var failedJobId = Guid.NewGuid();
        await store.CreateAsync(dedupId, "dedup", 2, new BatchOptions(), Token);
        var firstFail = await store.RecordFailureAsync(dedupId, failedJobId, cancel: false, Token);
        Assert.NotNull(firstFail);
        Assert.Equal(1, firstFail.Failed);
        Assert.True(firstFail.FirstFailure);
        Assert.False(firstFail.NewlyFinished);

        var dupFail = await store.RecordFailureAsync(dedupId, failedJobId, cancel: false, Token);
        Assert.NotNull(dupFail);
        Assert.Equal(1, dupFail.Failed);
        Assert.False(dupFail.FirstFailure);
        Assert.False(dupFail.NewlyFinished);
        Assert.Single((await fake.FindAsync(dedupId, Token))!.FailedJobIds);

        // Retried job succeeding removes jobId from FailedJobIds and decrements FailedJobs.
        var retrySuccess = await store.RecordSuccessAsync(dedupId, failedJobId, Token);
        Assert.NotNull(retrySuccess);
        Assert.Equal(1, retrySuccess.Pending);
        Assert.Equal(0, retrySuccess.Failed);
        Assert.False(retrySuccess.NewlyCompleted);
        Assert.Empty((await fake.FindAsync(dedupId, Token))!.FailedJobIds);

        var finalSuccess = await store.RecordSuccessAsync(dedupId, Guid.NewGuid(), Token);
        Assert.NotNull(finalSuccess);
        Assert.Equal(0, finalSuccess.Pending);
        Assert.True(finalSuccess.NewlyCompleted);
        Assert.True(finalSuccess.NewlyFinished);
        Assert.Null(await fake.AddJobsAsync(dedupId, 1, Token));

        // Extra success clamps PendingJobs at 0 and does not fire NewlyCompleted or NewlyFinished again.
        var extraSuccess = await store.RecordSuccessAsync(dedupId, Guid.NewGuid(), Token);
        Assert.NotNull(extraSuccess);
        Assert.Equal(0, extraSuccess.Pending);
        Assert.False(extraSuccess.NewlyCompleted);
        Assert.False(extraSuccess.NewlyFinished);
        Assert.Equal(1, await fake.PruneAsync(Now.AddSeconds(1), Token));
    }

    [Fact]
    public async Task AssertPushedDelayedUsesPushTimeNotAfterCommitDispatchTime()
    {
        var clock = new Clock();
        clock.Freeze(Now);
        var services = JobProviderTests.Services("sync");
        services.AddSingleton<TimeProvider>(clock);
        var fake = QueueFake.Register(services);
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        using var deferredScope = provider.CreateScope();
        var deferredQueue = deferredScope.ServiceProvider.GetRequiredService<QueueManager>();

        var tx = new DeferredTransaction();
        using (AmbientTransaction.Enter(tx))
        {
            await deferredQueue.DispatchAsync(new RecordJob { Name = "immediate" }, new DispatchOptions { AfterCommit = true }, Token);
            await deferredQueue.DispatchAsync(new RecordJob { Name = "delayed" }, new DispatchOptions { AfterCommit = true, Delay = TimeSpan.FromSeconds(30) }, Token);
        }

        clock.Advance(TimeSpan.FromMinutes(5));
        await tx.CommitAsync(Token);

        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedDelayed<RecordJob>(job => job.Name == "immediate"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedDelayed<RecordJob>(TimeSpan.FromSeconds(1), job => job.Name == "immediate"));
        fake.AssertPushedDelayed<RecordJob>(job => job.Name == "delayed");
        fake.AssertPushedDelayed<RecordJob>(TimeSpan.FromSeconds(30), job => job.Name == "delayed");
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedDelayed<RecordJob>(TimeSpan.FromSeconds(31), job => job.Name == "delayed"));
    }

    [Fact]
    public async Task SelectiveFakingWithOnlyAndExceptForwardsNonFakedJobs()
    {
        var services = JobProviderTests.Services("sync");
        var journal = new Journal();
        services.AddSingleton(journal);
        var customDriver = new RecordingDriver();
        services.AddSingleton(new QueueConnection("custom", customDriver));

        var fake = QueueFake.Register(services).Except(typeof(RecordJob));
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();

        await queue.DispatchAsync(new ControlJob(), Token);
        await queue.DispatchAsync(new RecordJob { Name = "ran-sync" }, Token);
        await queue.DispatchAsync(new RecordJob { Name = "forwarded-custom" }, new DispatchOptions { Connection = "custom" }, Token);

        fake.AssertPushed<ControlJob>();
        fake.AssertNotPushed<RecordJob>();
        Assert.Contains("ran-sync:1", journal.Entries);
        Assert.Single(customDriver.Pushed);

        // Only() on standalone QueueFake forwards non-matching jobs to inner driver.
        var registry = JobDiscovery.Discover(typeof(QueueFakeTests).Assembly, typeof(Harness).Assembly);
        var inner = new RecordingDriver();
        var onlyFake = new QueueFake(registry, inner).Only(typeof(ControlJob));
        var standaloneQueue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", onlyFake)],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(TimeProvider.System),
        });
        await standaloneQueue.DispatchAsync(new ControlJob(), Token);
        await standaloneQueue.DispatchAsync(new RecordJob { Name = "to-inner" }, Token);
        onlyFake.AssertPushed<ControlJob>();
        onlyFake.AssertNotPushed<RecordJob>();
        Assert.Single(inner.Pushed);

        var isolatedFake = new QueueFake(registry).Only(typeof(ControlJob));
        var isolatedQueue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", isolatedFake)],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(TimeProvider.System),
        });
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            isolatedQueue.DispatchAsync(new RecordJob { Name = "forward" }, Token));
        Assert.Contains("driver", error.Message, StringComparison.Ordinal);
        isolatedFake.AssertNothingPushed();

        Assert.Throws<ArgumentException>(() => isolatedFake.Only());
        Assert.Throws<ArgumentNullException>(() => isolatedFake.Only(null!));
        Assert.Throws<ArgumentException>(() => isolatedFake.Only([null!]));
        Assert.Throws<ArgumentException>(() => isolatedFake.Except([null!]));
    }

    [Fact]
    public async Task AssertPushedWithChainSupportsPayloadAndTypedPredicates()
    {
        var services = JobProviderTests.Services("sync");
        var fake = QueueFake.Register(services);
        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var scope = root.CreateScope();
        var queue = scope.ServiceProvider.GetRequiredService<QueueManager>();

        await queue.ChainAsync(
            [new RecordJob { Name = "step-1" }, new ControlJob(), new FlakyJob { Name = "step-3" }],
            new DispatchOptions { Queue = "pipeline" },
            null,
            Token);

        fake.AssertPushedWithChain<RecordJob>(
            first => first.Name == "step-1",
            payload => payload.Queue == "pipeline",
            fake.MatchesJob<FlakyJob>(job => job.Name == "step-3"));
        fake.AssertPushedWithChain<RecordJob>(
            first => first.Name == "step-1",
            fake.MatchesJob<ControlJob>(),
            fake.MatchesJob<FlakyJob>());

        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedWithChain<RecordJob>(
            first => first.Name == "step-1",
            fake.MatchesJob<ControlJob>(),
            fake.MatchesJob<FlakyJob>(job => job.Name == "wrong")));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPushedWithChain<RecordJob>(
            first => first.Name == "step-1",
            fake.MatchesJob<ControlJob>()));
        Assert.Throws<ArgumentNullException>(() => fake.AssertPushedWithChain<RecordJob>((Func<RecordJob, bool>)null!, _ => true));
        Assert.Throws<ArgumentException>(() => fake.AssertPushedWithChain<RecordJob>(_ => true));
        Assert.Throws<ArgumentException>(() => fake.AssertPushedWithChain<RecordJob>(_ => true, [null!]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SelectiveFakeJoinsOnlyMatchingTransactionsAndDefersRecordedJobs(bool commit)
    {
        var services = JobProviderTests.Services();
        var transaction = new DeferredTransaction();
        var driver = new TransactionalDriver(transaction);
        services.AddSingleton(new QueueConnection("work", driver) { Queue = "priority" });
        var fake = QueueFake.Register(services).Except(typeof(RecordJob), typeof(UniqueJob));
        await using var root = services.BuildServiceProvider();
        var queue = root.GetRequiredService<QueueManager>();
        var options = new DispatchOptions { Connection = "work", Delay = TimeSpan.FromSeconds(7) };
        var existing = await queue.BatchAsync(new BatchDispatch("existing", [new ControlJob()]), options, Token);
        await queue.ClearAsync("priority", "work", Token);
        var unique = new UniqueJob { Key = "one" };
        using (AmbientTransaction.Enter(transaction))
        {
            await queue.DispatchAsync(new RecordJob { Name = "inside" }, options, Token);
            Assert.Same(transaction, Assert.Single(driver.Transactions));
            Assert.True(await queue.DispatchAsync(unique, options, Token));
            Assert.False(await queue.DispatchAsync(unique, options, Token));
            await queue.DispatchAsync(new ControlJob(), options, Token);
            await queue.DispatchAsync(new RecordJob { Name = "later" }, options with { AfterCommit = true }, Token);
            await queue.AddToBatchAsync(existing, [new ControlJob()], options, Token);
            await queue.AddToBatchAsync(existing, [new RecordJob { Name = "added" }], options, Token);
            await queue.BatchAsync(new BatchDispatch("mixed", [new ControlJob(), new RecordJob { Name = "batch" }, unique]), options, Token);
            Assert.Equal(4, driver.Transactions.Count);
            Assert.All(driver.Transactions, current => Assert.Same(transaction, current));
            fake.AssertNothingPushed();
        }
        if (commit)
            await transaction.CommitAsync(Token);
        else
            await transaction.RollbackAsync(Token);
        fake.AssertPushedCount(commit ? 3 : 0);
        fake.AssertBatchCount(commit ? 2 : 1);
        if (commit)
            Assert.Equal(2, fake.Batches.Single(batch => batch.Name == "mixed").PendingJobs);
        Assert.Equal(commit ? 3 : 1, (await fake.FindAsync(existing, Token))!.TotalJobs);
        Assert.Equal(commit ? 5 : 4, driver.Transactions.Count);
        Assert.Equal(!commit, await queue.DispatchAsync(unique, options, Token));
        Assert.Null(driver.Transactions[^1]);
        var other = new DeferredTransaction();
        using (AmbientTransaction.Enter(other))
            await queue.DispatchAsync(new RecordJob { Name = "different source" }, options, Token);
        Assert.Equal(5, driver.Transactions.Count);
        await other.CommitAsync(Token);
        Assert.Equal(6, driver.Transactions.Count);
        Assert.Null(driver.Transactions[^1]);
    }

    private sealed class TransactionalDriver(ITransactionContext owner) : NullQueueDriver, IQueueDriver
    {
        internal List<ITransactionContext?> Transactions { get; } = [];

        bool IQueueDriver.JoinsTransactions => true;

        bool IQueueDriver.JoinsTransaction(ITransactionContext transaction) => ReferenceEquals(owner, transaction);

        public override Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
        {
            Assert.Equal("priority", payload.Queue);
            Assert.Equal(TimeSpan.FromSeconds(7), delay);
            Transactions.Add(AmbientTransaction.Current);
            return Task.CompletedTask;
        }
    }

    private sealed class DeferredTransaction : ITransactionContext
    {
        private readonly List<Func<CancellationToken, Task>> callbacks = [];
        public object? Resource => this;
        public void AfterCommit(Func<CancellationToken, Task> callback) => callbacks.Add(callback);
        private readonly List<Func<CancellationToken, Task>> rollbacks = [];
        public void AfterRollback(Func<CancellationToken, Task> callback) => rollbacks.Add(callback);

        public async Task RollbackAsync(CancellationToken token)
        {
            foreach (var callback in rollbacks)
                await callback(token).ConfigureAwait(false);
        }

        public async Task CommitAsync(CancellationToken token)
        {
            foreach (var callback in callbacks)
                await callback(token).ConfigureAwait(false);
        }
    }

    private static ServiceProvider BuildFrozenFake(string connection)
    {
        var services = JobProviderTests.Services(connection);
        services.AddSingleton<StackExchange.Redis.ConnectionMultiplexer>(_ => throw new IOException("Unexpected Redis connection."));
        var clock = new Clock();
        clock.Freeze(Now);
        services.AddSingleton<TimeProvider>(clock);
        QueueFake.Register(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class RecordingDriver : NullQueueDriver
    {
        public List<JobPayload> Pushed { get; } = [];

        public override Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
        {
            Pushed.Add(payload);
            return Task.CompletedTask;
        }
    }
}
