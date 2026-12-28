using Larasharp.Framework.Queue.Commands;
using Larasharp.Framework.Support;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class WorkerTests
{
    private const JobOutcome Released = JobOutcome.Released;
    private const JobOutcome Failed = JobOutcome.Failed;
    private const JobOutcome None = JobOutcome.None;
    private const JobOutcome Succeeded = JobOutcome.Succeeded;

    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task FastWorkerDoesNotFailAJobBeforeItsDeadline() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        harness.Time.Freeze(DateTimeOffset.UtcNow);
        await Harness.DispatchAsync(queue, new FlakyJob { Name = "deadline", Deadline = true, SucceedOnAttempt = 1 }).ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(Succeeded, await new Worker(queue, new WorkerOptions()).RunNextAsync(Token).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task RetriesWithBackoffUntilTheJobSucceeds(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new FlakyJob { Name = "f", SucceedOnAttempt = 3 }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal([Released, None], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(true);
        Assert.Equal([Released], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(19)).ConfigureAwait(true);
        Assert.Equal([None], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        Assert.Equal([Succeeded], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        Assert.Equal(["f:1", "f:2", "f:3"], harness.Journal.Entries);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task StoresExhaustedJobsAndManagesThemFromCommands(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new FlakyJob { Name = "f", MaxTries = 2, Delays = [0] }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal([Released, Failed], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
        Assert.Equal(["f:1", "f:2", "failed:f:f broke"], harness.Journal.Entries);
        var failed = Assert.Single(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(2, failed.Payload.Attempts);
        Assert.Contains("f broke", failed.Exception, StringComparison.Ordinal);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await JobCommands.FailedAsync(queue, output, Token).ConfigureAwait(true));
        Assert.Contains(failed.Id.ToString(), output.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await JobCommands.ForgetAsync(queue, Guid.Empty.ToString(), output, error, Token).ConfigureAwait(true));
        Assert.Equal(0, await JobCommands.RetryAsync(queue, ["all"], output, error, Token).ConfigureAwait(true));
        Assert.Empty(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal([Released, Failed], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
        Assert.Equal(["f:1", "f:2"], harness.Journal.Entries.Skip(3).Where(entry => entry.StartsWith("f:", StringComparison.Ordinal)));
        await harness.AdvanceAsync(TimeSpan.FromHours(2)).ConfigureAwait(true);
        Assert.Equal(0, await JobCommands.PruneFailedAsync(queue, TimeSpan.FromHours(1), output, Token).ConfigureAwait(true));
        Assert.Empty(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(1, await JobCommands.RetryAsync(queue, [failed.Id.ToString()], output, error, Token).ConfigureAwait(true));
        Assert.Contains("Unable to find failed job", error.ToString(), StringComparison.Ordinal);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task StopsRetryingAtTheRetryDeadline(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        harness.Time.Freeze(DateTimeOffset.UtcNow);
        await Harness.DispatchAsync(queue, new FlakyJob { Name = "d", Deadline = true, MaxTries = 1, Delays = [60] }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        var outcomes = new List<JobOutcome>();
        for (var step = 0; step < 3; step++, await harness.AdvanceAsync(TimeSpan.FromSeconds(60)).ConfigureAwait(true))
            outcomes.AddRange(await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        Assert.Equal([Released, Released, Failed], outcomes);
        Assert.Equal(["d:1", "d:2"], harness.Journal.Entries.Take(2));
        Assert.StartsWith("failed:d:", harness.Journal.Entries[^1], StringComparison.Ordinal);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task LetsJobsReleaseOrFailThemselves(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new ControlJob { ReleaseOnce = true }, new ControlJob { FailItself = true }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Tries = 2 });
        Assert.Equal([Released, Failed, None], await Harness.StepsAsync(worker, 3).ConfigureAwait(true));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        Assert.Equal([Succeeded, None], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task FinishesTheCurrentJobBeforeRestartOrShutdown(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var worker = new Worker(queue, new WorkerOptions { Sleep = TimeSpan.Zero });
        await Harness.DispatchAsync(queue, new ControlJob { Restart = true }, new ControlJob { Shutdown = true }, new RecordJob { Name = "left" })
            .ConfigureAwait(true);
        Assert.Equal(WorkerStop.Restart, await worker.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal(WorkerStop.Cancelled, await worker.RunAsync(harness.Journal.Shutdown.Token).ConfigureAwait(true));
        Assert.Equal(["control:1", "control:1"], harness.Journal.Entries);
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(WorkerStop.Limit, await new Worker(queue, new WorkerOptions { MaxJobs = 1 }).RunAsync(Token).ConfigureAwait(true));
        Assert.Equal(WorkerStop.Empty, await new Worker(queue, new WorkerOptions { StopWhenEmpty = true }).RunAsync(Token).ConfigureAwait(true));
    });

    [Fact]
    public Task TreatsImmediateCancellationAtDeadlineAsTimeout() => Harness.RunAsync(Harness.Database, async harness =>
    {
        harness.Register(typeof(Clock), harness.Time);
        var queue = harness.Manager();
        await Harness.DispatchAsync(queue, new SlowJob()).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.TimedOut, await worker.RunNextAsync(Token).ConfigureAwait(true));
    });

    [Fact]
    public Task TimesOutBelowRetryAfterAndRedeliversLater() => Harness.RunAsync(Harness.Database, async harness =>
    {
        var queue = harness.Manager(retryAfter: TimeSpan.FromSeconds(30));
        Assert.Throws<ArgumentException>(() => new Worker(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(30) }));
        await Harness.DispatchAsync(queue, new SlowJob()).ConfigureAwait(true);
        var running = new Worker(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(20) }).RunNextAsync(Token);
        await harness.Journal.Started.Task.ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(JobOutcome.TimedOut, await running.ConfigureAwait(true));
        Assert.Empty(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        var store = queue.Connection(null).Driver;
        Assert.Null(await store.PopAsync(["default"], TimeSpan.FromSeconds(30), Token).ConfigureAwait(true));
        await Harness.AgeAsync(harness.DataSource!, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        var redelivered = await store.PopAsync(["default"], TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
        Assert.Equal(2, redelivered!.Payload.Attempts);
    });

    [Fact]
    public Task FailsOnTimeoutAndStopsTheProcessWhenTheJobIgnoresCancellation() => Harness.RunAsync(Harness.Database, async harness =>
    {
        await Assert.ThrowsAsync<ArgumentException>(() => harness.Manager(retryAfter: TimeSpan.FromSeconds(5)).DispatchAsync(new SlowJob(), Token))
            .ConfigureAwait(true);
        var queue = harness.Manager(retryAfter: TimeSpan.FromSeconds(30));
        await Harness.DispatchAsync(queue, new SlowJob { Cooperative = false, FailFast = true }).ConfigureAwait(true);
        var exit = JobCommands.WorkAsync(queue, new WorkerOptions { Timeout = TimeSpan.FromSeconds(20) }, Token);
        await harness.Journal.Started.Task.ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(1, await exit.ConfigureAwait(true));
        var failed = Assert.Single(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Contains("timed out", failed.Exception, StringComparison.Ordinal);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        harness.Journal.Never.SetResult();
    });
}
