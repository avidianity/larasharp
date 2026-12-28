using Larasharp.Framework.Foundation;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Notifications;
using Larasharp.Framework.Notifications.Contracts;
using Larasharp.Framework.Notifications.Messages;
using Larasharp.Framework.Notifications.Transports;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class QueueBoundaryTests
{
    [Fact]
    public void NullEnvelopeAndNullJobDataAreRejected()
    {
        var registry = new JobRegistry().Add(typeof(RecordJob));
        var name = JobRegistry.NameOf(typeof(RecordJob));
        Assert.Throws<JsonException>(() => PayloadJson.Read("null"));
        Assert.Throws<JsonException>(() => registry.Deserialize(name, "null"));
        Assert.Throws<KeyNotFoundException>(() => registry.Deserialize("unknown", "{}"));
    }

    [Fact]
    public void MissingDefaultNamesTheMisconfiguredConnection()
    {
        var setup = new QueueSetup
        {
            Default = "missing",
            Connections = [],
            Registry = new JobRegistry(),
            Atomics = new MemoryAtomicStore(new Clock()),
        };
        var error = Assert.Throws<ArgumentException>("name", () => new QueueManager(setup));
        Assert.DoesNotContain("missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("QUEUE_CONNECTION names a driver that no installed package registers.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public Task MissingBatchStoreRejectsBatchBeforeDispatch() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        var batch = new BatchDispatch("reports", [new RecordJob { Name = "first" }]);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            queue.BatchAsync(batch, new DispatchOptions(), Harness.Token)).ConfigureAwait(true);
        Assert.Equal(0, await queue.SizeAsync(null, null, Harness.Token).ConfigureAwait(true));
    });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task RejectsNonPositiveJobTimeout(int seconds) => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentException>("job", () =>
            queue.DispatchAsync(new SlowJob { Limit = TimeSpan.FromSeconds(seconds) }, Harness.Token)).ConfigureAwait(true);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task RejectsNonPositiveUniqueForWhenUnique(int seconds) => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("job", () =>
            queue.DispatchAsync(new ConfigurableJob { Key = "u", UniqueDuration = TimeSpan.FromSeconds(seconds) }, Harness.Token)).ConfigureAwait(true);
        Assert.True(await queue.DispatchAsync(
            new ConfigurableJob { UniqueDuration = TimeSpan.FromSeconds(seconds) }, Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task RejectsSubMillisecondUniqueForWhenUnique() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("job", () =>
            queue.DispatchAsync(new ConfigurableJob { Key = "u-sub", UniqueDuration = TimeSpan.FromTicks(1) }, Harness.Token)).ConfigureAwait(true);
    });

    [Fact]
    public void ThrottleAndRateLimitMiddlewareRejectSubMillisecondWindow()
    {
        Assert.Throws<ArgumentOutOfRangeException>("window", () => new ThrottlesExceptions("k", 1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("window", () => new ThrottlesExceptions("k", 1, TimeSpan.FromTicks(1)));
        Assert.Throws<ArgumentOutOfRangeException>("window", () => new RateLimited("k", 1, TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("window", () => new RateLimited("k", 1, TimeSpan.FromTicks(1)));
    }

    [Fact]
    public void WithoutOverlappingRejectsSubMillisecondExpireAfter()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new WithoutOverlapping("k") { ExpireAfter = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new WithoutOverlapping("k") { ExpireAfter = TimeSpan.FromSeconds(-1) });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new WithoutOverlapping("k") { ExpireAfter = TimeSpan.FromTicks(1) });
        Assert.Equal(TimeSpan.FromMilliseconds(1), new WithoutOverlapping("k") { ExpireAfter = TimeSpan.FromMilliseconds(1) }.ExpireAfter);
    }

    [Fact]
    public async Task ThrottlesExceptionsUsesSingleCounterKeyWithoutSeparateResetWrite()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var setCalls = 0;
        var setup = new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = new JobRegistry().Add(typeof(RecordJob)),
            Time = clock,
            Atomics = new CapturingSetAtomicStore(new MemoryAtomicStore(clock), clock, _ => setCalls++),
        };
        var runtime = new JobRuntime(setup);
        var payload = new JobPayload
        {
            Id = Guid.NewGuid(),
            Job = JobRegistry.NameOf(typeof(RecordJob)),
            Data = JobRegistry.Serialize(new RecordJob { Name = "x" }),
            CreatedAt = clock.Now(),
        };
        await new ThrottlesExceptions("single-key", 2, TimeSpan.FromMinutes(1))
            .HandleAsync(new JobContext(payload, "main", runtime, Harness.Token), () => throw new InvalidOperationException("boom"))
            .ConfigureAwait(true);

        Assert.Equal(0, setCalls);
    }

    [Fact]
    public Task RejectsNegativeTriesAndAllowsZeroForUnlimited() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("job", () =>
            queue.DispatchAsync(new ConfigurableJob { CustomTries = -1 }, Harness.Token)).ConfigureAwait(true);
        Assert.True(await queue.DispatchAsync(new ConfigurableJob { CustomTries = 0 }, Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task ValidatesAndRoundsUpBackoffDelays() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>("job", () =>
            queue.DispatchAsync(new ConfigurableJob { CustomBackoff = [TimeSpan.FromMilliseconds(-1)] }, Harness.Token)).ConfigureAwait(true);

        var payload = queue.Package(
            new ConfigurableJob { CustomBackoff = [TimeSpan.Zero, TimeSpan.FromMilliseconds(250), TimeSpan.FromMilliseconds(1500)] },
            queue.Connection(null),
            null);
        Assert.Equal([0, 1, 2], payload.Backoff);
    });

    [Fact]
    public async Task UnlockAllThrowsAggregateExceptionWhenMultipleUnlocksFail()
    {
        var time = new Clock();
        var inner = new MemoryAtomicStore(time);
        var atomics = new DelegatingAtomicStore(inner)
        {
            OnUnlock = key => key.StartsWith("fail:", StringComparison.Ordinal)
                ? throw new IOException($"unlock failed for {key}")
                : Task.CompletedTask,
        };
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = time,
            Atomics = atomics,
        });
        var first = new JobLock("fail:one", "owner-1", TimeSpan.FromMinutes(5));
        var healthy = new JobLock("ok:two", "owner-2", TimeSpan.FromMinutes(5));
        var second = new JobLock("fail:three", "owner-3", TimeSpan.FromMinutes(5));
        Assert.True(await inner.LockAsync(healthy.Key, healthy.Owner, healthy.Ttl, Harness.Token).ConfigureAwait(true));

        var error = await Assert.ThrowsAsync<AggregateException>(() =>
            queue.UnlockAllAsync(Harness.Token, first, healthy, second)).ConfigureAwait(true);
        Assert.Equal(2, error.InnerExceptions.Count);
        Assert.All(error.InnerExceptions, innerError => Assert.IsType<IOException>(innerError));
        Assert.True(await inner.LockAsync(healthy.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
    }

    [Fact]
    public async Task ReleasesUniqueAndOverlapLocksWhenSyncScopeOrDeserializationFails()
    {
        var time = new Clock();
        var atomics = new MemoryAtomicStore(time);
        var failScope = true;
        QueueManager? queue = null;
        queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("sync", new SyncQueueDriver())],
            Default = "sync",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = time,
            Atomics = atomics,
            RunInScope = action => failScope ? throw new InvalidOperationException("scope failed") : action(queue!),
        });

        var connection = queue.Connection("sync");
        await AssertSyncFailureUnlocksAsync<InvalidOperationException>(
            queue.Package(new UniqueJob { Key = "sync-scope" }, connection, null) with
            {
                Overlap = new JobLock("overlap:sync-scope", "owner-1", TimeSpan.FromMinutes(5)),
            }).ConfigureAwait(true);

        failScope = false;
        await AssertSyncFailureUnlocksAsync<JsonException>(
            queue.Package(new UniqueJob { Key = "sync-json" }, connection, null) with
            {
                Data = "not-json",
                Overlap = new JobLock("overlap:sync-json", "owner-2", TimeSpan.FromMinutes(5)),
            }).ConfigureAwait(true);

        async Task AssertSyncFailureUnlocksAsync<TException>(JobPayload payload) where TException : Exception
        {
            Assert.True(await atomics.LockAsync(payload.Overlap!.Key, payload.Overlap.Owner, payload.Overlap.Ttl, Harness.Token).ConfigureAwait(true));
            await Assert.ThrowsAsync<TException>(() =>
                queue.PushAsync(payload, connection, TimeSpan.Zero, Harness.Token)).ConfigureAwait(true);
            Assert.True(await atomics.LockAsync(payload.Unique!.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
            Assert.True(await atomics.LockAsync(payload.Overlap.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
        }
    }

    [Fact]
    public Task ThrottlesExceptionsReleasesForRemainingWindowTtl() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager();
        var middleware = new ThrottlesExceptions("remaining", 2, TimeSpan.FromMinutes(5));
        var payload = queue.Package(new RecordJob { Name = "x" }, queue.Connection(null), null);

        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Harness.Token),
            () => throw new InvalidOperationException("first")).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        await middleware.HandleAsync(new JobContext(payload, "main", queue.Runtime, Harness.Token),
            () => throw new InvalidOperationException("second")).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var throttled = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(throttled, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Equal(TimeSpan.FromMinutes(2), throttled.ReleaseDelay);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var recovered = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(recovered, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Null(recovered.ReleaseDelay);
    });

    [Fact]
    public Task ThrottlesExceptionsCountsDownstreamTaskCanceledAndReleasesForRemainingWindow() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager();
        var window = TimeSpan.FromMinutes(5);
        var middleware = new ThrottlesExceptions("downstream", 1, window);
        var payload = queue.Package(new RecordJob { Name = "http" }, queue.Connection(null), null);

        var first = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(first, () => throw new TaskCanceledException("http client timeout")).ConfigureAwait(true);
        Assert.Equal(TimeSpan.Zero, first.ReleaseDelay);

        harness.Time.Advance(TimeSpan.FromMinutes(2));
        var throttled = new JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(throttled, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Equal(TimeSpan.FromMinutes(3), throttled.ReleaseDelay);
    });

    [Fact]
    public Task ChainCatchFailureStillInvokesJobFailedHook() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var driver = new FakeQueueDriver
        {
            OnPush = payload => payload.Data.Contains("catch", StringComparison.Ordinal)
                ? throw new IOException("catch dispatch failed")
                : Task.CompletedTask,
        };
        var errors = new List<string>();
        var configuration = new ExceptionConfiguration();
        configuration.Report<Exception>(error => errors.Add(error.Message)).Stop();
        harness.Register(typeof(IApplicationExceptionHandler), new ExceptionHandler(configuration));
        var queue = harness.Manager(driver);
        await queue.ChainAsync(
            [new FlakyJob { Name = "primary", MaxTries = 1 }],
            new DispatchOptions(),
            new RecordJob { Name = "catch" },
            Harness.Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());

        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));
        Assert.Equal(["primary broke", "catch dispatch failed"], errors);
        Assert.Contains("failed:primary:primary broke", harness.Journal.Entries);
    });

    [Fact]
    public async Task UnlocksRemainingLocksWhenFirstUnlockThrows()
    {
        var time = new Clock();
        var inner = new MemoryAtomicStore(time);
        string? failKey = null;
        var atomics = new DelegatingAtomicStore(inner)
        {
            OnUnlock = key => key == failKey ? throw new IOException($"unlock failed for {key}") : Task.CompletedTask,
        };
        var driver = new FakeQueueDriver { OnPush = _ => throw new InvalidOperationException("push failed") };
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = time,
            Atomics = atomics,
        });
        var connection = queue.Connection("main");
        var payload = queue.Package(new UniqueJob { Key = "u1" }, connection, null) with
        {
            Overlap = new JobLock("overlap:u1", "owner-1", TimeSpan.FromMinutes(5)),
        };
        var onReject = new JobLock("server:u1", "owner-1", TimeSpan.FromMinutes(5));
        Assert.True(await inner.LockAsync(payload.Overlap.Key, payload.Overlap.Owner, payload.Overlap.Ttl, Harness.Token).ConfigureAwait(true));
        Assert.True(await inner.LockAsync(onReject.Key, onReject.Owner, onReject.Ttl, Harness.Token).ConfigureAwait(true));

        failKey = payload.Unique!.Key;
        await Assert.ThrowsAsync<IOException>(() =>
            queue.SendAsync(payload, connection, new DispatchOptions(), Harness.Token, onReject)).ConfigureAwait(true);

        Assert.True(await inner.LockAsync(payload.Overlap.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
        Assert.True(await inner.LockAsync(onReject.Key, "other", TimeSpan.FromMinutes(5), Harness.Token).ConfigureAwait(true));
    }

    [Fact]
    public Task ChainedSuccessorEvaluatesRetryUntilAtDispatchTime() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager(new FakeQueueDriver());
        await queue.ChainAsync(
            [new RecordJob { Name = "first" }, new FlakyJob { Name = "second", SucceedOnAttempt = 1, Deadline = true }],
            new DispatchOptions(),
            null,
            Harness.Token).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromMinutes(5));
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));
        Assert.Equal(["first:1", "second:1"], harness.Journal.Entries);
    });

    [Fact]
    public Task UserThrownOperationCanceledExceptionRetriesInsteadOfTimingOut() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager(new FakeQueueDriver());
        await queue.DispatchAsync(new CancellingJob(), Harness.Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Tries = 2 });

        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));
        Assert.Equal(["cancelled:1"], harness.Journal.Entries);
    });

    [Fact]
    public async Task ChainedSendNotificationJobEvaluatesRetryUntilAtDispatchTime()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 5, 1, 12, 0, 0, TimeSpan.Zero));
        var transport = new ArrayTransport();
        var journal = new Journal();
        await using var services = new ServiceCollection()
            .AddSingleton<INotificationTransport>(transport)
            .AddSingleton(journal)
            .BuildServiceProvider();
        var registry = new JobRegistry().Add(typeof(RecordJob), typeof(SendNotificationJob), typeof(ExpiringNotification));
        var driver = new FakeQueueDriver();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = services,
        });
        var notification = new ExpiringNotification();
        var sendJob = new SendNotificationJob
        {
            Channel = Notification.Text,
            Recipient = new Recipient("user-chain") { Phone = "+15550100" },
            Notification = JobRegistry.NameOf(typeof(ExpiringNotification)),
            Data = JobRegistry.Serialize(notification),
            Instance = notification,
        };
        await queue.ChainAsync([new RecordJob { Name = "first" }, sendJob], new DispatchOptions(), null, Harness.Token).ConfigureAwait(true);

        clock.Advance(TimeSpan.FromMinutes(10));
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Harness.Token).ConfigureAwait(true));

        var reserved = await driver.PopAsync(["default"], TimeSpan.FromMinutes(1), Harness.Token).ConfigureAwait(true);
        Assert.NotNull(reserved);
        Assert.Equal(clock.Now().AddMinutes(5), reserved.Payload.RetryUntil);
    }

    [Fact]
    public Task BatchCallbackEvaluatesRetryUntilAtDispatchTime() => Harness.RunAsync(Harness.Memory, harness =>
    {
        var queue = harness.Manager(new FakeQueueDriver());
        var callback = queue.Callback(new FlakyJob { Name = "cb", SucceedOnAttempt = 1, Deadline = true }, queue.Connection(null), null);
        Assert.NotNull(callback);
        Assert.Null(callback.RetryUntil);

        harness.Time.Advance(TimeSpan.FromMinutes(5));
        var refreshed = queue.Runner.RefreshRetryUntil(callback);
        Assert.Equal(harness.Time.GetUtcNow().AddMinutes(2), refreshed.RetryUntil);
        return Task.CompletedTask;
    });

    private sealed class ExpiringNotification : Notification
    {
        protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => now.AddMinutes(5);
        public override IReadOnlyList<string> Via(Recipient recipient) => [Text];
        public override TextMessage ToText(Recipient recipient, NotificationFormat format) => new("Hi");
    }

    private sealed class CancellingJob : Job
    {
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            Journals.Of(context).Add($"cancelled:{context.Attempts}");
            throw new TaskCanceledException("downstream cancelled");
        }
    }

    private sealed class ConfigurableJob : Job
    {
        public int? CustomTries { get; init; }

        public IReadOnlyList<TimeSpan>? CustomBackoff { get; init; }

        public string? Key { get; init; }

        public TimeSpan UniqueDuration { get; init; } = TimeSpan.FromMinutes(1);

        protected internal override int? Tries => CustomTries;

        protected internal override IReadOnlyList<TimeSpan>? Backoff => CustomBackoff;

        protected internal override string? UniqueId => Key;

        protected internal override TimeSpan UniqueFor => UniqueDuration;

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CapturingSetAtomicStore(MemoryAtomicStore inner, Clock clock, Action<TimeSpan> onSet) : IAtomicStore
    {
        public StoreReach Reach => inner.Reach;

        public Task<int> PruneAsync(CancellationToken cancellationToken) => inner.PruneAsync(cancellationToken);

        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
            inner.LockAsync(key, owner, ttl, cancellationToken);

        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
            inner.UnlockAsync(key, owner, cancellationToken);

        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
            Task.FromResult(new AtomicCount(1, clock.GetUtcNow().AddTicks(500)));

        public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
            inner.ForgetAsync(key, cancellationToken);

        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken)
        {
            onSet(ttl);
            return inner.SetAsync(key, value, ttl, cancellationToken);
        }

        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
            inner.GetAsync(key, cancellationToken);
    }
}
