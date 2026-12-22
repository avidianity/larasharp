using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class SchedulerExceptionHandlingTests
{
    [Fact]
    public Task ReportsScheduledTaskFailuresViaExplicitAndDiExceptionHandlers() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var explicitSink = new ListSink();
        var ranSecond = false;
        var schedule = new Schedule();
        schedule.Call("first", (_, _) => throw new InvalidOperationException("task-one-failed")).EveryMinute();
        schedule.Call("second", (_, _) =>
        {
            ranSecond = true;
            return Task.CompletedTask;
        }).EveryMinute();

        var scheduler = new Scheduler(schedule, harness.Manager(new SyncQueueDriver()), new ExceptionHandler(new ExceptionConfiguration(), sinks: [explicitSink]));
        var runs = await scheduler.RunAsync(Harness.Token).ConfigureAwait(true);

        Assert.Equal(2, runs.Count);
        Assert.False(runs[0].Dispatched);
        Assert.True(runs[1].Dispatched);
        Assert.True(ranSecond);
        var exception = Assert.Single(explicitSink.Exceptions);
        Assert.Equal("task-one-failed", exception.Message);

        var diSink = new ListSink();
        harness.Register(typeof(IApplicationExceptionHandler), new ExceptionHandler(new ExceptionConfiguration(), sinks: [diSink]));

        var diSchedule = new Schedule();
        diSchedule.Call("di-task", (_, _) => throw new InvalidOperationException("di-failed")).EveryMinute();
        var diScheduler = new Scheduler(diSchedule, harness.Manager(new SyncQueueDriver()));
        await diScheduler.RunAsync(Harness.Token).ConfigureAwait(true);
        Assert.Single(diSink.Exceptions);
    });

    private sealed class ListSink : IExceptionReportSink
    {
        public List<Exception> Exceptions { get; } = [];

        public Task ReportAsync(
            Exception exception,
            LogLevel level,
            IReadOnlyDictionary<string, object?> context,
            CancellationToken cancellationToken = default)
        {
            Exceptions.Add(exception);
            return Task.CompletedTask;
        }
    }
}
