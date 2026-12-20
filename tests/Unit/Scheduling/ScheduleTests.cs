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
}
