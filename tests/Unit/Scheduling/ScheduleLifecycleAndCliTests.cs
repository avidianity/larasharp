using Larasharp.Framework.Testing;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Commands;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Scheduling.Events;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class ScheduleLifecycleAndCliTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public async Task HooksAndObserversRunInOrderAndIsolateHookAndObserverErrors()
    {
        var trace = new List<string>();
        var observer = new RecordingScheduleObserver(trace);
        var services = new ServiceCollection()
            .AddSingleton<IScheduleObserver>(observer)
            .AddSingleton<IScheduleObserver>(new MinimalScheduleObserver())
            .AddSingleton<IScheduleObserver>(new ThrowingScheduleObserver())
            .BuildServiceProvider();
        await using (services.ConfigureAwait(true))
        {
            var clock = new Clock();
            clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
            var queue = BuildQueue(clock, new NullQueueDriver(), new SharedAtomicStoreFake(clock), services);

            var schedule = new Schedule();
            schedule.Call("ok-call", _ => { trace.Add("call:ok"); return Task.CompletedTask; })
                .Before(() => trace.Add("before:ok"))
                .OnSuccess(() => trace.Add("success:ok"))
                .OnSuccess(() => throw new InvalidOperationException("ignored success hook"))
                .Then(() => trace.Add("after:ok"))
                .After(() => throw new InvalidOperationException("ignored after hook"));

            schedule.Call("fail-call", _ => throw new InvalidOperationException("boom"))
                .Before(() => trace.Add("before:fail"))
                .OnSuccess(() => trace.Add("unexpected-success"))
                .OnFailure(ex => trace.Add($"failure:{ex.Message}"))
                .OnFailure(_ => throw new InvalidOperationException("ignored failure hook"))
                .Then((_, _) => { trace.Add("after:fail"); return Task.CompletedTask; });

            schedule.Job(new RecordJob { Name = "queued" })
                .Named("queued-job")
                .Before(() => trace.Add("before:queued"))
                .OnSuccess(() => trace.Add("success:queued"))
                .After(() => trace.Add("after:queued"));

            schedule.Call("skipped-call", _ => Task.CompletedTask)
                .Skip(() => true);

            var runs = await new Scheduler(schedule, queue).RunAsync(Token).ConfigureAwait(true);
            Assert.Equal(4, runs.Count);
            Assert.True(runs[0].Dispatched);
            Assert.False(runs[1].Dispatched);
            Assert.True(runs[2].Dispatched);
            Assert.False(runs[3].Dispatched);

            Assert.Equal(
                [
                    "obs:start:ok-call", "before:ok", "call:ok", "success:ok", "after:ok", "obs:finish:ok-call",
                    "obs:start:fail-call", "before:fail", "failure:boom", "after:fail", "obs:fail:fail-call:boom",
                    "obs:start:queued-job", "before:queued", "success:queued", "after:queued", "obs:finish:queued-job",
                    "obs:skip:skipped-call:skipped by filter",
                ],
                trace);
        }
    }

    [Fact]
    public async Task SubMinuteRunAndWorkRespectSecondIntervalsOneServerAndInterrupt()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var atomics = new SharedAtomicStoreFake(clock);
        var queue = BuildQueue(clock, new NullQueueDriver(), atomics);

        var minuteTicks = new List<DateTimeOffset>();
        var subTicks = new List<DateTimeOffset>();
        var schedule = new Schedule();
        schedule.Call("minute-task", _ => { minuteTicks.Add(clock.GetUtcNow()); return Task.CompletedTask; }).EveryMinute();
        schedule.Call("sub-task", _ => { subTicks.Add(clock.GetUtcNow()); return Task.CompletedTask; }).EveryTwentySeconds().OnOneServer();

        var scheduler = new Scheduler(schedule, queue);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 12, 0, 20, TimeSpan.Zero), schedule.Jobs[1].NextDue(clock.GetUtcNow()));
        Assert.Equal("* * * * * (every 20s)", scheduler.List()[1].Expression);

        var runTask = scheduler.RunAsync(Token);
        Assert.Single(minuteTicks);
        Assert.Single(subTicks);

        // Concurrent scheduler at the same second (:00) cannot re-run sub-task because of per-second OnOneServer lock.
        var competing = await new Scheduler(schedule, queue).TestAsync("sub-task", Token).ConfigureAwait(true);
        var refused = Assert.Single(competing!);
        Assert.Equal("another scheduler ran it", refused.Reason);

        clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(2, subTicks.Count);

        clock.Advance(TimeSpan.FromSeconds(20));
        var runs = await runTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal(4, runs.Count);
        Assert.Single(minuteTicks);
        Assert.Equal([0, 20, 40], subTicks.Select(t => t.Second).ToArray());

        // Interrupt stops a sub-minute WorkAsync loop cleanly after first tick.
        subTicks.Clear();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 1, 0, TimeSpan.Zero));
        var workSchedule = new Schedule();
        workSchedule.Call("sub-work", async token =>
        {
            subTicks.Add(clock.GetUtcNow());
            if (subTicks.Count == 1)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                await new Scheduler(workSchedule, queue).InterruptAsync(token).ConfigureAwait(false);
            }
        }).EveryThirtySeconds();
        var workScheduler = new Scheduler(workSchedule, queue);
        var workTask = workScheduler.WorkAsync(Token);
        clock.Advance(TimeSpan.FromSeconds(29));
        await workTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Single(subTicks);
    }

    [Fact]
    public async Task ScheduleCliCommandsCoverListTestAndInterruptPaths()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero));
        var queue = BuildQueue(clock, new NullQueueDriver(), new SharedAtomicStoreFake(clock));

        var emptyScheduler = new Scheduler(new Schedule(), queue);
        using (var outEmpty = new StringWriter())
        using (var errEmpty = new StringWriter())
        {
            Assert.Equal(1, await ScheduleCommands.TestAsync(emptyScheduler, null, outEmpty, errEmpty, Token).ConfigureAwait(true));
            Assert.Contains("No scheduled jobs", errEmpty.ToString(), StringComparison.Ordinal);
        }

        var single = new Schedule();
        var ran = 0;
        single.Call("solo", _ => { ran++; return Task.CompletedTask; }).DailyAt("23:00").Description("Nightly solo");
        var singleScheduler = new Scheduler(single, queue);
        using (var outSolo = new StringWriter())
        using (var errSolo = new StringWriter())
        {
            Assert.Equal(0, await ScheduleCommands.TestAsync(singleScheduler, null, outSolo, errSolo, Token).ConfigureAwait(true));
            Assert.Equal(1, ran);
            Assert.Contains("Dispatched solo.", outSolo.ToString(), StringComparison.Ordinal);
        }

        var multi = new Schedule();
        multi.Call("later", _ => Task.CompletedTask).DailyAt("22:00").Description("Later task");
        multi.Call("sooner", _ => Task.CompletedTask).DailyAt("11:00");
        multi.Call("impossible", _ => Task.CompletedTask).Cron("0 0 31 2 *");
        multi.Call("broken", _ => throw new InvalidOperationException("nope")).DailyAt("23:00");
        var multiScheduler = new Scheduler(multi, queue);

        using var listOut = new StringWriter();
        using var listErr = new StringWriter();
        Assert.Equal(0, await ScheduleCommands.ListAsync(multiScheduler, sortByNext: true, "America/New_York", listOut, listErr, Token).ConfigureAwait(true));
        var lines = listOut.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Contains("\tsooner\t", lines[0], StringComparison.Ordinal);
        Assert.Contains("-05:00", lines[0], StringComparison.Ordinal);
        Assert.Contains("Later task", lines[1], StringComparison.Ordinal);
        Assert.Contains("\tnever", lines[3], StringComparison.Ordinal);

        using var badTzErr = new StringWriter();
        Assert.Equal(1, await ScheduleCommands.ListAsync(multiScheduler, false, "Invalid/Zone_XYZ", TextWriter.Null, badTzErr, Token).ConfigureAwait(true));
        Assert.Contains("Unknown time zone", badTzErr.ToString(), StringComparison.Ordinal);

        using var ambigErr = new StringWriter();
        Assert.Equal(1, await ScheduleCommands.TestAsync(multiScheduler, null, TextWriter.Null, ambigErr, Token).ConfigureAwait(true));
        Assert.Contains("Specify --name", ambigErr.ToString(), StringComparison.Ordinal);

        using var missingErr = new StringWriter();
        Assert.Equal(1, await ScheduleCommands.TestAsync(multiScheduler, "ghost", TextWriter.Null, missingErr, Token).ConfigureAwait(true));
        Assert.Contains("Unable to find", missingErr.ToString(), StringComparison.Ordinal);

        using var failOut = new StringWriter();
        Assert.Equal(1, await ScheduleCommands.TestAsync(multiScheduler, "broken", TextWriter.Null, failOut, Token).ConfigureAwait(true));
        Assert.Contains("Scheduled task broken failed.", failOut.ToString(), StringComparison.Ordinal);

        using var intOut = new StringWriter();
        Assert.Equal(0, await ScheduleCommands.InterruptAsync(multiScheduler, intOut, Token).ConfigureAwait(true));
        Assert.Contains("Broadcasting schedule interrupt signal.", intOut.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SameMillisecondInterruptIsMonotonicAndSubMinuteTicksSurviveTimerJitter()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var atomics = new SharedAtomicStoreFake(clock);
        var queue = BuildQueue(clock, new NullQueueDriver(), atomics);

        // Two interrupts at the exact same millisecond strictly advance the stored stamp.
        var schedule = new Schedule();
        var scheduler = new Scheduler(schedule, queue);
        await scheduler.InterruptAsync(Token).ConfigureAwait(true);
        var firstStamp = await atomics.GetAsync("schedule:interrupt", Token).ConfigureAwait(true);
        await scheduler.InterruptAsync(Token).ConfigureAwait(true);
        var secondStamp = await atomics.GetAsync("schedule:interrupt", Token).ConfigureAwait(true);
        Assert.NotNull(firstStamp);
        Assert.NotNull(secondStamp);
        Assert.True(secondStamp > firstStamp);

        // Sub-minute ticks still fire when timer jitter wakes 1s late (e.g. :11 instead of :10).
        var observedTicks = new List<int>();
        var jitterSchedule = new Schedule();
        jitterSchedule.Call("every-20", _ => Task.CompletedTask).EveryTwentySeconds();
        var jitterScheduler = new Scheduler(jitterSchedule, queue);
        var runTask = jitterScheduler.RunAsync(Token);

        // Wake 2s late for the :20 tick (:22) and 1s late for the :40 tick (:41).
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 22, TimeSpan.Zero));
        clock.Advance(TimeSpan.FromSeconds(20));
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 41, TimeSpan.Zero));
        clock.Advance(TimeSpan.FromSeconds(20));

        var runs = await runTask.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        observedTicks.AddRange(runs.Select(run => run.Minute.Second));
        Assert.Equal([0, 20, 40], observedTicks);
    }

    private static QueueManager BuildQueue(Clock clock, IQueueDriver driver, IAtomicStore atomics, IServiceProvider? services = null) =>
        new(new QueueSetup
        {
            Connections = [new QueueConnection("main", driver)],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = clock,
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
            Services = services,
        });

    private sealed class RecordingScheduleObserver(List<string> trace) : IScheduleObserver
    {
        public Task OnTaskStartingAsync(ScheduledTaskStartingEvent starting, CancellationToken cancellationToken)
        {
            trace.Add($"obs:start:{starting.Name}");
            return Task.CompletedTask;
        }

        public Task OnTaskFinishedAsync(ScheduledTaskFinishedEvent finished, CancellationToken cancellationToken)
        {
            trace.Add($"obs:finish:{finished.Name}");
            return Task.CompletedTask;
        }

        public Task OnTaskSkippedAsync(ScheduledTaskSkippedEvent skipped, CancellationToken cancellationToken)
        {
            trace.Add($"obs:skip:{skipped.Name}:{skipped.Reason}");
            return Task.CompletedTask;
        }

        public Task OnTaskFailedAsync(ScheduledTaskFailedEvent failed, CancellationToken cancellationToken)
        {
            trace.Add($"obs:fail:{failed.Name}:{failed.Exception.Message}");
            return Task.CompletedTask;
        }
    }

    private sealed class MinimalScheduleObserver : IScheduleObserver;

    private sealed class ThrowingScheduleObserver : IScheduleObserver
    {
        public Task OnTaskStartingAsync(ScheduledTaskStartingEvent starting, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("observer error");
    }
}
