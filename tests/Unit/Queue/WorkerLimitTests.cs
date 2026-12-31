using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class WorkerLimitTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public Task ReservationErrorDuringShutdownIsReported(bool timeout, bool limited) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var driver = new FakeQueueDriver
        {
            OnPop = async () =>
            {
                await stop.CancelAsync().ConfigureAwait(false);
                if (timeout)
                    throw new TaskCanceledException("driver timeout");
                throw new IOException("broken");
            },
        };
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("name\nFORGED", driver)],
            Default = "name\nFORGED",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Atomics = harness.CreateAtomics(),
        });
        using var error = new StringWriter();
        var options = new WorkerOptions { StopWhenEmpty = limited, MaxJobs = limited ? 1 : 0 };
        var config = new Framework.Foundation.ExceptionConfiguration();
        var reports = 0;
        config.Report<Exception>((_, token) =>
        {
            token.ThrowIfCancellationRequested();
            reports++;
            return Task.CompletedTask;
        }).Stop();
        var worker = new Worker(queue, options, new Framework.Foundation.ExceptionHandler(config)) { CommandError = error };
        Assert.Equal(limited ? WorkerStop.Limit : WorkerStop.Cancelled, await worker.RunAsync(stop.Token).ConfigureAwait(true));
        Assert.Equal(limited, worker.ConnectionFailed);
        Assert.Equal(1, reports);
        Assert.Equal("The worker for queue connection name FORGED failed. The log has the details.", error.ToString().Trim());
    });

    [Fact]
    public Task AFailedLockStoreIsNamedAsTheCause() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Register(typeof(IEnumerable<IFailureDescriber>), new IFailureDescriber[] { new Framework.Redis.RedisServiceProvider() });
        var atomics = new DelegatingAtomicStore(harness.CreateAtomics())
        {
            OnGet = _ => throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, CommandFlags.None, "private", null, CommandStatus.Unknown),
        };
        using var error = new StringWriter();
        var options = new WorkerOptions { MaxJobs = 2 };
        Assert.Equal(1, await Framework.Queue.Commands.JobCommands.WorkAsync(harness.Manager(atomics: atomics), options, error, Harness.Token).ConfigureAwait(true));
        Assert.Equal(
            "The worker for queue connection main failed. Redis does not answer. Check that it runs, and check REDIS_CONNECTION.",
            error.ToString().Trim());
    });

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    public Task BoundedCommandFailsOnConnectionError(bool empty, int maxJobs) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager(new FakeQueueDriver { OnPop = () => throw new IOException("private") });
        var options = new WorkerOptions { StopWhenEmpty = empty, MaxJobs = maxJobs };
        var run = Framework.Queue.Commands.JobCommands.WorkAsync(queue, options, Harness.Token);
        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(2), Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task IdleWorkerStopsAtTimeLimitWithoutCountingEmptyPolls() => Harness.QueueAsync(Harness.Memory, async (harness, queue) =>
    {
        var interval = TimeSpan.FromSeconds(5);
        var worker = new Worker(queue, new WorkerOptions { Sleep = interval, MaxTime = interval, MaxJobs = 1 });
        var running = worker.RunAsync(Harness.Token);
        Assert.False(running.IsCompleted);
        harness.Time.Advance(interval);
        Assert.Equal(WorkerStop.Limit, await running.WaitAsync(interval, Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task ShutdownInterruptsIdleSleep() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var running = new Worker(queue, new WorkerOptions()).RunAsync(shutdown.Token);
        Assert.False(running.IsCompleted);
        await shutdown.CancelAsync().ConfigureAwait(true);
        Assert.Equal(WorkerStop.Cancelled, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task RejectsUnknownConnectionsBeforePolling() => Harness.QueueAsync(Harness.Memory, (_, queue) =>
    {
        Assert.Throws<ArgumentException>("name", () => new Worker(queue, new WorkerOptions { Connection = "missing" }));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public Task RejectsNonPositiveWorkerTimeout(int seconds) => Harness.QueueAsync(Harness.Memory, (_, queue) =>
    {
        Assert.Throws<ArgumentException>("options", () => new Worker(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(seconds) }));
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ContinuesPollingAndStopsOnRestartAfterTransientRestartSignalFailure(bool establishBaselineFirst) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = CreateFlakyRestartQueue(harness, failReads: 2);
        var sleep = TimeSpan.FromSeconds(3);
        var running = new Worker(queue, new WorkerOptions { Sleep = sleep }).RunAsync(Harness.Token);
        Assert.False(running.IsCompleted);

        harness.Time.Advance(establishBaselineFirst ? sleep : TimeSpan.FromSeconds(1));
        Assert.False(running.IsCompleted);

        await queue.RestartWorkersAsync(Harness.Token).ConfigureAwait(true);
        harness.Time.Advance(sleep);
        Assert.Equal(WorkerStop.Restart, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task StopWhenEmptySurvivesTransientPopError() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var failures = 0;
        var driver = new FakeQueueDriver
        {
            OnPop = () => failures++ < 1 ? throw new IOException("transient pop failure") : Task.CompletedTask,
        };
        var queue = harness.Manager(driver);
        await queue.DispatchAsync(new RecordJob { Name = "after-error" }, Harness.Token).ConfigureAwait(true);
        var sleep = TimeSpan.FromSeconds(3);
        var worker = new Worker(queue, new WorkerOptions { StopWhenEmpty = true, Sleep = sleep });

        var running = worker.RunAsync(Harness.Token);
        Assert.False(running.IsCompleted);
        Assert.Empty(harness.Journal.Entries);

        harness.Time.Advance(sleep);
        Assert.Equal(WorkerStop.Empty, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
        Assert.Equal(["after-error:1"], harness.Journal.Entries);
    });

    [Fact]
    public Task ConcurrentShutdownWithDriverAndStoreExceptionsReturnsCancelled() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        using var driverStop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var driverQueue = harness.Manager(new FakeQueueDriver
        {
            OnPop = async () =>
            {
                await driverStop.CancelAsync().ConfigureAwait(false);
                throw new IOException("driver error during shutdown");
            },
        });
        var driverResult = await new Worker(driverQueue, new WorkerOptions())
            .RunAsync(driverStop.Token)
            .WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true);
        Assert.Equal(WorkerStop.Cancelled, driverResult);

        using var storeStop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var storeQueue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = harness.Time,
            Atomics = new DelegatingAtomicStore(harness.CreateAtomics())
            {
                OnGet = async key =>
                {
                    if (key == "queue:restart")
                    {
                        await storeStop.CancelAsync().ConfigureAwait(false);
                        throw new IOException("store error during shutdown");
                    }
                },
            },
            Failed = new NullFailedJobStore(),
        });
        var storeResult = await new Worker(storeQueue, new WorkerOptions())
            .RunAsync(storeStop.Token)
            .WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true);
        Assert.Equal(WorkerStop.Cancelled, storeResult);
    });

    /// <summary>The driver reserves the job, and its client then sees the stop instead of the job.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StopDuringAPopStillRunsTheReservedJob(bool once) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var queue = harness.Manager(new FakeQueueDriver { OnPop = stop.CancelAsync });
        await Harness.DispatchAsync(queue, new RecordJob { Name = "first" }, new RecordJob { Name = "second" }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());

        if (once)
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(stop.Token).ConfigureAwait(true));
        else
            Assert.Equal(WorkerStop.Cancelled, await worker.RunAsync(stop.Token).ConfigureAwait(true));

        Assert.Equal(["first:1"], harness.Journal.Entries);
        Assert.Equal(1, await queue.SizeAsync(null, null, Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task StoppedWorkerStartsNoPop() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var pops = 0;
        var queue = harness.Manager(new FakeQueueDriver { OnPop = () => Task.FromResult(pops++) });
        harness.Register(typeof(IMaintenanceMode), new StoppingMaintenanceMode(stop));
        var worker = new Worker(queue, new WorkerOptions());

        Assert.Equal(WorkerStop.Cancelled, await worker.RunAsync(stop.Token).ConfigureAwait(true));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.RunNextAsync(stop.Token)).ConfigureAwait(true);

        Assert.Equal(0, pops);
    });

    [Fact]
    public Task RestPausesBetweenProcessedJobs() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager(new FakeQueueDriver());
        await Harness.DispatchAsync(queue, new RecordJob { Name = "first" }, new RecordJob { Name = "second" }).ConfigureAwait(true);
        var rest = TimeSpan.FromSeconds(4);
        var worker = new Worker(queue, new WorkerOptions { StopWhenEmpty = true, Rest = rest });

        var running = worker.RunAsync(Harness.Token);
        Assert.Equal(["first:1"], harness.Journal.Entries);
        Assert.False(running.IsCompleted);

        harness.Time.Advance(rest);
        Assert.Equal(["first:1", "second:1"], harness.Journal.Entries);
        Assert.False(running.IsCompleted);

        harness.Time.Advance(rest);
        Assert.Equal(WorkerStop.Empty, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
    });

    [Fact]
    public Task CountsProcessedJobWhenDeleteThrows() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var driver = new FakeQueueDriver { OnDelete = _ => throw new IOException("delete failed") };
        var queue = harness.Manager(driver);
        await queue.DispatchAsync(new RecordJob { Name = "once" }, Harness.Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { MaxJobs = 1 });

        var stop = await worker.RunAsync(Harness.Token).WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true);
        Assert.Equal(WorkerStop.Limit, stop);
        Assert.Equal(["once:1"], harness.Journal.Entries);
    });

    [Fact]
    public Task WorkerDoesNotStopWhenRestartKeyDisappears() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var atomics = harness.CreateAtomics();
        var queue = harness.Manager(atomics: atomics);
        await queue.RestartWorkersAsync(Harness.Token).ConfigureAwait(true);

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Harness.Token);
        var worker = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.FromSeconds(5), MaxTime = TimeSpan.FromSeconds(10) });
        var running = worker.RunAsync(stop.Token);
        await atomics.ForgetAsync("queue:restart", Harness.Token).ConfigureAwait(true);

        harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.False(running.IsCompleted);

        harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(WorkerStop.Limit, await running.WaitAsync(TimeSpan.FromSeconds(60), Harness.Token).ConfigureAwait(true));
    });

    private static QueueManager CreateFlakyRestartQueue(Harness harness, int failReads) => new(new QueueSetup
    {
        Connections = [new QueueConnection("main", new NullQueueDriver())],
        Default = "main",
        Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
        Time = harness.Time,
        Atomics = new FlakyRestartStore(harness.CreateAtomics(), failReads),
        Failed = new NullFailedJobStore(),
    });

    private sealed class FlakyRestartStore(IAtomicStore inner, int failReads) : IAtomicStore
    {
        private int reads;

        public StoreReach Reach => inner.Reach;

        public Task<int> PruneAsync(CancellationToken cancellationToken) => inner.PruneAsync(cancellationToken);

        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
            inner.LockAsync(key, owner, ttl, cancellationToken);

        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) =>
            inner.UnlockAsync(key, owner, cancellationToken);

        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) =>
            inner.IncrementAsync(key, window, cancellationToken);

        public Task ForgetAsync(string key, CancellationToken cancellationToken) =>
            inner.ForgetAsync(key, cancellationToken);

        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) =>
            inner.SetAsync(key, value, ttl, cancellationToken);

        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) =>
            key == "queue:restart" && ++reads <= failReads
                ? throw new IOException("transient store outage")
                : inner.GetAsync(key, cancellationToken);
    }

    /// <summary>The stop arrives while the worker asks for maintenance mode, which is not active.</summary>
    private sealed class StoppingMaintenanceMode(CancellationTokenSource stop) : IMaintenanceMode
    {
        public async ValueTask<bool> IsActiveAsync(CancellationToken cancellationToken = default)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            return false;
        }

        public ValueTask<MaintenancePayload?> CurrentAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task ActivateAsync(MaintenancePayload payload, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeactivateAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
