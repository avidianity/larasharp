using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class MiddlewareTests
{
    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task ReleasesOverlappingJobsUntilTheHolderFinishes(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new GuardedJob { Name = "holder", Overlap = true }, new GuardedJob { Name = "waiter", Overlap = true })
            .ConfigureAwait(true);
        var first = new Worker(queue, new WorkerOptions());
        var second = new Worker(queue, new WorkerOptions());
        var holding = first.RunNextAsync(Harness.Token);
        await harness.Journal.Started.Task.ConfigureAwait(true);
        Assert.Equal([JobOutcome.Released], await Harness.StepsAsync(second, 1).ConfigureAwait(true));
        harness.Journal.Never.SetResult();
        Assert.Equal(JobOutcome.Succeeded, await holding.ConfigureAwait(true));
        Assert.Equal([JobOutcome.None], await Harness.StepsAsync(second, 1).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromSeconds(7));
        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(second, 1).ConfigureAwait(true));
        Assert.Equal(["holder", "waiter"], harness.Journal.Entries);
    });

    [Fact]
    public Task ReleasesRateLimitedJobsUntilTheWindowEnds() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new GuardedJob { Name = "one" }, new GuardedJob { Name = "two" }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        var before = await Harness.StepsAsync(worker, 3).ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var after = await Harness.StepsAsync(worker, 1).ConfigureAwait(true);
        Assert.Equal([JobOutcome.Succeeded, JobOutcome.Released, JobOutcome.None, JobOutcome.Succeeded], before.Concat(after));
        Assert.Equal(["one", "two"], harness.Journal.Entries);
    });

    [Fact]
    public Task StopsRunningAJobThatKeepsThrowing() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new ThrottledJob()).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.All(await Harness.StepsAsync(worker, 3).ConfigureAwait(true), outcome => Assert.Equal(JobOutcome.Released, outcome));
        Assert.Equal(["throttled:1", "throttled:2"], harness.Journal.Entries);
        Assert.Equal([JobOutcome.None], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromMinutes(5));
        await Harness.StepsAsync(worker, 1).ConfigureAwait(true);
        Assert.Equal("throttled:4", harness.Journal.Entries[^1]);
    });
}
