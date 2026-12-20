using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class SchedulerWorkTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task WorkRunsNextMinuteImmediatelyWhenPassCrossesMinuteBoundary() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 59, TimeSpan.Zero));
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "minute" }).EveryMinute();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var driver = new BoundaryCrossingDriver(harness.Time, stop);
        var scheduler = new Scheduler(schedule, harness.Manager(driver));

        await scheduler.WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);

        Assert.Equal(2, driver.Pushes);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 0, 1, 1, TimeSpan.Zero), harness.Time.GetUtcNow());
    });

    [Fact]
    public async Task WorkDoesNotDoubleRunWhenDelayWakesSlightlyEarly()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var earlyClock = new EarlyWakeClock(clock, TimeSpan.FromMilliseconds(10));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var driver = new CountingDriver(stop, stopAt: 2);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = earlyClock,
            Atomics = new MemoryAtomicStore(earlyClock),
            Failed = new NullFailedJobStore(),
        });
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "minute" }).EveryMinute();
        var scheduler = new Scheduler(schedule, queue);

        var work = scheduler.WorkAsync(stop.Token);
        Assert.Equal(1, driver.Pushes);

        clock.Advance(TimeSpan.FromMinutes(1) - TimeSpan.FromMilliseconds(10));
        Assert.Equal(1, driver.Pushes);

        clock.Advance(TimeSpan.FromMilliseconds(10));
        await work.WaitAsync(TimeSpan.FromSeconds(2), Token).ConfigureAwait(true);
        Assert.Equal(2, driver.Pushes);
    }

    private sealed class BoundaryCrossingDriver(Clock clock, CancellationTokenSource stop) : NullQueueDriver
    {
        public int Pushes { get; private set; }

        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            if (++Pushes == 1)
            {
                clock.Advance(TimeSpan.FromSeconds(2));
                return Task.CompletedTask;
            }
            return stop.CancelAsync();
        }
    }

    private sealed class CountingDriver(CancellationTokenSource stop, int stopAt) : NullQueueDriver
    {
        public int Pushes { get; private set; }

        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            ++Pushes >= stopAt ? stop.CancelAsync() : Task.CompletedTask;
    }

    private sealed class EarlyWakeClock(Clock inner, TimeSpan earlyBy) : TimeProvider
    {
        private bool wokeEarly;

        public override DateTimeOffset GetUtcNow() => inner.GetUtcNow();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (!wokeEarly && dueTime > earlyBy)
            {
                wokeEarly = true;
                return inner.CreateTimer(callback, state, dueTime - earlyBy, period);
            }
            return inner.CreateTimer(callback, state, dueTime, period);
        }
    }
}
