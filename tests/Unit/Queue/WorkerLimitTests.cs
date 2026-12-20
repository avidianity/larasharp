using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Queue;

public sealed class WorkerLimitTests
{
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
        Assert.Equal(WorkerStop.Cancelled, await running.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true));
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

    [Fact]
    public Task ContinuesPollingAfterTransientRestartSignalFailure() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var atomics = new FlakyRestartStore(harness.CreateAtomics(), failReads: 2);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = harness.Time,
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
        });
        var sleep = TimeSpan.FromSeconds(3);
        var worker = new Worker(queue, new WorkerOptions { Sleep = sleep });
        var running = worker.RunAsync(Harness.Token);
        Assert.False(running.IsCompleted);

        harness.Time.Advance(sleep);
        Assert.False(running.IsCompleted);

        await queue.RestartWorkersAsync(Harness.Token).ConfigureAwait(true);
        harness.Time.Advance(sleep);
        Assert.Equal(WorkerStop.Restart, await running.WaitAsync(TimeSpan.FromSeconds(5), Harness.Token).ConfigureAwait(true));
    });

    private sealed class FlakyRestartStore(IAtomicStore inner, int failReads) : IAtomicStore
    {
        private int reads;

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
}
