using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Events;
using Larasharp.Framework.Events.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Attributes;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Events;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Larasharp.Tests.Unit.Events;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed partial class QueueCoreHardeningTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static Clock FrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(BaseTime);
        return clock;
    }

    private static QueueManager CreateManager(
        Clock clock,
        IQueueDriver? mainDriver = null,
        IAtomicStore? atomics = null,
        IFailedJobStore? failed = null,
        IBatchStore? batches = null,
        Journal? journal = null,
        IQueueObserver[]? observers = null,
        string defaultConnection = "main",
        QueueConnection[]? extraConnections = null,
        Func<Func<QueueManager, Task>, Task>? runInScope = null,
        IServiceProvider? services = null,
        params Type[] jobTypes)
    {
        var registry = new JobRegistry().Add(jobTypes.Length > 0
            ? jobTypes
            : [typeof(RecordJob), typeof(UniqueJob), typeof(FlakyJob), typeof(ControlJob), typeof(StepOneJob)]);
        var connections = new List<QueueConnection>
        {
            new("main", mainDriver ?? new FakeQueueDriver()),
            new("sync", new SyncQueueDriver()),
        };
        if (extraConnections is not null)
            connections.AddRange(extraConnections);
        return new QueueManager(new QueueSetup
        {
            Connections = connections,
            Default = defaultConnection,
            Registry = registry,
            Time = clock,
            Atomics = atomics ?? new MemoryAtomicStore(clock),
            Failed = failed ?? new InMemoryFailedStore(),
            Batches = batches,
            Observers = observers ?? [],
            RunInScope = runInScope,
            Services = services ?? new ServiceCollection().AddSingleton(journal ?? new Journal()).BuildServiceProvider(),
        });
    }

    [Fact]
    public async Task DefaultInterfaceMethodsWorkForDriversBatchesAndAtomics()
    {
        IQueueDriver driver = new MinimalDriver();
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "test", Data = "{}" };
        Assert.True(await driver.DeleteOwnedAsync(new ReservedJob(payload, "{}", 1, BaseTime), Token));

        IBatchStore batchStore = new MinimalBatchStore();
        Assert.Null(await batchStore.AddAsync(Guid.NewGuid(), 2, Token));

        IAtomicStore atomicStore = new MinimalAtomicStore();
        Assert.Equal(0, await atomicStore.PruneAsync(BaseTime, Token));
        Assert.Null(await atomicStore.ReadCountAsync("missing", Token));
        IAtomicStore valuedAtomicStore = new MinimalAtomicStore(3);
        Assert.Equal(new AtomicCount(3, DateTimeOffset.MinValue), await valuedAtomicStore.ReadCountAsync("present", Token));
    }

    [Fact]
    public async Task TimeoutKeepsCancellationTokenAndDiScopeAliveAndUsesFreshFailedInstance()
    {
        var clock = FrozenClock();
        var state = new TimeoutProbeState();
        var driver = new FakeQueueDriver();
        var services = EventDeferralTests.CreateEventServices("QUEUE_CONNECTION=main");
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(new JobRegistry().Add(typeof(TimeoutProbeJob)));
        services.AddSingleton(new QueueConnection("main", driver) { RetryAfter = TimeSpan.FromSeconds(30) });
        services.AddSingleton(state);
        services.AddScoped(_ => new TrackedScopedResource());

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using var dispatchScope = root.CreateScope();
        var queue = dispatchScope.ServiceProvider.GetRequiredService<QueueManager>();
        await queue.DispatchAsync(new TimeoutProbeJob(), Token);

        var worker = new Worker(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(1) });
        var running = worker.RunNextAsync(Token);
        await state.Started.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(JobOutcome.TimedOut, await running.WaitAsync(TimeSpan.FromSeconds(60), Token));

        Assert.False(state.Resource!.Disposed);
        Assert.NotNull(state.FailedInstanceId);
        Assert.NotEqual(state.RunningInstanceId, state.FailedInstanceId);

        state.Release.SetResult();
        await state.Completed.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.True(state.TokenUsableAfterTimeout);

        await state.Resource.DisposedSignal.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.True(state.Resource.Disposed);
    }

    [Fact]
    public async Task SettleDeletesBeforeSideEffectsAndSkipsSideEffectsWhenOwnershipLost()
    {
        var clock = FrozenClock();
        var order = new List<string>();
        var owned = true;
        var driver = new FakeQueueDriver
        {
            OnPush = payload => { order.Add($"push:{payload.Job}"); return Task.CompletedTask; },
            OnDeleteOwned = _ => { order.Add("delete"); return Task.FromResult(owned); },
        };
        var atomics = new DelegatingAtomicStore(new MemoryAtomicStore(clock))
        {
            OnUnlock = key => { order.Add($"unlock:{key}"); return Task.CompletedTask; },
        };
        var batchStore = new InMemoryBatchStore(clock);
        var observer = new RecordingObserver();
        var queue = CreateManager(clock, driver, atomics, batches: batchStore, observers: [observer]);

        await queue.ChainAsync([new UniqueJob { Key = "first" }, new RecordJob { Name = "second" }], new DispatchOptions(), null, Token);
        order.Clear();
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal("delete", order[0]);
        Assert.Contains(order, item => item.StartsWith("unlock:", StringComparison.Ordinal));
        Assert.Contains(order, item => item.StartsWith("push:", StringComparison.Ordinal));
        Assert.Single(observer.Processed);

        owned = false;
        observer.Processed.Clear();
        var batchId = await queue.BatchAsync(new BatchDispatch("owned-check", [new UniqueJob { Key = "lost" }]), new DispatchOptions(), Token);
        order.Clear();
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(["delete"], order);
        Assert.Empty(observer.Processed);
        Assert.Equal(1, (await batchStore.FindAsync(batchId, Token))!.PendingJobs);
    }

    [Fact]
    public async Task ChainSuccessorRefusalDoesNotFailCompletedStepOne()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var failedStore = new InMemoryFailedStore();
        var queue = CreateManager(clock, failed: failedStore, journal: journal);

        var unique = new UniqueJob { Key = "busy" };
        await queue.ChainAsync([new StepOneJob { Name = "step1" }, unique], new DispatchOptions(), new RecordJob { Name = "catch" }, Token);
        Assert.True(await queue.DispatchAsync(unique, Token));

        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));
        Assert.DoesNotContain("failed:step1", journal.Entries);
        var failed = Assert.Single(await failedStore.ListAsync(null, Token));
        Assert.Equal(JobRegistry.NameOf(typeof(UniqueJob)), failed.Payload.Job);

        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Contains("catch:1", journal.Entries);

        var syncJournal = new Journal();
        var syncQueue = CreateManager(clock, journal: syncJournal);
        await syncQueue.DispatchAsync(new UniqueJob { Key = "busy-sync" }, Token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => syncQueue.ChainAsync(
            [new StepOneJob { Name = "sync1" }, new UniqueJob { Key = "busy-sync" }],
            new DispatchOptions { Connection = "sync" },
            new RecordJob { Name = "sync-catch" },
            Token));
        Assert.DoesNotContain("failed:sync1", syncJournal.Entries);
        Assert.Contains("sync-catch:1", syncJournal.Entries);
    }

    [Fact]
    public async Task PoisonPillPayloadsWithNonJobOrInvalidStateFailCleanly()
    {
        var clock = FrozenClock();
        var failedStore = new InMemoryFailedStore();
        var driver = new FakeQueueDriver();
        var queue = CreateManager(clock, driver, failed: failedStore, jobTypes: [typeof(NotAJobRecord), typeof(ThrowingCtorJob)]);

        _ = new NotAJobRecord("ok");
        _ = new ThrowingCtorJob { Reject = false };
        var payloads = new[]
        {
            new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(NotAJobRecord)), Data = """{"Value":"oops"}""", CreatedAt = BaseTime },
            new JobPayload { Id = Guid.NewGuid(), Job = JobRegistry.NameOf(typeof(ThrowingCtorJob)), Data = """{"Reject":true}""", CreatedAt = BaseTime },
            new JobPayload { Id = Guid.NewGuid(), Job = "Missing.Type", Data = "{}", CreatedAt = BaseTime },
        };
        foreach (var item in payloads)
            await driver.PushAsync(item, BaseTime, Token);

        var worker = new Worker(queue, new WorkerOptions { Tries = 5 });
        foreach (var _ in payloads)
            Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));
        Assert.Equal(3, (await failedStore.ListAsync(null, Token)).Count);
    }

    [Fact]
    public async Task NullQueueDriverSkipsUniqueLocksUnlocksOverlapAndSkipsBatchRows()
    {
        var clock = FrozenClock();
        var atomics = new MemoryAtomicStore(clock);
        var batchStore = new InMemoryBatchStore(clock);
        var queue = CreateManager(
            clock,
            atomics: atomics,
            batches: batchStore,
            defaultConnection: "null",
            extraConnections: [new QueueConnection("null", new NullQueueDriver()), new QueueConnection("sub", new SubclassNullDriver())]);

        var payload = queue.Package(new UniqueJob { Key = "u-null" }, queue.Connection("null"), null) with
        {
            Overlap = new JobLock("overlap:null-test", "owner-1", TimeSpan.FromMinutes(5)),
        };
        Assert.True(await atomics.LockAsync(payload.Overlap.Key, payload.Overlap.Owner, payload.Overlap.Ttl, Token));
        Assert.True(await queue.SendAsync(payload, queue.Connection("null"), new DispatchOptions(), Token));
        Assert.True(await atomics.LockAsync(payload.Unique!.Key, "other", TimeSpan.FromMinutes(5), Token));
        Assert.True(await atomics.LockAsync(payload.Overlap.Key, "other", TimeSpan.FromMinutes(5), Token));

        Assert.True(await queue.DispatchAsync(new UniqueJob { Key = "u-sub" }, new DispatchOptions { Connection = "sub" }, Token));
        Assert.False(await queue.DispatchAsync(new UniqueJob { Key = "u-sub" }, new DispatchOptions { Connection = "sub" }, Token));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            queue.BatchAsync(new BatchDispatch("empty", []), new DispatchOptions { Connection = "null" }, Token));
        var nullBatchId = await queue.BatchAsync(
            new BatchDispatch("discarded", [new RecordJob { Name = "a" }]),
            new DispatchOptions { Connection = "null" },
            Token);
        Assert.NotEqual(Guid.Empty, nullBatchId);
        Assert.Null(await batchStore.FindAsync(nullBatchId, Token));
    }

    [Fact]
    public async Task SyncBatchRunsAllJobsFiresFinallyAndRespectsAllowFailures()
    {
        var clock = FrozenClock();
        var batchStore = new InMemoryBatchStore(clock);

        var allowJournal = new Journal();
        var allowQueue = CreateManager(clock, batches: batchStore, journal: allowJournal, defaultConnection: "sync");
        var allowedId = await allowQueue.BatchAsync(new BatchDispatch("allow", [
            new FlakyJob { Name = "bad", MaxTries = 1, SucceedOnAttempt = 99 },
            new RecordJob { Name = "good" },
        ])
        {
            AllowFailures = true,
            Catch = new RecordJob { Name = "catch-allow" },
            Finally = new RecordJob { Name = "finally-allow" },
        }, new DispatchOptions(), Token);
        Assert.NotEqual(Guid.Empty, allowedId);
        Assert.Contains("good:1", allowJournal.Entries);
        Assert.Contains("catch-allow:1", allowJournal.Entries);
        Assert.Contains("finally-allow:1", allowJournal.Entries);

        var strictJournal = new Journal();
        var strictBatch = new BatchDispatch("strict", [new FlakyJob { Name = "boom", MaxTries = 1, SucceedOnAttempt = 99 }, new ControlJob()])
        {
            AllowFailures = false,
            Catch = new RecordJob { Name = "catch-strict" },
            Finally = new RecordJob { Name = "finally-strict" },
        };
        var singleError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateManager(clock, batches: batchStore, journal: strictJournal, defaultConnection: "sync")
                .BatchAsync(strictBatch, new DispatchOptions(), Token));
        Assert.Equal("boom broke", singleError.Message);
        Assert.Contains("batch-cancelled", strictJournal.Entries);
        Assert.Contains("catch-strict:1", strictJournal.Entries);
        Assert.Contains("finally-strict:1", strictJournal.Entries);

        var multiJournal = new Journal();
        var multiBatch = new BatchDispatch("multi", [
            new FlakyJob { Name = "b1", MaxTries = 1, SucceedOnAttempt = 99 },
            new FlakyJob { Name = "b2", MaxTries = 1, SucceedOnAttempt = 99 },
        ]) { AllowFailures = false, Finally = new RecordJob { Name = "finally-multi" } };
        var multiError = await Assert.ThrowsAsync<AggregateException>(() =>
            CreateManager(clock, batches: batchStore, journal: multiJournal, defaultConnection: "sync")
                .BatchAsync(multiBatch, new DispatchOptions(), Token));
        Assert.Equal(2, multiError.InnerExceptions.Count);
        Assert.Contains("finally-multi:1", multiJournal.Entries);
    }

    [Fact]
    public async Task FinishFailureSurvivesUnlockErrorAndSyncPreservesOriginalException()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new DelegatingAtomicStore(new MemoryAtomicStore(clock))
        {
            OnUnlock = _ => throw new IOException("unlock outage"),
        };
        var queue = CreateManager(clock, atomics: atomics, batches: new InMemoryBatchStore(clock), journal: journal);

        await queue.ChainAsync(
            [new FlakyJob { Name = "wfail", MaxTries = 1, SucceedOnAttempt = 99 }],
            new DispatchOptions(),
            new RecordJob { Name = "wcatch" },
            Token);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));
        Assert.Contains("failed:wfail:wfail broke", journal.Entries);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Contains("wcatch:1", journal.Entries);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.DispatchAsync(
            new ControlJob { FailItself = true, FailureKey = "boom-hook" },
            new DispatchOptions { Connection = "sync" },
            Token));
        Assert.Equal("gave up", error.Message);
    }

    [Fact]
    public async Task ResolveAtomicsFallsBackLazilyToSecondaryBackendAndMemory()
    {
        var clock = FrozenClock();
        var secondaryStore = new MemoryAtomicStore(clock);
        var createCalls = 0;

        var services = EventDeferralTests.CreateEventServices("QUEUE_CONNECTION=sync");
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton<IQueueBackend>(new SecondaryAtomicBackend("redis", () =>
        {
            createCalls++;
            return secondaryStore;
        }));
        await using var root = services.BuildServiceProvider(validateScopes: true);
        var setup = root.GetRequiredService<QueueSetup>();
        Assert.Equal(0, createCalls);

        Assert.True(await setup.Atomics.LockAsync("k", "o", TimeSpan.FromMinutes(1), Token));
        Assert.Equal(1, createCalls);
        Assert.False(await secondaryStore.LockAsync("k", "other", TimeSpan.FromMinutes(1), Token));
        await setup.Atomics.UnlockAsync("k", "o", Token);
        await setup.Atomics.SetAsync("n", 7, TimeSpan.FromMinutes(1), Token);
        Assert.Equal(7, await setup.Atomics.GetAsync("n", Token));
        Assert.Equal(7, (await setup.Atomics.ReadCountAsync("n", Token))?.Value);
        Assert.Equal(1, (await setup.Atomics.IncrementAsync("c", TimeSpan.FromMinutes(1), Token)).Value);
        await setup.Atomics.ForgetAsync("n", Token);
        Assert.Null(await setup.Atomics.GetAsync("n", Token));
        Assert.Equal(0, await setup.Atomics.PruneAsync(BaseTime, Token));

        var nullServices = EventDeferralTests.CreateEventServices("QUEUE_CONNECTION=sync");
        nullServices.AddSingleton<TimeProvider>(clock);
        nullServices.AddSingleton<IQueueBackend>(new SecondaryAtomicBackend("redis", () => null));
        await using var nullRoot = nullServices.BuildServiceProvider(validateScopes: true);
        var fallbackSetup = nullRoot.GetRequiredService<QueueSetup>();
        await fallbackSetup.Atomics.SetAsync("fb", 42, TimeSpan.FromMinutes(1), Token);
        Assert.Equal(42, await fallbackSetup.Atomics.GetAsync("fb", Token));
    }

    [Fact]
    public async Task ThrottlesExceptionsFailsCleanlyOnSyncWhenCircuitOpenAndHandlesExpiryRace()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new MemoryAtomicStore(clock);
        var queue = CreateManager(clock, atomics: atomics, journal: journal, defaultConnection: "sync", jobTypes: [typeof(ThrottledSyncJob)]);

        var first = await Assert.ThrowsAsync<IOException>(() => queue.DispatchAsync(new ThrottledSyncJob { Key = "sync-open" }, Token));
        Assert.Equal("upstream", first.Message);

        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.DispatchAsync(new ThrottledSyncJob { Key = "sync-open" }, Token));
        Assert.Contains("throttled", second.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cannot release", second.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Single(journal.Entries, entry => entry == "ran:sync-open");

        var raceAtomics = new DelegatingAtomicStore(atomics)
        {
            OnGet = _ => { clock.Advance(TimeSpan.FromMinutes(10)); return Task.CompletedTask; },
        };
        await atomics.SetAsync("throttle:race", 5, TimeSpan.FromMinutes(1), Token);
        var raceQueue = CreateManager(clock, atomics: raceAtomics);
        var ctx = new JobContext(new JobPayload { Id = Guid.NewGuid(), Job = "test", Data = "{}" }, "main", raceQueue.Runtime, Token);
        var proceeded = false;
        await new ThrottlesExceptions("race", 1, TimeSpan.FromMinutes(1))
            .HandleAsync(ctx, () => { proceeded = true; return Task.CompletedTask; });
        Assert.True(proceeded);
        Assert.Null(ctx.ReleaseDelay);
        Assert.Null(await atomics.GetAsync("throttle:race", Token));
    }

    [Fact]
    public async Task ValidatesDelaysWorkerOptionsRestartMonotonicityMaxTimeClampingAndSyncChainDepth()
    {
        var clock = FrozenClock();
        var activeScopes = 0;
        var maxConcurrentScopes = 0;
        var journal = new Journal();
        QueueManager? queue = null;
        queue = CreateManager(clock, batches: new InMemoryBatchStore(clock), journal: journal, runInScope: async action =>
        {
            var current = Interlocked.Increment(ref activeScopes);
            maxConcurrentScopes = Math.Max(maxConcurrentScopes, current);
            try { await action(queue!).ConfigureAwait(false); }
            finally { Interlocked.Decrement(ref activeScopes); }
        });

        var negDelay = new DispatchOptions { Delay = TimeSpan.FromMilliseconds(-1) };
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queue.DispatchAsync(new RecordJob { Name = "a" }, negDelay, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queue.ChainAsync([new RecordJob { Name = "a" }], negDelay, null, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queue.BatchAsync(new BatchDispatch("b", [new RecordJob { Name = "a" }]), negDelay, Token));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => queue.AddToBatchAsync(Guid.NewGuid(), [new RecordJob { Name = "a" }], negDelay, Token));

        var ctx = new JobContext(new JobPayload { Id = Guid.NewGuid(), Job = "x", Data = "{}" }, "main", queue.Runtime, Token);
        Assert.Throws<ArgumentOutOfRangeException>(() => ctx.Release(TimeSpan.FromSeconds(-1)));
        Assert.Throws<ArgumentNullException>(() => ctx.Fail(null!));

        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { Tries = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { MaxJobs = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { MaxTime = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { Sleep = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { Rest = TimeSpan.FromSeconds(-1) }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Worker(queue, new WorkerOptions { Backoff = [TimeSpan.FromSeconds(-1)] }));
        Assert.Throws<ArgumentException>(() => new Worker(queue, new WorkerOptions { Queues = [" "] }));

        await queue.RestartWorkersAsync(Token);
        var worker = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.FromSeconds(5) });
        var running = worker.RunAsync(Token);
        Assert.False(running.IsCompleted);
        await queue.RestartWorkersAsync(Token);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStop.Restart, await running.WaitAsync(TimeSpan.FromSeconds(60), Token));

        var clampedRun = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.FromSeconds(60), MaxTime = TimeSpan.FromSeconds(5) }).RunAsync(Token);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStop.Limit, await clampedRun.WaitAsync(TimeSpan.FromSeconds(60), Token));

        var jobs = Enumerable.Range(0, 150).Select(i => (Job)new RecordJob { Name = $"step-{i}" }).ToArray();
        await queue.ChainAsync(jobs, new DispatchOptions { Connection = "sync" }, null, Token);
        Assert.Equal(150, journal.Entries.Count);
        Assert.Equal(1, maxConcurrentScopes);
    }

    [Fact]
    public async Task StampsFreshCreatedAtOnChainSuccessorsChainCatchAndBatchCallbacks()
    {
        var clock = FrozenClock();
        var driver = new FakeQueueDriver();
        var queue = CreateManager(clock, driver, batches: new InMemoryBatchStore(clock));
        var worker = new Worker(queue, new WorkerOptions());

        await queue.ChainAsync([new RecordJob { Name = "first" }, new RecordJob { Name = "second" }], new DispatchOptions(), null, Token);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(BaseTime.AddMinutes(10), (await driver.PopAsync(["default"], TimeSpan.FromSeconds(90), Token))!.Payload.CreatedAt);

        await queue.ChainAsync([new FlakyJob { Name = "fail", MaxTries = 1, SucceedOnAttempt = 99 }], new DispatchOptions(), new RecordJob { Name = "catch" }, Token);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));
        Assert.Equal(BaseTime.AddMinutes(15), (await driver.PopAsync(["default"], TimeSpan.FromSeconds(90), Token))!.Payload.CreatedAt);

        await queue.BatchAsync(new BatchDispatch("cb-time", [new RecordJob { Name = "b1" }]) { Then = new RecordJob { Name = "then" } }, new DispatchOptions(), Token);
        clock.Advance(TimeSpan.FromMinutes(7));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(BaseTime.AddMinutes(22), (await driver.PopAsync(["default"], TimeSpan.FromSeconds(90), Token))!.Payload.CreatedAt);
    }

    [Fact]
    public async Task JobAttributesRoutingForwardingAndClearWorkWithPrecedence()
    {
        Assert.Throws<ArgumentException>(() => new ConnectionAttribute(" "));
        Assert.Throws<ArgumentException>(() => new QueueAttribute(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TriesAttribute(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new MaxExceptionsAttribute(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TimeoutAttribute(0));
        Assert.Throws<ArgumentNullException>(() => new BackoffAttribute(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BackoffAttribute(1, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new UniqueForAttribute(0));

        var clock = FrozenClock();
        var secondaryDriver = new FakeQueueDriver();
        var routedDriver = new FakeQueueDriver();
        var queue = CreateManager(
            clock,
            extraConnections: [new QueueConnection("secondary", secondaryDriver), new QueueConnection("routed", routedDriver)],
            jobTypes: [typeof(AttributedJob), typeof(PropertyOverrideJob), typeof(RecordJob)]);

        Assert.Throws<ArgumentNullException>(() => queue.Route(null!));
        Assert.Throws<ArgumentException>(() => queue.Route(typeof(string), "main"));
        Assert.Throws<ArgumentException>(() => queue.Route<RecordJob>(connection: " "));
        Assert.Throws<ArgumentException>(() => queue.Route<RecordJob>(queue: " "));
        Assert.Throws<ArgumentException>(() => queue.Forward(" ", "b"));
        Assert.Throws<ArgumentException>(() => queue.Forward("a", " "));
        Assert.Throws<ArgumentException>(() => queue.Forward("a", "b", " "));
        Assert.Throws<ArgumentException>(() => queue.Forward("same", "same"));

        queue.Route<AttributedJob>("routed", "route-q");
        await queue.DispatchAsync(new AttributedJob { Key = "k1" }, Token);
        var attrReserved = await secondaryDriver.PopAsync(["attr-q"], TimeSpan.FromSeconds(90), Token);
        Assert.Equal("attr-q", attrReserved!.Payload.Queue);
        Assert.Equal(4, attrReserved.Payload.MaxTries);
        Assert.Equal(2, attrReserved.Payload.MaxExceptions);
        Assert.Equal(15, attrReserved.Payload.Timeout);
        Assert.Equal([5, 10], attrReserved.Payload.Backoff);
        Assert.True(attrReserved.Payload.FailOnTimeout);
        Assert.Equal(TimeSpan.FromSeconds(45), attrReserved.Payload.Unique!.Ttl);

        await queue.DispatchAsync(new PropertyOverrideJob { Key = "k2" }, Token);
        var overrideReserved = await secondaryDriver.PopAsync(["attr-q"], TimeSpan.FromSeconds(90), Token);
        Assert.False(overrideReserved!.Payload.FailOnTimeout);
        Assert.Equal(TimeSpan.FromMinutes(2), overrideReserved.Payload.Unique!.Ttl);
        Assert.Equal(9, overrideReserved.Payload.MaxTries);

        await queue.DispatchAsync(new AttributedJob { Key = "k3" }, new DispatchOptions { Connection = "main", Queue = "explicit" }, Token);
        Assert.Equal(1, await queue.SizeAsync("explicit", "main", Token));
        await queue.ClearAsync("explicit", "main", Token);
        Assert.Equal(0, await queue.SizeAsync("explicit", "main", Token));

        queue.Route<RecordJob>("routed", "emails");
        await queue.DispatchAsync(new RecordJob { Name = "r1" }, Token);
        Assert.Equal("emails", (await routedDriver.PopAsync(["emails"], TimeSpan.FromSeconds(90), Token))!.Payload.Queue);

        queue.Forward("emails", "priority").Forward("priority", "urgent", "secondary");
        await queue.DispatchAsync(new RecordJob { Name = "fwd" }, Token);
        Assert.Equal("urgent", (await secondaryDriver.PopAsync(["urgent"], TimeSpan.FromSeconds(90), Token))!.Payload.Queue);

        queue.Forward("same-q", "same-q", "routed");
        await queue.DispatchAsync(new RecordJob { Name = "same" }, new DispatchOptions { Connection = "main", Queue = "same-q" }, Token);
        Assert.Equal(1, await queue.SizeAsync("same-q", "routed", Token));

        queue.Forward("loop-a", "loop-b").Forward("loop-b", "loop-a");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            queue.DispatchAsync(new RecordJob { Name = "cyc" }, new DispatchOptions { Queue = "loop-a" }, Token));
    }

    [Fact]
    public async Task MaxExceptionsFailsImmediatelyWhileIgnoringCleanReleases()
    {
        var clock = FrozenClock();
        var atomics = new MemoryAtomicStore(clock);
        var failedStore = new InMemoryFailedStore();
        var queue = CreateManager(
            clock,
            new FakeQueueDriver { RequeueOnRelease = true },
            atomics,
            failedStore,
            jobTypes: [typeof(MaxExceptionsJob)]);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            queue.DispatchAsync(new MaxExceptionsJob { CustomMaxExceptions = 0 }, Token));

        await queue.DispatchAsync(new MaxExceptionsJob { CustomMaxExceptions = 2, ReleaseFirstN = 2 }, Token);
        var worker = new Worker(queue, new WorkerOptions { Tries = 10 });

        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        var failed = Assert.Single(await failedStore.ListAsync(null, Token));
        Assert.Equal(2, failed.Payload.Exceptions);
        Assert.Null(await atomics.GetAsync($"job:exceptions:{failed.Id}", Token));
    }

    [Fact]
    public async Task UniqueUntilProcessingReleasesLockBeforeHandleRuns()
    {
        var clock = FrozenClock();
        var gate = new TimeoutProbeState();
        var queue = CreateManager(
            clock,
            services: new ServiceCollection().AddSingleton(gate).BuildServiceProvider(),
            jobTypes: [typeof(UniqueUntilProcessingJob)]);

        Assert.True(await queue.DispatchAsync(new UniqueUntilProcessingJob { Key = "u-early" }, Token));
        Assert.False(await queue.DispatchAsync(new UniqueUntilProcessingJob { Key = "u-early" }, Token));

        var running = new Worker(queue, new WorkerOptions()).RunNextAsync(Token);
        await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

        Assert.True(await queue.DispatchAsync(new UniqueUntilProcessingJob { Key = "u-early" }, Token));
        gate.Release.SetResult();
        Assert.Equal(JobOutcome.Succeeded, await running.WaitAsync(TimeSpan.FromSeconds(60), Token));
    }

    [Fact]
    public async Task SkipAndWithoutOverlappingDontReleaseWorkAsExpected()
    {
        Assert.Throws<ArgumentNullException>(() => Skip.When(null!));
        Assert.Throws<ArgumentNullException>(() => Skip.Unless(null!));

        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new MemoryAtomicStore(clock);
        var queue = CreateManager(clock, atomics: atomics, journal: journal, jobTypes: [typeof(SkipJob), typeof(DontReleaseOverlapJob)]);

        var modes = new[] { "when-true", "when-false", "when-pred", "unless-false", "unless-true", "unless-pred" };
        for (var i = 0; i < modes.Length; i++)
            await queue.DispatchAsync(new SkipJob { Name = $"s{i + 1}", Mode = modes[i] }, Token);

        var worker = new Worker(queue, new WorkerOptions());
        for (var i = 0; i < modes.Length; i++)
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(["ran:s2", "ran:s5"], journal.Entries);

        Assert.True(await atomics.LockAsync("overlap:dr", "other-owner", TimeSpan.FromMinutes(5), Token));
        await queue.DispatchAsync(new DontReleaseOverlapJob { Name = "blocked" }, Token);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.DoesNotContain("overlap:blocked", journal.Entries);

        await atomics.UnlockAsync("overlap:dr", "other-owner", Token);
        await queue.DispatchAsync(new DontReleaseOverlapJob { Name = "free" }, Token);
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Contains("overlap:free", journal.Entries);
    }

    [Fact]
    public async Task DynamicBatchAddWorksFromJobContextAndHandlesClosedBatches()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var batchStore = new InMemoryBatchStore(clock);
        var queue = CreateManager(clock, batches: batchStore, journal: journal, jobTypes: [typeof(BatchAdderJob), typeof(RecordJob)]);

        await Assert.ThrowsAsync<ArgumentException>(() => queue.AddToBatchAsync(Guid.NewGuid(), [], Token));
        Assert.Null(await queue.AddToBatchAsync(Guid.NewGuid(), [new RecordJob { Name = "missing" }], Token));

        var standaloneCtx = new JobContext(new JobPayload { Id = Guid.NewGuid(), Job = "x", Data = "{}" }, "main", queue.Runtime, Token);
        Assert.Null(await standaloneCtx.AddToBatchAsync([new RecordJob { Name = "none" }], Token));

        var batchId = await queue.BatchAsync(new BatchDispatch("dynamic", [new BatchAdderJob { AddedName = "child" }])
        {
            Then = new RecordJob { Name = "then" },
            Finally = new RecordJob { Name = "finally" },
        }, new DispatchOptions(), Token);

        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        var mid = await batchStore.FindAsync(batchId, Token);
        Assert.Equal(2, mid!.TotalJobs);
        Assert.Equal(1, mid.PendingJobs);
        Assert.DoesNotContain("then:1", journal.Entries);

        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(["adder", "child:1", "then:1", "finally:1"], journal.Entries);
        Assert.Null(await queue.AddToBatchAsync(batchId, [new RecordJob { Name = "too-late" }], Token));
    }

    [Fact]
    public async Task ObserversAndOpenTelemetryMetricsRecordFullLifecycleAndSurviveObserverFaults()
    {
        var clock = FrozenClock();
        var observer = new RecordingObserver();
        var counters = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        var durations = new ConcurrentBag<double>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == QueueMetrics.MeterName)
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            counters.AddOrUpdate(instrument.Name, measurement, (_, existing) => existing + measurement));
        listener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
        {
            if (instrument.Name == "queue.job.duration")
                durations.Add(measurement);
        });
        listener.Start();

        var queue = CreateManager(
            clock,
            new FakeQueueDriver { RequeueOnRelease = true },
            observers: [new ThrowingObserver(), observer]);

        await queue.DispatchAsync(new RecordJob { Name = "ok" }, Token);
        await queue.DispatchAsync(new FlakyJob { Name = "flaky", MaxTries = 2, SucceedOnAttempt = 99, Delays = [0] }, Token);

        var worker = new Worker(queue, new WorkerOptions { StopWhenEmpty = true, Sleep = TimeSpan.Zero });
        Assert.Equal(WorkerStop.Empty, await worker.RunAsync(Token));

        Assert.Equal(2, observer.Queued.Count);
        Assert.Equal(3, observer.Processing.Count);
        Assert.Single(observer.Processed);
        Assert.Equal(2, observer.Exceptions.Count);
        Assert.Single(observer.Failed);
        Assert.Equal(WorkerStop.Empty, Assert.Single(observer.Stopping).Reason);

        Assert.True(counters.GetValueOrDefault("queue.jobs.queued") >= 2);
        Assert.True(counters.GetValueOrDefault("queue.jobs.processed") >= 1);
        Assert.True(counters.GetValueOrDefault("queue.jobs.released") >= 1);
        Assert.True(counters.GetValueOrDefault("queue.jobs.failed") >= 1);
        Assert.NotEmpty(durations);
    }

    [Fact]
    public async Task RouteAndForwardPersistAcrossDiScopes()
    {
        var clock = FrozenClock();
        var secondaryDriver = new FakeQueueDriver();
        var services = EventDeferralTests.CreateEventServices("QUEUE_CONNECTION=sync");
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(new JobRegistry().Add(typeof(RecordJob)));
        services.AddSingleton(new QueueConnection("secondary", secondaryDriver));

        await using var root = services.BuildServiceProvider(validateScopes: true);
        using (var firstScope = root.CreateScope())
        {
            var firstQueue = firstScope.ServiceProvider.GetRequiredService<QueueManager>();
            firstQueue.Route<RecordJob>("secondary", "billing").Forward("billing", "priority");
        }

        using (var secondScope = root.CreateScope())
        {
            var secondQueue = secondScope.ServiceProvider.GetRequiredService<QueueManager>();
            Assert.True(await secondQueue.DispatchAsync(new RecordJob { Name = "scoped" }, Token));
        }

        var reserved = await secondaryDriver.PopAsync(["priority"], TimeSpan.FromSeconds(30), Token);
        Assert.NotNull(reserved);
        Assert.Equal("priority", reserved.Payload.Queue);
    }

    [Fact]
    public async Task FailAsyncSkipsRecordingUnlockingAndCancellingWhenOwnershipIsLost()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var atomics = new MemoryAtomicStore(clock);
        var failedStore = new InMemoryFailedStore();
        var batchStore = new InMemoryBatchStore(clock);
        var observer = new RecordingObserver();
        var driver = new FakeQueueDriver { OnDeleteOwned = _ => Task.FromResult(false) };
        var queue = CreateManager(
            clock,
            driver,
            atomics,
            failedStore,
            batchStore,
            journal,
            [observer],
            jobTypes: [typeof(UniqueFailingJob)]);

        var batchId = await queue.BatchAsync(
            new BatchDispatch("reclaimed", [new UniqueFailingJob { Key = "u-lost" }]),
            new DispatchOptions(),
            Token);

        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        Assert.Empty(await failedStore.ListAsync(null, Token));
        Assert.Empty(observer.Failed);
        Assert.DoesNotContain("failed:u-lost", journal.Entries);
        var batch = await batchStore.FindAsync(batchId, Token);
        Assert.NotNull(batch);
        Assert.Equal(0, batch.FailedJobs);
        Assert.Null(batch.CancelledAt);
        Assert.False(await atomics.LockAsync($"unique:{JobRegistry.NameOf(typeof(UniqueFailingJob))}:u-lost", "other", TimeSpan.FromMinutes(1), Token));
    }

    [Fact]
    public async Task JobRegistryHandlesConcurrentAddsAndThrottlesExceptionsPreservesConcurrentWindow()
    {
        var registry = new JobRegistry();
        Type[] candidateTypes = [typeof(RecordJob), typeof(UniqueJob), typeof(FlakyJob), typeof(ControlJob), typeof(StepOneJob)];
        await Task.WhenAll(Enumerable.Range(0, 16).Select(index => Task.Run(() =>
        {
            var type = candidateTypes[index % candidateTypes.Length];
            registry.Add(type);
            Assert.Equal(type, registry.Resolve(JobRegistry.NameOf(type)));
            Assert.NotEmpty(registry.Types);
        }, Token)));

        // ThrottlesExceptions reads count+reset atomically without incrementing or forgetting a concurrent window.
        var clock = FrozenClock();
        var atomics = new MemoryAtomicStore(clock);
        var queue = CreateManager(clock, atomics: atomics);
        var middleware = new ThrottlesExceptions("concurrent-window", 2, TimeSpan.FromSeconds(60));
        var payload = new JobPayload { Id = Guid.NewGuid(), Job = "test", Data = "{}", CreatedAt = clock.Now() };

        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Token), () => throw new IOException("e1"));
        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Token), () => throw new IOException("e2"));
        clock.Advance(TimeSpan.FromSeconds(15));

        var throttledCtx = new JobContext(payload, "main", queue.Runtime, Token);
        await middleware.HandleAsync(throttledCtx, () => Task.CompletedTask);
        Assert.Equal(TimeSpan.FromSeconds(45), throttledCtx.ReleaseDelay);
        Assert.Equal(2, (await atomics.ReadCountAsync("throttle:concurrent-window", Token))?.Value);

        // After expiry, a new failure sets count=1 and is never wiped by concurrent checks.
        clock.Advance(TimeSpan.FromSeconds(50));
        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Token), () => throw new IOException("fresh"));
        Assert.Equal(1, (await atomics.ReadCountAsync("throttle:concurrent-window", Token))?.Value);

        // Fallback when custom IAtomicStore only implements GetAsync (ResetAt == DateTimeOffset.MinValue).
        var fallbackQueue = CreateManager(clock, atomics: new MinimalAtomicStore(5));
        var fallbackCtx = new JobContext(payload, "main", fallbackQueue.Runtime, Token);
        await new ThrottlesExceptions("fallback", 2, TimeSpan.FromSeconds(30)) { RetryAfter = TimeSpan.FromSeconds(5) }
            .HandleAsync(fallbackCtx, () => Task.CompletedTask);
        Assert.Equal(TimeSpan.FromSeconds(5), fallbackCtx.ReleaseDelay);
        var fallbackWindowCtx = new JobContext(payload, "main", fallbackQueue.Runtime, Token);
        await new ThrottlesExceptions("fallback", 2, TimeSpan.FromSeconds(30))
            .HandleAsync(fallbackWindowCtx, () => Task.CompletedTask);
        Assert.Equal(TimeSpan.FromSeconds(30), fallbackWindowCtx.ReleaseDelay);
    }

    [Fact]
    public async Task CancelledMultiJobBatchFiresFinallyImmediatelyAndAtMostOnce()
    {
        var clock = FrozenClock();
        var journal = new Journal();
        var batchStore = new InMemoryBatchStore(clock);
        var driver = new FakeQueueDriver();
        var queue = CreateManager(clock, driver, batches: batchStore, journal: journal);

        await queue.BatchAsync(new BatchDispatch("strict-multi", [
            new FlakyJob { Name = "first-fail", MaxTries = 1, SucceedOnAttempt = 99 },
            new RecordJob { Name = "never-runs" },
        ])
        {
            AllowFailures = false,
            Catch = new RecordJob { Name = "batch-catch" },
            Finally = new RecordJob { Name = "batch-finally" },
        }, new DispatchOptions(), Token);

        var worker = new Worker(queue, new WorkerOptions { Tries = 1 });
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token));

        // Both catch and finally are already queued before the second batch job even runs.
        Assert.Equal(3, await queue.SizeAsync("default", "main", Token));
        for (var i = 0; i < 3; i++)
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token));
        Assert.Equal(1, journal.Entries.Count(entry => entry == "batch-catch:1"));
        Assert.Equal(1, journal.Entries.Count(entry => entry == "batch-finally:1"));
    }

    [Fact]
    public void JobDiscoveryDetectsInheritedShouldQueueAttributeOnListeners()
    {
        _ = new DerivedQueuedEvent();
        _ = new InheritedQueuedListener();
        var registry = JobDiscovery.Discover(typeof(InheritedQueuedListener).Assembly);
        Assert.Equal(typeof(DerivedQueuedEvent), registry.Resolve(JobRegistry.NameOf(typeof(DerivedQueuedEvent))));
    }

    private sealed class UniqueFailingJob : Job
    {
        public required string Key { get; init; }
        protected internal override string? UniqueId => Key;
        protected internal override int? Tries => 1;

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("boom");

        public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
        {
            Journals.Of(context).Add($"failed:{Key}");
            return Task.CompletedTask;
        }
    }

    private abstract class BaseQueuedEvent;

    private sealed class DerivedQueuedEvent : BaseQueuedEvent;

    [ShouldQueue]
    private abstract class BaseQueuedListener : IListener<BaseQueuedEvent>
    {
        public Task HandleAsync(BaseQueuedEvent notification, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class InheritedQueuedListener : BaseQueuedListener;

    private sealed class MinimalDriver : IQueueDriver
    {
        public bool JoinsTransactions => false;
        public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken) => Task.FromResult<ReservedJob?>(null);
        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult(0L);
        public Task ClearAsync(string queue, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class MinimalBatchStore : IBatchStore
    {
        public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult<JobBatch?>(null);
        public Task CancelAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);
        Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken) => Task.CompletedTask;
        Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) => Task.FromResult<BatchCounts?>(null);
        Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) => Task.FromResult<BatchCounts?>(null);
    }

    private sealed class MinimalAtomicStore(long? value = null) : IAtomicStore
    {
        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) => Task.FromResult(true);
        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => Task.FromResult(new AtomicCount(1, BaseTime));
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => Task.FromResult(value);
    }

    private sealed class SubclassNullDriver : NullQueueDriver;

    private sealed class SecondaryAtomicBackend(string preferred, Func<IAtomicStore?> factory) : IQueueBackend
    {
        public string PreferredAtomicConnection => preferred;
        public IAtomicStore? CreateAtomics(IServiceProvider services) => factory();
    }

    private sealed class TrackedScopedResource : IAsyncDisposable
    {
        public bool Disposed { get; private set; }
        public TaskCompletionSource DisposedSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            DisposedSignal.TrySetResult();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TimeoutProbeState
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TrackedScopedResource? Resource { get; set; }
        public Guid RunningInstanceId { get; set; }
        public Guid? FailedInstanceId { get; set; }
        public bool TokenUsableAfterTimeout { get; set; }
    }

    private sealed class TimeoutProbeJob : Job
    {
        private readonly Guid instanceId = Guid.NewGuid();
        protected internal override bool FailOnTimeout => true;

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            var state = context.Services!.GetRequiredService<TimeoutProbeState>();
            state.Resource = context.Services!.GetRequiredService<TrackedScopedResource>();
            state.RunningInstanceId = instanceId;
            state.Started.TrySetResult();
            await state.Release.Task.ConfigureAwait(false);
            using var registration = cancellationToken.Register(static () => { });
            state.TokenUsableAfterTimeout = cancellationToken.IsCancellationRequested;
            state.Completed.TrySetResult();
        }

        public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
        {
            context.Services!.GetRequiredService<TimeoutProbeState>().FailedInstanceId = instanceId;
            return Task.CompletedTask;
        }
    }

    private sealed class StepOneJob : Job
    {
        public required string Name { get; init; }
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) { Journals.Of(context).Add($"ok:{Name}"); return Task.CompletedTask; }
        public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken) { Journals.Of(context).Add($"failed:{Name}"); return Task.CompletedTask; }
    }

    private sealed record NotAJobRecord(string Value);

    private sealed class ThrowingCtorJob : Job
    {
        private readonly bool reject;
        public bool Reject { get => reject; init { if (value) throw new ArgumentException("corrupt job payload"); reject = value; } }
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ThrottledSyncJob : Job
    {
        public required string Key { get; init; }
        protected internal override IReadOnlyList<IJobMiddleware> Middleware() => [new ThrottlesExceptions(Key, 1, TimeSpan.FromMinutes(5))];
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) { Journals.Of(context).Add($"ran:{Key}"); throw new IOException("upstream"); }
    }

    [Connection("secondary"), Queue("attr-q"), Tries(4), MaxExceptions(2), Timeout(15), Backoff(5, 10), FailOnTimeout, UniqueFor(45)]
    private class AttributedJob : Job
    {
        public string? Key { get; init; }
        protected internal override string? UniqueId => Key;
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class PropertyOverrideJob : AttributedJob
    {
        protected internal override int? Tries => 9;
        protected internal override bool FailOnTimeout => false;
        protected internal override TimeSpan UniqueFor => TimeSpan.FromMinutes(2);
    }

    private sealed class MaxExceptionsJob : Job
    {
        public int CustomMaxExceptions { get; init; } = 2;
        public int ReleaseFirstN { get; init; }
        protected internal override int? MaxExceptions => CustomMaxExceptions;

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            if (context.Attempts <= ReleaseFirstN)
            {
                context.Release(TimeSpan.Zero);
                return Task.CompletedTask;
            }
            throw new InvalidOperationException($"fail-{context.Attempts}");
        }
    }

    private sealed class UniqueUntilProcessingJob : Job
    {
        public required string Key { get; init; }
        protected internal override string? UniqueId => Key;
        protected internal override bool UniqueUntilProcessing => true;

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            var gate = context.Services!.GetRequiredService<TimeoutProbeState>();
            gate.Started.TrySetResult();
            await gate.Release.Task.ConfigureAwait(false);
        }
    }

    private sealed class SkipJob : Job
    {
        public required string Name { get; init; }
        public required string Mode { get; init; }

        protected internal override IReadOnlyList<IJobMiddleware> Middleware() => Mode switch
        {
            "when-true" => [Skip.When(true)],
            "when-false" => [Skip.When(false)],
            "when-pred" => [Skip.When(ctx => ctx.Attempts == 1)],
            "unless-false" => [Skip.Unless(false)],
            "unless-true" => [Skip.Unless(true)],
            _ => [Skip.Unless(ctx => ctx.Attempts > 1)],
        };

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) { Journals.Of(context).Add($"ran:{Name}"); return Task.CompletedTask; }
    }

    private sealed class DontReleaseOverlapJob : Job
    {
        public required string Name { get; init; }
        protected internal override IReadOnlyList<IJobMiddleware> Middleware() => [new WithoutOverlapping("dr").DontRelease()];
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) { Journals.Of(context).Add($"overlap:{Name}"); return Task.CompletedTask; }
    }

    private sealed class BatchAdderJob : Job
    {
        public required string AddedName { get; init; }

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            Journals.Of(context).Add("adder");
            Assert.NotNull(await context.AddToBatchAsync([new RecordJob { Name = AddedName }], cancellationToken).ConfigureAwait(false));
        }
    }

    private sealed class RecordingObserver : IQueueObserver
    {
        public List<JobQueuedEvent> Queued { get; } = [];
        public List<JobProcessingEvent> Processing { get; } = [];
        public List<JobProcessedEvent> Processed { get; } = [];
        public List<JobExceptionOccurredEvent> Exceptions { get; } = [];
        public List<JobFailedEvent> Failed { get; } = [];
        public List<WorkerStoppingEvent> Stopping { get; } = [];

        public Task OnJobQueuedAsync(JobQueuedEvent queued, CancellationToken cancellationToken) { Queued.Add(queued); return Task.CompletedTask; }
        public Task OnJobProcessingAsync(JobProcessingEvent processing, CancellationToken cancellationToken) { Processing.Add(processing); return Task.CompletedTask; }
        public Task OnJobProcessedAsync(JobProcessedEvent processed, CancellationToken cancellationToken) { Processed.Add(processed); return Task.CompletedTask; }
        public Task OnJobExceptionOccurredAsync(JobExceptionOccurredEvent occurred, CancellationToken cancellationToken) { Exceptions.Add(occurred); return Task.CompletedTask; }
        public Task OnJobFailedAsync(JobFailedEvent failed, CancellationToken cancellationToken) { Failed.Add(failed); return Task.CompletedTask; }
        public Task OnWorkerStoppingAsync(WorkerStoppingEvent stopping, CancellationToken cancellationToken) { Stopping.Add(stopping); return Task.CompletedTask; }
    }

    private sealed class ThrowingObserver : IQueueObserver
    {
        public Task OnJobQueuedAsync(JobQueuedEvent queued, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-q");
        public Task OnJobProcessingAsync(JobProcessingEvent processing, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-p");
        public Task OnJobProcessedAsync(JobProcessedEvent processed, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-d");
        public Task OnJobExceptionOccurredAsync(JobExceptionOccurredEvent occurred, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-e");
        public Task OnJobFailedAsync(JobFailedEvent failed, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-f");
        public Task OnWorkerStoppingAsync(WorkerStoppingEvent stopping, CancellationToken cancellationToken) => throw new InvalidOperationException("obs-w");
    }

    private sealed class InMemoryFailedStore : IFailedJobStore
    {
        private readonly List<FailedJob> entries = [];
        public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
        {
            entries.RemoveAll(entry => entry.Id == job.Id);
            entries.Add(job);
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<FailedJob>>([.. entries]);
        public Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
            Task.FromResult(entries.RemoveAll(entry => id is null || entry.Id == id));
        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);
    }

    private sealed class InMemoryBatchStore(TimeProvider time) : IBatchStore
    {
        private readonly Dictionary<Guid, JobBatch> store = [];

        public Exception? RecordSuccessError { get; set; }

        public Task<JobBatch?> FindAsync(Guid id, CancellationToken cancellationToken) => Task.FromResult(store.GetValueOrDefault(id));
        public Task CancelAsync(Guid id, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) => Task.FromResult(0);

        Task IBatchStore.CreateAsync(Guid id, string name, int total, BatchOptions options, CancellationToken cancellationToken)
        {
            store[id] = new JobBatch(id, name, total, total, 0, [], options, time.GetUtcNow(), null, null);
            return Task.CompletedTask;
        }

        Task<JobBatch?> IBatchStore.AddAsync(Guid id, int additionalJobs, CancellationToken cancellationToken)
        {
            if (!store.TryGetValue(id, out var current) || current.CancelledAt is not null || current.FinishedAt is not null)
                return Task.FromResult<JobBatch?>(null);
            store[id] = current with { TotalJobs = current.TotalJobs + additionalJobs, PendingJobs = current.PendingJobs + additionalJobs };
            return Task.FromResult<JobBatch?>(store[id]);
        }

        Task<BatchCounts?> IBatchStore.RecordSuccessAsync(Guid id, Guid jobId, CancellationToken cancellationToken) =>
            RecordSuccessError is { } error ? Task.FromException<BatchCounts?>(error) : Update(id, prior =>
            {
                var pending = Math.Max(prior.PendingJobs - 1, 0);
                var ids = prior.FailedJobIds.Where(x => x != jobId).ToArray();
                var finishedAt = pending - ids.Length == 0 ? prior.FinishedAt ?? time.GetUtcNow() : prior.FinishedAt;
                var newlyFinished = IsNewlyFinished(prior, pending, ids.Length, finishedAt);
                return (prior with { PendingJobs = pending, FailedJobs = ids.Length, FailedJobIds = ids, FinishedAt = finishedAt },
                    new BatchCounts(pending, ids.Length, false, newlyFinished, prior.PendingJobs > 0 && pending == 0 && ids.Length == 0));
            });

        Task<BatchCounts?> IBatchStore.RecordFailureAsync(Guid id, Guid jobId, bool cancel, CancellationToken cancellationToken) =>
            Update(id, prior =>
            {
                var ids = prior.FailedJobIds.Contains(jobId) ? prior.FailedJobIds : [.. prior.FailedJobIds, jobId];
                var cancelledAt = cancel ? prior.CancelledAt ?? time.GetUtcNow() : prior.CancelledAt;
                var finishedAt = cancel || prior.PendingJobs - ids.Count == 0 ? prior.FinishedAt ?? time.GetUtcNow() : prior.FinishedAt;
                var newlyFinished = IsNewlyFinished(prior, prior.PendingJobs, ids.Count, finishedAt);
                return (prior with { FailedJobs = ids.Count, FailedJobIds = ids, CancelledAt = cancelledAt, FinishedAt = finishedAt },
                    new BatchCounts(prior.PendingJobs, ids.Count, prior.FailedJobs == 0 && ids.Count == 1, newlyFinished, false));
            });

        private static bool IsNewlyFinished(JobBatch prior, int pending, int failed, DateTimeOffset? finishedAt)
        {
            var drained = prior.PendingJobs - prior.FailedJobs > 0 && pending - failed == 0;
            var finishedNow = prior.FinishedAt is null && finishedAt is not null;
            var alreadyCancelledByFailure = prior.CancelledAt is not null && prior.FailedJobs > 0;
            return finishedNow || (drained && !alreadyCancelledByFailure);
        }

        private Task<BatchCounts?> Update(Guid id, Func<JobBatch, (JobBatch Next, BatchCounts Counts)> mutate)
        {
            if (!store.TryGetValue(id, out var prior))
                return Task.FromResult<BatchCounts?>(null);
            var (next, counts) = mutate(prior);
            store[id] = next;
            return Task.FromResult<BatchCounts?>(counts);
        }
    }
}
