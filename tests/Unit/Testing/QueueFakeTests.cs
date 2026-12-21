using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Notifications;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class QueueFakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task QueueFakeRegisterReplacesConnectionsPreservesOptionsAndSupportsAssertions()
    {
        var services = JobProviderTests.Services("redis");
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
        var services = JobProviderTests.Services("sync");
        var clock = new Clock();
        clock.Freeze(Now);
        services.AddSingleton<TimeProvider>(clock);
        var fake = QueueFake.Register(services);

        await using var root = services.BuildServiceProvider(validateScopes: true);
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
        services.AddSingleton(_ => JobDiscovery.Discover(typeof(QueueFakeTests).Assembly));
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

        var firstFail = await store.RecordFailureAsync(batchId, Guid.NewGuid(), cancel: false, Token);
        Assert.NotNull(firstFail);
        Assert.True(firstFail.FirstFailure);
        Assert.False(firstFail.NewlyFinished);

        var secondFail = await store.RecordFailureAsync(batchId, Guid.NewGuid(), cancel: true, Token);
        Assert.NotNull(secondFail);
        Assert.True(secondFail.NewlyFinished);
        Assert.Equal(0, await fake.PruneAsync(Now, Token));
        Assert.Equal(3, await fake.PruneAsync(Now.AddSeconds(1), Token));
        Assert.Null(await fake.FindAsync(batchId, Token));
        Assert.NotNull(await fake.FindAsync(unfinishedBatchId, Token));
    }

    [Fact]
    public async Task StandaloneQueueFakeSupportsSizeClearAndConcurrency()
    {
        var registry = JobDiscovery.Discover(typeof(QueueFakeTests).Assembly);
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
        minimal.AddSingleton(registry);
        var minimalFake = QueueFake.Register(minimal, registry);
        await using var minimalRoot = minimal.BuildServiceProvider(validateScopes: true);
        using var minimalScope = minimalRoot.CreateScope();
        await minimalScope.ServiceProvider.GetRequiredService<QueueManager>().DispatchAsync(new RecordJob { Name = "min" }, Token);
        minimalFake.AssertPushed<RecordJob>(job => job.Name == "min");
    }
}
