using Larasharp.Framework.Foundation;
using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class SchedulingOverhaulTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public void NamedAndTimezoneAndCallAndCommandValidateArguments()
    {
        var schedule = new Schedule();
        var entry = schedule.Job<ControlJob>();
        Assert.Throws<ArgumentException>("name", () => entry.Named(""));
        Assert.Throws<ArgumentException>("name", () => entry.Named("   "));
        Assert.Equal("trimmed", entry.Named("  trimmed  ").Name);

        Assert.Throws<ArgumentException>("timeZoneId", () => entry.Timezone(" "));
        Assert.Throws<ArgumentNullException>("timeZone", () => entry.Timezone((TimeZoneInfo)null!));
        Assert.Throws<ArgumentException>("name", () => schedule.Call(" ", _ => Task.CompletedTask));
        Assert.Throws<ArgumentException>("command", () => schedule.Command(" "));

        Assert.Throws<ArgumentException>("commandTypes", () => new ConsoleCommandRunner([typeof(string)]));
        Assert.Throws<ArgumentException>("commandTypes", () => new ConsoleCommandRunner([typeof(ScheduledPingCommand), typeof(ScheduledPingCommand)]));
    }

    [Fact]
    public void CronExpressionEvaluatesInConfiguredTimeZoneAcrossDst()
    {
        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var dailyNine = CronExpression.Parse("0 9 * * *");

        // January is EST (UTC-5): 09:00 NY == 14:00 UTC.
        var winterUtc = new DateTimeOffset(2026, 1, 15, 14, 0, 0, TimeSpan.Zero);
        Assert.True(dailyNine.IsDue(winterUtc, ny));
        Assert.False(dailyNine.IsDue(winterUtc.AddHours(-1), ny));
        Assert.Equal(winterUtc, dailyNine.Next(winterUtc.AddHours(-2), ny));

        // July is EDT (UTC-4): 09:00 NY == 13:00 UTC.
        var summerUtc = new DateTimeOffset(2026, 7, 15, 13, 0, 0, TimeSpan.Zero);
        Assert.True(dailyNine.IsDue(summerUtc, ny));
        Assert.Equal(summerUtc, dailyNine.Next(summerUtc.AddHours(-2), ny));

        // Crossing DST spring-forward on 2026-03-08 (EST -> EDT): 09:00 NY moves from 14:00 UTC to 13:00 UTC.
        var beforeDst = new DateTimeOffset(2026, 3, 7, 15, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 13, 0, 0, TimeSpan.Zero), dailyNine.Next(beforeDst, ny));

        // Non-matching day skip in non-UTC timezone and impossible date return null cleanly.
        var mondayNine = CronExpression.Parse("0 9 * * 1");
        Assert.Equal(new DateTimeOffset(2026, 1, 19, 14, 0, 0, TimeSpan.Zero), mondayNine.Next(winterUtc, ny));
        Assert.Null(CronExpression.Parse("0 0 30 2 *").Next(winterUtc, ny));
    }

    [Fact]
    public Task TimezoneAndWhenSkipFiltersControlListingExecutionAndLocks() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var ny = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        harness.Time.Freeze(new DateTimeOffset(2026, 1, 15, 14, 0, 0, TimeSpan.Zero));
        var allow = false;
        var skip = true;
        var calls = 0;

        var schedule = new Schedule();
        schedule.Call("ny-filtered", _ => { calls++; return Task.CompletedTask; })
            .DailyAt("09:00")
            .Timezone("America/New_York")
            .When(() => allow)
            .Skip(() => skip)
            .OnOneServer();

        var scheduler = new Scheduler(schedule, harness.Manager());
        var listed = Assert.Single(scheduler.List());
        Assert.Equal(new DateTimeOffset(2026, 1, 16, 14, 0, 0, TimeSpan.Zero), listed.Next);
        Assert.Equal(ny.Id, schedule.Jobs[0].Zone.Id);

        // Filtered out before claiming OneServer lock.
        var skippedRun = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.False(skippedRun.Dispatched);
        Assert.Equal("skipped by filter", skippedRun.Reason);
        Assert.Equal(0, calls);

        // Enabling When while Skip is still true still skips.
        allow = true;
        Assert.Equal("skipped by filter", Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Reason);

        // Clearing Skip lets it run in the exact same minute because OneServer was not consumed while skipped.
        skip = false;
        var executed = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.True(executed.Dispatched);
        Assert.Equal(1, calls);
        Assert.Equal("another scheduler ran it", Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Reason);
    });

    [Fact]
    public async Task CallRespectsOverlapAndOneServerLocksAndCommandRunsViaConsoleRunner()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var log = new List<string>();
        var services = new ServiceCollection();
        services.AddSingleton(log);
        services.AddScoped(sp => new ScheduledPingCommand(sp.GetRequiredService<List<string>>()));
        services.AddSingleton(new ConsoleCommandRunner([typeof(ScheduledPingCommand)]));
        services.AddSingleton<IScheduledCommandRunner, ScheduledCommandRunner>();
        await using var provider = services.BuildServiceProvider();

        var atomics = MemoryAtomicStore.ForTests(clock);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = new JobRegistry(),
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = provider,
            RunInScope = async action =>
            {
                var scope = provider.CreateAsyncScope();
                await using (scope.ConfigureAwait(false))
                {
                    var scoped = new QueueManager(new QueueSetup
                    {
                        Connections = [new QueueConnection("main", new NullQueueDriver())],
                        Default = "main",
                        Registry = new JobRegistry(),
                        Atomics = atomics,
                        Failed = new NullFailedJobStore(),
                        Time = clock,
                        Services = scope.ServiceProvider,
                    });
                    await action(scoped).ConfigureAwait(false);
                }
            },
        });

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var schedule = new Schedule();
        schedule.Call("inline-slow", async (sp, token) =>
        {
            sp!.GetRequiredService<List<string>>().Add("call-start");
            started.TrySetResult();
            await gate.Task.WaitAsync(token).ConfigureAwait(false);
        }).EveryMinute().WithoutOverlapping().OnOneServer();
        schedule.Command("app:ping", "hello", "--times=2").EveryMinute();
        schedule.Command("app:missing").EveryMinute();

        var scheduler = new Scheduler(schedule, queue);
        var firstPass = scheduler.RunAsync(Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(60), Token);

        // Second pass while inline-slow is running sees OneServer on same minute, and WithoutOverlapping on next minute.
        var concurrent = await scheduler.RunAsync(Token);
        Assert.Equal("another scheduler ran it", concurrent[0].Reason);

        clock.Advance(TimeSpan.FromMinutes(1));
        var nextMinute = await scheduler.RunAsync(Token);
        Assert.Equal("previous run still going", nextMinute[0].Reason);

        // Complete first pass; overlap lock is released and third minute runs again.
        gate.SetResult();
        var completed = await firstPass.WaitAsync(TimeSpan.FromSeconds(60), Token);
        Assert.True(completed[0].Dispatched);
        Assert.True(completed[1].Dispatched);
        Assert.False(completed[2].Dispatched);
        Assert.Equal("dispatch failed", completed[2].Reason);
        Assert.Contains("ping:hello:2", log);

        clock.Advance(TimeSpan.FromMinutes(1));
        var afterRelease = await scheduler.RunAsync(Token);
        Assert.True(afterRelease[0].Dispatched);
    }

    [Fact]
    public Task CommandWithoutRegisteredRunnerReportsDispatchFailed() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Command("app:ping").EveryMinute();
        var run = Assert.Single(await new Scheduler(schedule, harness.Manager()).RunAsync(Token).ConfigureAwait(true));
        Assert.False(run.Dispatched);
        Assert.Equal("dispatch failed", run.Reason);
    });

    [Fact]
    public async Task ScheduledCommandPropagatesNonZeroExitCodeAsFailureToScheduler()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var failures = new List<string>();
        var successes = 0;
        var services = new ServiceCollection();
        services.AddScoped(_ => new NonZeroScheduledCommand());
        services.AddSingleton(new ConsoleCommandRunner([typeof(NonZeroScheduledCommand)]));
        services.AddSingleton<IScheduledCommandRunner, ScheduledCommandRunner>();
        await using var provider = services.BuildServiceProvider();

        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = new JobRegistry(),
            Atomics = MemoryAtomicStore.ForTests(clock),
            Failed = new NullFailedJobStore(),
            Time = clock,
            Services = provider,
        });

        var schedule = new Schedule();
        schedule.Command("app:exit-nonzero", "--code=1", "--msg=bad-state")
            .EveryMinute()
            .OnSuccess(() => successes++)
            .OnFailure(ex => failures.Add(ex.Message));
        schedule.Command("app:exit-nonzero", "--code=2")
            .EveryMinute()
            .OnSuccess(() => successes++)
            .OnFailure(ex => failures.Add(ex.Message));

        var runs = await new Scheduler(schedule, queue).RunAsync(Token);

        Assert.Equal(2, runs.Count);
        Assert.All(runs, run =>
        {
            Assert.False(run.Dispatched);
            Assert.Equal("dispatch failed", run.Reason);
        });
        Assert.Equal(0, successes);
        Assert.Equal(2, failures.Count);
        Assert.Contains("code 1", failures[0], StringComparison.Ordinal);
        Assert.Contains("bad-state", failures[0], StringComparison.Ordinal);
        Assert.Contains("code 2", failures[1], StringComparison.Ordinal);
    }

    [CommandSignature("app:exit-nonzero {--code=1} {--msg=}", "Returns a non-zero exit code.")]
    private sealed class NonZeroScheduledCommand : ConsoleCommand
    {
        public override Task<int> ExecuteAsync(ConsoleContext context)
        {
            if (context.Option("msg") is { Length: > 0 } message)
                context.Output.Error(message);
            var code = int.TryParse(context.Option("code"), System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                ? parsed
                : CommandExitCodes.Failure;
            return Task.FromResult(code);
        }
    }

    [CommandSignature("app:ping {target} {--times=1}", "Ping test command.")]
    private sealed class ScheduledPingCommand(List<string> log) : ICommand
    {
        public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken)
        {
            log.Add($"ping:{arguments.Get("target")}:{arguments.Get("times")}");
            return Task.CompletedTask;
        }
    }
}
