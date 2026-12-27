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
        await harness.AdvanceAsync(TimeSpan.FromSeconds(7)).ConfigureAwait(true);
        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(second, 1).ConfigureAwait(true));
        Assert.Equal(["holder", "waiter"], harness.Journal.Entries);
    });

    [Fact]
    public Task ReleasesRateLimitedJobsUntilTheWindowEnds() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new GuardedJob { Name = "one" }, new GuardedJob { Name = "two" }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        var before = await Harness.StepsAsync(worker, 3).ConfigureAwait(true);
        await harness.AdvanceAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(true);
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
        await harness.AdvanceAsync(TimeSpan.FromMinutes(5)).ConfigureAwait(true);
        await Harness.StepsAsync(worker, 1).ConfigureAwait(true);
        Assert.Equal("throttled:4", harness.Journal.Entries[^1]);
    });

    [Fact]
    public Task ThrottlesExceptionsKeepsCountWhenJobReleasesOrFailsExplicitly() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager();
        var atomics = queue.Runtime.Atomics;
        var middleware = new Larasharp.Framework.Queue.Middleware.ThrottlesExceptions("explicit", 2, TimeSpan.FromMinutes(5));
        var payload = queue.Package(new RecordJob { Name = "x" }, queue.Connection(null), null);

        await middleware.HandleAsync(new Larasharp.Framework.Queue.JobContext(payload, "main", queue.Runtime, Harness.Token),
            () => throw new InvalidOperationException("boom")).ConfigureAwait(true);
        Assert.Equal(1, await atomics.GetAsync("throttle:explicit", Harness.Token).ConfigureAwait(true));

        var released = new Larasharp.Framework.Queue.JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(released, () => { released.Release(TimeSpan.FromSeconds(5)); return Task.CompletedTask; }).ConfigureAwait(true);
        Assert.Equal(1, await atomics.GetAsync("throttle:explicit", Harness.Token).ConfigureAwait(true));

        var failed = new Larasharp.Framework.Queue.JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(failed, () => { failed.Fail(new InvalidOperationException("manual")); return Task.CompletedTask; }).ConfigureAwait(true);
        Assert.Equal(1, await atomics.GetAsync("throttle:explicit", Harness.Token).ConfigureAwait(true));

        var succeeded = new Larasharp.Framework.Queue.JobContext(payload, "main", queue.Runtime, Harness.Token);
        await middleware.HandleAsync(succeeded, () => Task.CompletedTask).ConfigureAwait(true);
        Assert.Null(await atomics.GetAsync("throttle:explicit", Harness.Token).ConfigureAwait(true));
    });
}
