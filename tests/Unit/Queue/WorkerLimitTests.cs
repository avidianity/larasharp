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
}
