using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Commands;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class ScheduleReportTests
{
    [Fact]
    public Task CommandArgumentsStayOutOfProgressAndFailureLines() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Command("run", "--token=SECRET\nFORGED");
        schedule.Call("next\r\nline", _ => Task.CompletedTask);
        var scheduler = new Scheduler(schedule, harness.Manager());
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, await ScheduleCommands.RunAsync(scheduler, output, error, Harness.Token).ConfigureAwait(true));
        Assert.Equal("Scheduled task run failed.", error.ToString().Trim());
        Assert.Equal("Dispatched next  line.", output.ToString().Trim());
        output.GetStringBuilder().Clear();
        await ScheduleCommands.ListAsync(scheduler, false, null, output, error, Harness.Token).ConfigureAwait(true);
        Assert.Equal(2, output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    });

    [Fact]
    public Task SyncJobReportsAtTheSchedulerOnly() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var errors = Capture(harness);
        var schedule = new Schedule();
        schedule.Job(new FlakyJob { Name = "sync" });
        var scheduler = new Scheduler(schedule, harness.Manager(new SyncQueueDriver()));
        await scheduler.RunAsync(Harness.Token).ConfigureAwait(true);
        Assert.Equal("sync broke", Assert.Single(errors).Message);
    });

    [Theory]
    [InlineData("before")]
    [InlineData("success")]
    [InlineData("after")]
    [InlineData("failure")]
    public Task FailedHookFailsTheCommandAndLeavesOtherTasksRunning(string hook) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var errors = Capture(harness);
        var schedule = new Schedule();
        var job = schedule.Call("first", _ => hook == "failure" ? throw new IOException("task") : Task.CompletedTask);
        static void Fail() => throw new IOException("hook");
        switch (hook)
        {
            case "before": job.Before(Fail); break;
            case "success": job.OnSuccess(Fail); break;
            case "after": job.After(Fail); break;
            default: job.OnFailure(_ => Fail()); break;
        }
        schedule.Call("second", _ => Task.CompletedTask);
        using var output = new StringWriter();
        var scheduler = new Scheduler(schedule, harness.Manager());
        Assert.Equal(1, await ScheduleCommands.RunAsync(scheduler, output, Harness.Token).ConfigureAwait(true));
        Assert.Single(errors, error => error.Message == "hook");
        Assert.Equal(hook == "failure" ? 2 : 1, errors.Count);
        Assert.Contains("Dispatched second.", output.ToString(), StringComparison.Ordinal);
    });

    [Fact]
    public Task FailedPruneIsReported() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var errors = Capture(harness);
        var store = new DelegatingAtomicStore(harness.CreateAtomics()) { OnPrune = _ => throw new IOException("prune") };
        var scheduler = new Scheduler(new Schedule(), harness.Manager(atomics: store));
        await scheduler.RunAsync(Harness.Token).ConfigureAwait(true);
        Assert.Equal("prune", Assert.Single(errors).Message);
    });

    private static List<Exception> Capture(Harness harness)
    {
        var errors = new List<Exception>();
        var config = new ExceptionConfiguration();
        config.Report<Exception>(errors.Add).Stop();
        harness.Register(typeof(IApplicationExceptionHandler), new ExceptionHandler(config));
        return errors;
    }
}
