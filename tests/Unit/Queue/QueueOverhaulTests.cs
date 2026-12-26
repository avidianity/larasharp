using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Middleware;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class QueueOverhaulTests
{
    [Fact]
    public void MiddlewareRejectsInvalidKeysLimitsAndNegativeDelays()
    {
        var window = TimeSpan.FromSeconds(10);
        Assert.Throws<ArgumentException>("key", () => new ThrottlesExceptions(" ", 1, window));
        Assert.Throws<ArgumentOutOfRangeException>("maxExceptions", () => new ThrottlesExceptions("k", 0, window));
        Assert.Throws<ArgumentOutOfRangeException>("maxExceptions", () => new ThrottlesExceptions("k", -2, window));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new ThrottlesExceptions("k", 1, window) { RetryAfter = TimeSpan.FromMilliseconds(-1) });

        Assert.Throws<ArgumentException>("key", () => new RateLimited("", 1, window));
        Assert.Throws<ArgumentOutOfRangeException>("maxAttempts", () => new RateLimited("k", 0, window));
        Assert.Throws<ArgumentOutOfRangeException>("maxAttempts", () => new RateLimited("k", -1, window));

        Assert.Throws<ArgumentException>("key", () => new WithoutOverlapping("  "));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new WithoutOverlapping("k") { ReleaseAfter = TimeSpan.FromMilliseconds(-1) });
    }

    [Fact]
    public async Task ThrottlesExceptionsRethrowsRealErrorOnSyncAndFinalAttemptAndHonorsWhen()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var journal = new Journal();
        var atomics = new MemoryAtomicStore(clock);
        var driver = new ReleasingQueueDriver();
        var registry = new JobRegistry().Add(typeof(ThrottleBehaviorJob));
        await using var services = new ServiceCollection().AddSingleton(journal).BuildServiceProvider();
        var queue = new QueueManager(new QueueSetup
        {
            Connections =
            [
                new QueueConnection("sync", new SyncQueueDriver()),
                new QueueConnection("main", driver),
            ],
            Default = "main",
            Registry = registry,
            Atomics = atomics,
            Time = clock,
            Services = services,
        });

        // On sync driver, original exception propagates instead of sync-release InvalidOperationException.
        var syncError = await Assert.ThrowsAsync<IOException>(() =>
            queue.DispatchAsync(
                new ThrottleBehaviorJob { Key = "sync-err", MaxTries = 3, ThrowKind = "io" },
                new DispatchOptions { Connection = "sync" },
                Harness.Token));
        Assert.Equal("upstream io", syncError.Message);
        Assert.Equal(1, await atomics.GetAsync("throttle:sync-err", Harness.Token));
        Assert.Contains("failed:sync-err:upstream io", journal.Entries);

        // On durable queue with Tries=2, attempt 1 releases and attempt 2 fails with the original IOException.
        await queue.DispatchAsync(new ThrottleBehaviorJob { Key = "final-err", MaxTries = 2, ThrowKind = "io" }, Harness.Token);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Released, await worker.RunNextAsync(Harness.Token));
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Harness.Token));
        Assert.Contains("failed:final-err:upstream io", journal.Entries);
        Assert.Equal(2, await atomics.GetAsync("throttle:final-err", Harness.Token));

        // Non-matching When exception bypasses throttle counter and fails on Tries=1.
        await queue.DispatchAsync(new ThrottleBehaviorJob { Key = "when-err", MaxTries = 1, ThrowKind = "arg" }, Harness.Token);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Harness.Token));
        Assert.Null(await atomics.GetAsync("throttle:when-err", Harness.Token));
        Assert.Contains("failed:when-err:bad arg", journal.Entries);
    }

    [Fact]
    public async Task TimedOutJobThatLaterFaultsDoesNotTriggerUnobservedTaskException()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var gate = new FaultAfterTimeoutGate();
        await using var services = new ServiceCollection().AddSingleton(gate).BuildServiceProvider();
        var driver = new FakeQueueDriver();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver) { RetryAfter = TimeSpan.FromSeconds(10) }],
            Default = "main",
            Registry = new JobRegistry().Add(typeof(DelayedFaultJob)),
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
            Services = services,
        });

        await queue.DispatchAsync(new DelayedFaultJob(), Harness.Token);
        var worker = new Worker(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(1) });
        var unobserved = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, args) =>
        {
            if (args.Exception.InnerExceptions.Any(ex => ex.Message == "late timeout fault"))
                Interlocked.Increment(ref unobserved);
        };
        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            var running = worker.RunNextAsync(Harness.Token);
            await gate.Started.Task.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token);
            clock.Advance(TimeSpan.FromSeconds(2));
            Assert.Equal(JobOutcome.TimedOut, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token));

            // Now let the abandoned job throw and force GC to verify the fault was observed.
            gate.Release.SetResult();
            await gate.Faulted.Task.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.Equal(0, Volatile.Read(ref unobserved));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    private sealed class FaultAfterTimeoutGate
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Faulted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class DelayedFaultJob : Job
    {
        protected internal override bool FailOnTimeout => true;

        public override async Task HandleAsync(JobContext context, CancellationToken cancellationToken)
        {
            var gate = context.Services!.GetRequiredService<FaultAfterTimeoutGate>();
            gate.Started.TrySetResult();
            await gate.Release.Task.ConfigureAwait(false);
            gate.Faulted.TrySetResult();
            throw new InvalidOperationException("late timeout fault");
        }
    }

    private sealed class ThrottleBehaviorJob : Job
    {
        public required string Key { get; init; }
        public int MaxTries { get; init; } = 1;
        public required string ThrowKind { get; init; }

        protected internal override int? Tries => MaxTries;

        protected internal override IReadOnlyList<IJobMiddleware> Middleware() =>
            [new ThrottlesExceptions(Key, 5, TimeSpan.FromMinutes(5)) { When = static ex => ex is IOException }];

        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
            ThrowKind == "io"
                ? throw new IOException("upstream io")
                : throw new ArgumentException("bad arg");

        public override Task FailedAsync(JobContext context, Exception exception, CancellationToken cancellationToken)
        {
            Journals.Of(context).Add($"failed:{Key}:{exception.Message}");
            return Task.CompletedTask;
        }
    }

    private sealed class ReleasingQueueDriver : IQueueDriver
    {
        public StoreReach Reach => StoreReach.Process;
        private readonly Queue<JobPayload> pending = new();

        public bool JoinsTransactions => false;

        public Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            pending.Enqueue(payload);
            return Task.CompletedTask;
        }

        public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
        {
            if (pending.Count == 0)
                return Task.FromResult<ReservedJob?>(null);
            var payload = pending.Dequeue();
            var reserved = payload with { Attempts = payload.Attempts + 1 };
            return Task.FromResult<ReservedJob?>(new ReservedJob(reserved, PayloadJson.Write(reserved), 0, DateTimeOffset.UnixEpoch));
        }

        public Task PostponeAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            ReleaseAsync(job, availableAt, cancellationToken);

        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ReleaseAsync(ReservedJob job, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            pending.Enqueue(job.Payload);
            return Task.CompletedTask;
        }

        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult<long>(pending.Count);

        public Task ClearAsync(string queue, CancellationToken cancellationToken)
        {
            pending.Clear();
            return Task.CompletedTask;
        }
    }
}
