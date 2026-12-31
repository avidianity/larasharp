using Larasharp.Framework.Testing;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Scheduling;

public sealed class SchedulerWorkTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public async Task RunLogsUnexpectedPruneCancellationAfterDispatch()
    {
        var logger = new RecordingLogger();
        var error = new OperationCanceledException("store timeout");
        var dispatched = false;
        var queue = new QueueManager(new QueueSetup
        {
            Default = "main",
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Atomics = new DelegatingAtomicStore(new SharedAtomicStoreFake(TimeProvider.System))
            {
                OnPrune = _ => dispatched ? throw error : throw new InvalidOperationException("early prune"),
            },
            Failed = new NullFailedJobStore(),
            Logger = logger,
        });
        var schedule = new Schedule();
        schedule.Call("minute", _ =>
        {
            dispatched = true;
            return Task.CompletedTask;
        }).EveryMinute();

        var runs = await new Scheduler(schedule, queue).RunAsync(Token).ConfigureAwait(true);
        Assert.True(Assert.Single(runs).Dispatched);
        Assert.Same(error, Assert.Single(logger.Exceptions));
    }

    [Fact]
    public Task SubMinuteTickSurvivesClockSkewUntilTheStorePrunesIt() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        var job = schedule.Call("tick", _ => Task.CompletedTask).EverySecond().OnOneServer();
        var manager = harness.Manager();
        var locks = new ScheduleLocks(manager, schedule);
        var pass = new SchedulePass(harness.Time.GetUtcNow(), ScheduleTrigger.Due);
        Assert.True((await locks.ClaimTickAsync(job, pass, "fast").ConfigureAwait(true)).Granted);
        harness.Time.Advance(TimeSpan.FromSeconds(150));
        Assert.False((await locks.ClaimTickAsync(job, pass, "slow").ConfigureAwait(true)).Granted);
        harness.Time.Advance(TimeSpan.FromHours(1));
        Assert.Equal(1, await manager.Runtime.Atomics.PruneAsync(Token).ConfigureAwait(true));
    });

    [Fact]
    public Task WorkRunsNextMinuteImmediatelyWhenPassCrossesMinuteBoundary() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 59, TimeSpan.Zero));
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "minute" }).EveryMinute();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var driver = new BoundaryCrossingDriver(harness.Time, stop);
        var scheduler = new Scheduler(schedule, harness.Manager(driver));

        await scheduler.WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

        Assert.Equal(2, driver.Pushes);
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 0, 1, 1, TimeSpan.Zero), harness.Time.GetUtcNow());
    });

    [Fact]
    public Task WorkDoesNotSkipInterveningMinutesWhenSlowTaskCrossesMultipleMinutes() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 2, 0, 0, TimeSpan.Zero));
        var executed = new List<string>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var schedule = new Schedule();
        schedule.Call("slow-0200", _ =>
        {
            executed.Add("02:00");
            harness.Time.Advance(TimeSpan.FromMinutes(5));
            return Task.CompletedTask;
        }).DailyAt("02:00");
        schedule.Call("target-0203", _ =>
        {
            executed.Add("02:03");
            return Task.CompletedTask;
        }).DailyAt("02:03");
        schedule.Call("stop-0205", _ =>
        {
            executed.Add("02:05");
            return stop.CancelAsync();
        }).DailyAt("02:05");

        var scheduler = new Scheduler(schedule, harness.Manager());
        await scheduler.WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

        Assert.Equal(["02:00", "02:03", "02:05"], executed);
    });

    [Theory]
    [InlineData(30, 1)]
    [InlineData(2, 15)]
    public Task RunMinuteWithSubMinutePreservesZeroSecondTickWithoutBursting(int minuteJobSeconds, int subMinuteIntervalSeconds) =>
        Harness.RunAsync(Harness.Memory, async harness =>
        {
            harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
            var subTicks = new List<DateTimeOffset>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

            var schedule = new Schedule();
            schedule.Call("slow-minute", _ =>
            {
                harness.Time.Advance(TimeSpan.FromSeconds(minuteJobSeconds));
                return Task.CompletedTask;
            }).EveryMinute();
            var sub = schedule.Call("sub-minute", _ =>
            {
                subTicks.Add(harness.Time.GetUtcNow());
                return stop.CancelAsync();
            });
            _ = subMinuteIntervalSeconds == 1 ? sub.EverySecond() : sub.EveryFifteenSeconds();

            var scheduler = new Scheduler(schedule, harness.Manager());
            await scheduler.RunAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

            var onlyTick = Assert.Single(subTicks);
            Assert.Equal(new DateTimeOffset(2026, 12, 20, 0, 0, minuteJobSeconds, TimeSpan.Zero), onlyTick);
        });

    [Fact]
    public Task WorkCapsLargeClockJumpsAndSkipsSubMinuteCatchUpForPastMinutes() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var minuteRuns = new List<DateTimeOffset>();
        var subRuns = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);

        var schedule = new Schedule();
        schedule.Call("jump-minute", _ =>
        {
            var now = harness.Time.GetUtcNow();
            minuteRuns.Add(now);
            if (minuteRuns.Count == 1)
                harness.Time.Advance(TimeSpan.FromHours(3));
            else if (minuteRuns.Count >= 3)
                return stop.CancelAsync();
            return Task.CompletedTask;
        }).EveryMinute();
        schedule.Call("sub-second", _ =>
        {
            subRuns++;
            return Task.CompletedTask;
        }).EveryThirtySeconds();

        var scheduler = new Scheduler(schedule, harness.Manager());
        await scheduler.WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

        Assert.Equal(3, minuteRuns.Count);
        // Sub-minute task does not run for caught-up past minutes.
        Assert.Equal(0, subRuns);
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
            Atomics = new SharedAtomicStoreFake(earlyClock),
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
        await work.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal(2, driver.Pushes);
    }

    [Fact]
    public Task WorkCancelsCleanlyBetweenDueJobsAndOnConcurrentFailure() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        harness.Time.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var betweenSchedule = new Schedule();
        betweenSchedule.Job(new RecordJob { Name = "first" }).EveryMinute();
        betweenSchedule.Job(new RecordJob { Name = "second" }).EveryMinute();
        using var betweenStop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var betweenDriver = new CountingDriver(betweenStop, stopAt: 1);
        await new Scheduler(betweenSchedule, harness.Manager(betweenDriver))
            .WorkAsync(betweenStop.Token)
            .WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
        Assert.Equal(1, betweenDriver.Pushes);

        var failSchedule = new Schedule();
        failSchedule.Job(new RecordJob { Name = "failing" }).EveryMinute();
        using var failStop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        await new Scheduler(failSchedule, harness.Manager(new CancelAndThrowPushDriver(failStop)))
            .WorkAsync(failStop.Token)
            .WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);
    });

    [Fact]
    public async Task ReleaseLocksUnlocksServerWhenOverlapUnlockThrows()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var inner = new SharedAtomicStoreFake(clock);
        var atomics = new DelegatingAtomicStore(inner)
        {
            OnUnlock = key => key.StartsWith("schedule-overlap:", StringComparison.Ordinal)
                ? throw new IOException("overlap unlock failed")
                : Task.CompletedTask,
        };
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver { OnPush = _ => throw new IOException("push failed") })],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = clock,
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
        });
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "guarded" }).Named("guarded").EveryMinute().WithoutOverlapping().OnOneServer();

        var runs = await new Scheduler(schedule, queue).RunAsync(Token).ConfigureAwait(true);
        Assert.Single(runs);
        Assert.False(runs[0].Dispatched);
        Assert.True(await inner.LockAsync("schedule:guarded:202612200000", "other", TimeSpan.FromHours(1), Token).ConfigureAwait(true));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WithoutOverlappingRejectsNonPositiveExpiry(int seconds)
    {
        var schedule = new Schedule();
        var job = schedule.Job(new RecordJob { Name = "bad" });
        Assert.Throws<ArgumentOutOfRangeException>("expiresAfter", () => job.WithoutOverlapping(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void DailyAtAcceptsSingleDigitHour()
    {
        var schedule = new Schedule();
        var job = schedule.Job(new RecordJob { Name = "morning" }).DailyAt("9:00");
        Assert.Equal("0 9 * * *", job.Expression.Text);
    }

    [Fact]
    public async Task RunOneSkipsReleaseLocksWhenLockRollsBackWithAbortedTransaction()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        var inner = new SharedAtomicStoreFake(clock);
        var unlockCalls = 0;
        var atomics = new DelegatingAtomicStore(inner)
        {
            OnUnlock = _ =>
            {
                unlockCalls++;
                throw new PostgresException("current transaction is aborted", "ERROR", "ERROR", "25P02");
            },
        };
        var logger = new RecordingLogger();
        var originalError = new PostgresException("check violation", "ERROR", "ERROR", "23514");
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new FakeQueueDriver { OnPush = _ => throw originalError })],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = clock,
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
            Logger = logger,
        })
        {
            LockRollsBackOverride = (_, error) => ReferenceEquals(error, originalError),
        };
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "aborted" }).Named("aborted").EveryMinute().WithoutOverlapping().OnOneServer();

        var runs = await new Scheduler(schedule, queue).RunAsync(Token).ConfigureAwait(true);

        var run = Assert.Single(runs);
        Assert.False(run.Dispatched);
        Assert.Equal("dispatch failed", run.Reason);
        Assert.Equal(0, unlockCalls);
        var logged = Assert.Single(logger.Exceptions);
        var postgres = Assert.IsType<PostgresException>(logged);
        Assert.Equal("23514", postgres.SqlState);
    }

    [Fact]
    public async Task LockRollsBackMatchesOnlySharedPostgresTransaction()
    {
        var clock = new Clock();
        var source = new FakeDbDataSource("central");
        await using var sourceLifetime = source.ConfigureAwait(true);
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new FakePostgresDriver(source) },
            new FakeConnectionOptions("default", Driver: "pgsql"));
        await using var databasesLifetime = databases.ConfigureAwait(true);
        var files = CentralPostgres.CreateFiles(databases);
        await using var filesLifetime = files.ConfigureAwait(true);
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("db", new DatabaseQueueDriver(files, databases))],
            Default = "db",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = clock,
            Atomics = new DatabaseAtomicStore(files, databases, clock),
            Failed = new NullFailedJobStore(),
        });
        var connection = queue.Connection("db");
        var pgError = new PostgresException("boom", "ERROR", "ERROR", "23514");

        Assert.False(queue.LockRollsBack(connection, new InvalidOperationException("not pg")));
        await DatabaseTransaction.RunAsync(databases.CentralConnection().WriteSource, _ =>
        {
            Assert.True(queue.LockRollsBack(connection, pgError));
            Assert.False(queue.LockRollsBack(connection, new InvalidOperationException("not pg")));
            return Task.CompletedTask;
        }, Token).ConfigureAwait(true);
    }

    private sealed class FakePostgresDriver(FakeDbDataSource source)
        : DelegatingDatabaseDriver(new FakeDbDataSource.FakeDriver((_, _) => source), "pgsql")
    {
        public override bool FailedStatementAbortsTransaction => true;
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<Exception> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null)
                Exceptions.Add(exception);
        }
    }

    private sealed class BoundaryCrossingDriver(Clock clock, CancellationTokenSource stop) : NullQueueDriver
    {
        public int Pushes { get; private set; }

        public override Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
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

        public override Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken) =>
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

    private sealed class CancelAndThrowPushDriver(CancellationTokenSource stop) : NullQueueDriver
    {
        public override async Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            throw new IOException("push failed during shutdown");
        }
    }

    [Fact]
    public async Task WorkDoesNotExitOnOldInterruptAfterTransientStartupReadFailure()
    {
        var clock = new Clock();
        var started = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        clock.Freeze(started);
        var inner = new SharedAtomicStoreFake(clock);
        var oldInterruptMs = started.AddMinutes(-5).ToUnixTimeMilliseconds();
        await inner.SetAsync(ScheduleObservability.InterruptKey, oldInterruptMs, TimeSpan.FromHours(24), Token).ConfigureAwait(true);

        var attempts = 0;
        var atomics = new DelegatingAtomicStore(inner)
        {
            OnGet = key =>
            {
                if (key == ScheduleObservability.InterruptKey && Interlocked.Increment(ref attempts) == 1)
                    throw new InvalidOperationException("transient read failure");
                return inner.GetAsync(key, Token);
            },
        };
        var queue = new QueueManager(new QueueSetup
        {
            Default = "main",
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
            Time = clock,
            Logger = new RecordingLogger(),
        });
        var ran = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var schedule = new Schedule();
        schedule.Call("minute-task", _ =>
        {
            ran++;
            return stop.CancelAsync();
        }).EveryMinute();

        await new Scheduler(schedule, queue).WorkAsync(stop.Token).WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
        Assert.Equal(1, ran);
    }
}
