using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed partial class QueueCoreHardeningTests
{
    [Fact]
    public async Task FailedBatchReportsCatchFinallyAndHookWithoutLosingTheStoredFailure()
    {
        var clock = FrozenClock();
        var errors = new List<string>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(error => errors.Add(error.Message)).Stop();
        using var services = new ServiceCollection().AddSingleton(new Journal())
            .AddSingleton<Framework.Foundation.Contracts.IApplicationExceptionHandler>(new ExceptionHandler(config)).BuildServiceProvider();
        var failed = new InMemoryFailedStore();
        var driver = new FakeQueueDriver
        {
            OnPush = payload => payload.Data.Contains("catch", StringComparison.Ordinal) ? throw new IOException("catch broke")
                : payload.Data.Contains("finally", StringComparison.Ordinal) ? throw new IOException("finally broke") : Task.CompletedTask,
        };
        var queue = CreateManager(clock, driver, failed: failed, batches: new InMemoryBatchStore(clock), services: services);
        await queue.BatchAsync(new BatchDispatch("broken", [new ControlJob { FailItself = true, FailureKey = "key" }])
        {
            Catch = new RecordJob { Name = "catch" },
            Finally = new RecordJob { Name = "finally" },
        }, new DispatchOptions(), Token);
        Assert.Equal(JobOutcome.Failed, await new Worker(queue, new WorkerOptions()).RunNextAsync(Token));
        Assert.Equal(["gave up", "catch broke", "finally broke", "hook failed"], errors);
        Assert.Single(await failed.ListAsync(null, Token));
    }

    [Theory]
    [InlineData(0, 0, true, nameof(NotSupportedException))]
    [InlineData(3, 0, false, nameof(NotSupportedException))]
    [InlineData(1, 1, false, "attempted too many times")]
    public async Task UndeserializableJobFailsImmediatelyAndRunsFailureFollowUp(int tries, int priorAttempts, bool deadline, string reason)
    {
        _ = new UnreadableJob();
        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new MemoryAtomicStore(clock);
        var failedStore = new InMemoryFailedStore();
        var batchStore = new InMemoryBatchStore(clock);
        var driver = new FakeQueueDriver();
        var queue = CreateManager(
            clock, driver, atomics, failedStore, batchStore, journal, jobTypes: [typeof(UnreadableJob), typeof(RecordJob)]);
        var batchId = Guid.NewGuid();
        await ((IBatchStore)batchStore).CreateAsync(batchId, "unreadable", 1, new BatchOptions(), Token);
        var unique = new JobLock("unique:unreadable", "owner", TimeSpan.FromHours(1));
        Assert.True(await atomics.LockAsync(unique.Key, unique.Owner, unique.Ttl, Token));
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = JobRegistry.NameOf(typeof(UnreadableJob)),
            Data = """{"Shape":{"Sides":3}}""",
            Attempts = priorAttempts,
            RetryUntil = deadline ? BaseTime.AddHours(1) : null,
            Unique = unique,
            BatchId = batchId,
            ChainCatch = new JobPayload
            {
                Id = Guid.NewGuid(),
                Job = JobRegistry.NameOf(typeof(RecordJob)),
                Data = """{"Name":"catch"}""",
                CreatedAt = BaseTime,
            },
            CreatedAt = BaseTime,
        };
        await driver.PushAsync(payload, TimeSpan.Zero, Token);
        var worker = new Worker(queue, new WorkerOptions { Tries = tries });

        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var failed = Assert.Single(await failedStore.ListAsync(null, Token));
        Assert.Equal(payload.Id, failed.Id);
        Assert.Contains(reason, failed.Exception, StringComparison.Ordinal);
        Assert.True(await atomics.LockAsync(unique.Key, "other", unique.Ttl, Token));
        var batch = await batchStore.FindAsync(batchId, Token);
        Assert.Equal(1, batch!.FailedJobs);
        Assert.NotNull(batch.CancelledAt);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(["catch:1"], journal.Entries);
    }

    [Fact]
    public async Task ChainSuccessorPushFailureAfterDeleteRoutesSuccessorToFailedJobs()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var failedStore = new InMemoryFailedStore();
        var driver = new FakeQueueDriver
        {
            OnPush = payload => payload.Data.Contains("\"second\"", StringComparison.Ordinal)
                ? throw new InvalidOperationException("push refused")
                : Task.CompletedTask,
        };
        var queue = CreateManager(clock, driver, failed: failedStore, journal: journal);
        await queue.ChainAsync(
            [new RecordJob { Name = "first" }, new RecordJob { Name = "second" }],
            new DispatchOptions(),
            new RecordJob { Name = "catch" },
            Token);
        var worker = new Worker(queue, new WorkerOptions());

        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var failed = Assert.Single(await failedStore.ListAsync(null, Token));
        Assert.Contains("\"second\"", failed.Payload.Data, StringComparison.Ordinal);
        Assert.Contains("push refused", failed.Exception, StringComparison.Ordinal);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(["first:1", "catch:1"], journal.Entries);
    }

    [Fact]
    public async Task UnlockFailureAfterDeleteStillPushesChainSuccessor()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new DelegatingAtomicStore(new MemoryAtomicStore(clock))
        {
            OnUnlock = _ => throw new InvalidOperationException("unlock down"),
        };
        var queue = CreateManager(clock, atomics: atomics, journal: journal);
        await queue.ChainAsync([new UniqueJob { Key = "u" }, new RecordJob { Name = "second" }], new DispatchOptions(), null, Token);
        var worker = new Worker(queue, new WorkerOptions());

        Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded], await Harness.StepsAsync(worker, 2));
        Assert.Equal(["unique:u", "second:1"], journal.Entries);
    }

    [Fact]
    public async Task BatchRecordFailureAfterDeleteKeepsSuccessfulOutcome()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var batchStore = new InMemoryBatchStore(clock);
        var observer = new RecordingObserver();
        var queue = CreateManager(clock, batches: batchStore, journal: journal, observers: [observer]);
        var batchId = await queue.BatchAsync(new BatchDispatch("down", [new RecordJob { Name = "only" }]), new DispatchOptions(), Token);
        batchStore.RecordSuccessError = new InvalidOperationException("batch down");
        var worker = new Worker(queue, new WorkerOptions());

        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));

        Assert.Equal(["only:1"], journal.Entries);
        Assert.Single(observer.Processed);
        Assert.Equal(1, (await batchStore.FindAsync(batchId, Token))!.PendingJobs);
    }

    [Fact]
    public async Task LostOwnershipKeepsFailedRowWrittenByReclaimingWorker()
    {
        var clock = FrozenClock();
        var failedStore = new InMemoryFailedStore();
        var driver = new FakeQueueDriver
        {
            OnDeleteOwned = async reserved =>
            {
                var rival = reserved.Payload with { Attempts = reserved.Payload.Attempts + 1 };
                await failedStore.LogAsync(new FailedJob(rival.Id, "main", rival.Queue, rival, "rival", BaseTime), Token).ConfigureAwait(false);
                return false;
            },
        };
        var queue = CreateManager(clock, driver, failed: failedStore, jobTypes: [typeof(UniqueFailingJob)]);
        await queue.DispatchAsync(new UniqueFailingJob { Key = "reclaimed" }, Token);
        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });

        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var kept = Assert.Single(await failedStore.ListAsync(null, Token));
        Assert.Equal("rival", kept.Exception);
    }

    [Fact]
    public async Task StaleWorkerDoesNotOverwriteOrDeleteExistingRivalFailedRow()
    {
        var clock = FrozenClock();
        var failedStore = new InMemoryFailedStore();
        var driver = new FakeQueueDriver { OnDeleteOwned = _ => Task.FromResult(false) };
        var queue = CreateManager(clock, driver, failed: failedStore, jobTypes: [typeof(UniqueFailingJob)]);
        var id = Guid.NewGuid();
        var jobName = JobRegistry.NameOf(typeof(UniqueFailingJob));
        var stalePayload = new JobPayload { Id = id, Job = jobName, Data = "{\"Key\":\"already-failed\"}", Attempts = 1, CreatedAt = BaseTime };
        await driver.PushAsync(stalePayload, TimeSpan.Zero, Token);
        var rivalPayload = stalePayload with { Attempts = 2 };
        await failedStore.LogAsync(new FailedJob(id, "main", "default", rivalPayload, "existing-rival", BaseTime), Token);

        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var kept = Assert.Single(await failedStore.ListAsync(id, Token));
        Assert.Equal("existing-rival", kept.Exception);
    }

    [Fact]
    public async Task ForgetLoggedDeletesOnlyTheExactEntry()
    {
        IFailedJobStore store = new InMemoryFailedStore();
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "example", Data = "{}", CreatedAt = BaseTime };
        var logged = new FailedJob(payload.Id, "main", "default", payload, "boom", BaseTime);

        Assert.False(await store.ForgetLoggedAsync(logged, Token));
        await store.LogAsync(logged, Token);
        Assert.False(await store.ForgetLoggedAsync(logged with { Exception = "other" }, Token));
        Assert.False(await store.ForgetLoggedAsync(logged with { FailedAt = BaseTime.AddSeconds(1) }, Token));
        Assert.False(await store.ForgetLoggedAsync(logged with { Payload = payload with { Attempts = 2 } }, Token));
        Assert.False(await store.ForgetLoggedAsync(logged with { Connection = "other" }, Token));
        Assert.False(await store.ForgetLoggedAsync(logged with { Queue = "other" }, Token));
        Assert.True(await store.ForgetLoggedAsync(logged, Token));
        Assert.Empty(await store.ListAsync(null, Token));
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.ForgetLoggedAsync(null!, Token));
    }

    private interface IShape
    {
        int Sides { get; }
    }

    private sealed class UnreadableJob : Job
    {
        public IShape? Shape { get; init; }

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
