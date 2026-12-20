using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Scheduling;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class ScheduleTests
{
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
