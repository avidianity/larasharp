using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class ScheduleTests
{
    [Theory]
    [InlineData(StoreReach.Process, true)]
    [InlineData(StoreReach.Process, false)]
    [InlineData(StoreReach.Machine, true)]
    [InlineData(StoreReach.Machine, false)]
    [InlineData(StoreReach.Everywhere, true)]
    [InlineData(StoreReach.Everywhere, false)]
    public Task ChecksAllTasksBeforeDispatch(StoreReach reach, bool oneServer) => Harness.RunAsync(Harness.Memory, async harness =>
    {
        using var logs = new Larasharp.Tests.Support.Http.LogCapture(LogLevel.Warning);
        var store = new DelegatingAtomicStore(harness.CreateAtomics()) { Reach = reach };
        var queue = harness.Manager(new SyncQueueDriver(), atomics: store, logger: logs.CreateLogger("scheduler"));
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "first" }).EveryMinute();
        var task = schedule.Job<ControlJob>().Daily();
        if (oneServer)
        {
            task.OnOneServer();
            schedule.Job(new FlakyJob { Name = "second", MaxTries = 1 }).Hourly().OnOneServer();
        }
        else
            task.WithoutOverlapping();
        var run = new Scheduler(schedule, queue).RunAsync(Harness.Token);
        if (reach == StoreReach.Process)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run).ConfigureAwait(true);
            Assert.Contains(oneServer ? "OnOneServer" : "WithoutOverlapping", error.Message, StringComparison.Ordinal);
            Assert.Empty(harness.Journal.Entries);
            return;
        }
        await run.ConfigureAwait(true);
        Assert.Equal(oneServer && reach == StoreReach.Machine ? 1 : 0,
            logs.Errors.Count(message => message.Contains("OnOneServer", StringComparison.Ordinal)));
    });

    [Fact]
    public void FrequencyHelpersRegisterIndependentJobsInOrder()
    {
        var schedule = new Schedule();
        schedule.Job<ControlJob>().EveryFifteenMinutes();
        schedule.Job<ControlJob>().Hourly();
        schedule.Job<ControlJob>().HourlyAt(45);
        schedule.Job<ControlJob>().Daily();
        schedule.Job<ControlJob>().Weekly();
        schedule.Job<ControlJob>().Monthly();

        var midnight = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero);
        var start = midnight.AddHours(10).AddMinutes(15);
        Assert.Equal(
            [start.AddMinutes(15), start.AddMinutes(45), start.AddMinutes(30),
                midnight.AddDays(1), midnight.AddDays(2), midnight.AddDays(14)],
            schedule.Jobs.Select(job => job.Expression.Next(start)));
    }

    [Fact]
    public void WithoutOverlappingRejectsSubMillisecondExpiry()
    {
        var schedule = new Schedule();
        Assert.Throws<ArgumentOutOfRangeException>("expiresAfter", () => schedule.Job<ControlJob>().WithoutOverlapping(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>("expiresAfter", () => schedule.Job<ControlJob>().WithoutOverlapping(TimeSpan.FromTicks(1)));
    }

    [Fact]
    public Task KeepsOneServerLockWhenSyncScheduledJobThrows() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Job(new FlakyJob { Name = "sync-fail", MaxTries = 1 }).EveryMinute().OnOneServer();
        var scheduler = new Scheduler(schedule, harness.Manager(new SyncQueueDriver()));

        var first = Assert.Single(await scheduler.RunAsync(Harness.Token).ConfigureAwait(true));
        Assert.False(first.Dispatched);
        Assert.Equal("dispatch failed", first.Reason);

        var second = Assert.Single(await scheduler.RunAsync(Harness.Token).ConfigureAwait(true));
        Assert.False(second.Dispatched);
        Assert.Equal("another scheduler ran it", second.Reason);
        Assert.Equal(["sync-fail:1", "failed:sync-fail:sync-fail broke"], harness.Journal.Entries);
    });
}
