using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

/// <summary>Two installations of one application use the same database and Redis server.</summary>
[Trait("Category", "Integration")]
public sealed class InstanceIsolationTests
{
    private static readonly WorkerOptions UntilEmpty = new() { StopWhenEmpty = true, Sleep = TimeSpan.Zero, Tries = 1 };

    private static CancellationToken Token => Harness.Token;

    public static TheoryData<string> Durable => Harness.Durable;

    [Theory]
    [MemberData(nameof(Durable))]
    public Task EachInstanceRunsCountsAndClearsOnlyItsOwnJobs(string driver) => RunAsync(driver, async (harness, first, second) =>
    {
        await Harness.DispatchAsync(first, new RecordJob { Name = "a" }).ConfigureAwait(true);
        await Harness.DispatchAsync(second, new RecordJob { Name = "b1" }, new RecordJob { Name = "b2" }).ConfigureAwait(true);

        Assert.Equal(1, await first.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(2, await second.SizeAsync(null, null, Token).ConfigureAwait(true));
        await new Worker(first, UntilEmpty).RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(["a:1"], harness.Journal.Entries);

        await first.Connection(null).Driver.ClearAsync("default", Token).ConfigureAwait(true);
        Assert.Equal(2, await second.SizeAsync(null, null, Token).ConfigureAwait(true));
        await new Worker(second, UntilEmpty).RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(["a:1", "b1:1", "b2:1"], harness.Journal.Entries);
    });

    [Fact]
    public Task FailedJobsStayWithTheInstanceThatRanThem() => RunAsync(Harness.Database, async (harness, first, second) =>
    {
        await Harness.DispatchAsync(first, new FlakyJob { Name = "flaky", MaxTries = 1 }).ConfigureAwait(true);
        await new Worker(first, UntilEmpty).RunAsync(Token).ConfigureAwait(true);

        var failed = Assert.Single(await first.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal("default", failed.Queue);
        Assert.Equal("cell-a:default", await ScalarAsync(harness, "select queue from framework.failed_jobs").ConfigureAwait(true));
        Assert.Empty(await second.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Empty(await second.Failed.ListAsync(failed.Id, Token).ConfigureAwait(true));
        Assert.Equal(0, await second.Failed.ForgetAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(0, await second.Failed.PruneAsync(harness.Time.GetUtcNow().AddDays(1), Token).ConfigureAwait(true));

        using var output = new StringWriter();
        Assert.Equal(0, await JobCommands.RetryAsync(first, ["all"], output, output, Token).ConfigureAwait(true));
        Assert.Equal("cell-a:default", await ScalarAsync(harness, "select queue from framework.jobs").ConfigureAwait(true));
        Assert.Empty(await first.Failed.ListAsync(null, Token).ConfigureAwait(true));
        await new Worker(first, UntilEmpty).RunAsync(Token).ConfigureAwait(true);
        Assert.Equal(0, await first.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Fact]
    public Task WithoutAnInstanceQueueNamesAreStoredAsTheyAre() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new FlakyJob { Name = "flaky", MaxTries = 1 }).ConfigureAwait(true);
        Assert.Equal("default", await ScalarAsync(harness, "select queue from framework.jobs").ConfigureAwait(true));
        await new Worker(queue, UntilEmpty).RunAsync(Token).ConfigureAwait(true);
        Assert.Equal("default", await ScalarAsync(harness, "select queue from framework.failed_jobs").ConfigureAwait(true));
        Assert.Single(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(1, await queue.Failed.ForgetAsync(null, Token).ConfigureAwait(true));
    });

    [Theory]
    [MemberData(nameof(Durable))]
    public Task StopSignalsReachOnlyTheirOwnInstance(string driver) => RunAsync(driver, async (harness, first, second) =>
    {
        await first.RestartWorkersAsync(Token).ConfigureAwait(true);
        await new Scheduler(new Schedule(), first).InterruptAsync(Token).ConfigureAwait(true);

        Assert.NotNull(await first.RestartSignalAsync(Token).ConfigureAwait(true));
        Assert.Null(await second.RestartSignalAsync(Token).ConfigureAwait(true));
        Assert.NotNull(await ScheduleObservability.ReadInterruptAsync(first, Token).ConfigureAwait(true));
        Assert.Null(await ScheduleObservability.ReadInterruptAsync(second, Token).ConfigureAwait(true));
        Assert.Null(await harness.Manager().RestartSignalAsync(Token).ConfigureAwait(true));
    });

    [Theory]
    [MemberData(nameof(Durable))]
    public Task UniqueJobsAreUniqueInAllInstances(string driver) => RunAsync(driver, async (_, first, second) =>
    {
        await Harness.DispatchAsync(first, new UniqueJob { Key = "once" }).ConfigureAwait(true);
        await Harness.DispatchAsync(second, new UniqueJob { Key = "once" }).ConfigureAwait(true);

        Assert.Equal(1, await first.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(0, await second.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    private static Task RunAsync(string driver, Func<Harness, QueueManager, QueueManager, Task> test) => Harness.RunAsync(
        driver, harness => test(harness, harness.Manager(instance: "cell-a"), harness.Manager(instance: "cell-b")));

    private static async Task<string> ScalarAsync(Harness harness, string sql)
    {
        var command = harness.DataSource!.CreateCommand(sql);
        await using (command.ConfigureAwait(true))
            return Assert.IsType<string>(await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
    }
}
