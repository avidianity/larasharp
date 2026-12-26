using Larasharp.Framework.Database;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Scheduling;
using Larasharp.Framework.Scheduling.Commands;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Scheduling;

public sealed class SchedulerTests
{
    private static CancellationToken Token => Harness.Token;

    [Theory]
    [InlineData("*/15 * * * *", "2026-12-20T10:15:00Z", true)]
    [InlineData("*/15 * * * *", "2026-12-20T10:16:00Z", false)]
    [InlineData("0 9-17/4 * * *", "2026-12-20T13:00:00Z", true)]
    [InlineData("0 9-17/4 * * *", "2026-12-20T15:00:00Z", false)]
    [InlineData("*/61 * * * *", "2026-01-01T00:00:00Z", false)]
    [InlineData("*/61 * * * *", "2026-01-01T00:01:00Z", true)]
    [InlineData("1-30/2147483647 * * * *", "2026-01-01T00:07:00Z", true)]
    [InlineData("0 0 */32 * *", "2026-01-02T00:00:00Z", true)]
    [InlineData("30 2 1,15 * *", "2026-12-15T02:30:00Z", true)]
    [InlineData("0 0 * * 7", "2026-12-20T00:00:00Z", true)]
    [InlineData("0 0 13 * 5", "2026-12-18T00:00:00Z", true)]
    [InlineData("0 0 13 * 5", "2026-12-13T00:00:00Z", true)]
    [InlineData("0 0 13 * 5", "2026-12-14T00:00:00Z", false)]
    [InlineData("0 12 * * *", "2026-12-20T14:00:00+02:00", true)]
    public void MatchesCronFieldsInUtc(string expression, string time, bool due) =>
        Assert.Equal(due, CronExpression.Parse(expression).IsDue(DateTimeOffset.Parse(time, System.Globalization.CultureInfo.InvariantCulture)));

    [Theory]
    [InlineData("* * * *")]
    [InlineData("60 * * * *")]
    [InlineData("* * 0 * *")]
    [InlineData("*/0 * * * *")]
    [InlineData("a * * * *")]
    public void RejectsInvalidExpressions(string expression) =>
        Assert.Throws<FormatException>(() => CronExpression.Parse(expression));

    [Theory]
    [InlineData("5/1 * * * *")]
    [InlineData("5/15 * * * *")]
    [InlineData("0 1,9/2 * * *")]
    public void RejectsStepsOnSingleNumbersWhenScheduling(string expression)
    {
        var job = new Schedule().Job(new RecordJob { Name = "invalid" });
        Assert.Throws<FormatException>(() => job.Cron(expression));
    }

    [Fact]
    public Task DispatchesDueJobsThroughConsecutiveMinutes() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var fake = new QueueFake(JobDiscovery.Discover(typeof(Harness).Assembly));
        var queue = harness.Manager(fake);
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "five" }).EveryFiveMinutes();
        schedule.Job(new RecordJob { Name = "nightly" }).DailyAt("02:00").Named("nightly");
        var scheduler = new Scheduler(schedule, queue);
        for (var minute = 0; minute <= 130; minute++)
        {
            await scheduler.RunAsync(Token).ConfigureAwait(true);
            harness.Time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.Equal(27, fake.Pushed<RecordJob>(job => job.Name == "five").Count);
        Assert.Single(fake.Pushed<RecordJob>(job => job.Name == "nightly"));
        using var output = new StringWriter();
        Assert.Equal(0, await ScheduleCommands.ListAsync(scheduler, sortByNext: false, timeZoneId: null, output, TextWriter.Null, Token).ConfigureAwait(true));
        Assert.Contains("0 2 * * *\tnightly\t2026-12-21 02:00:00Z", output.ToString(), StringComparison.Ordinal);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task LetsOneOfTwoRacingSchedulersDispatch() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "once" }).EveryMinute().OnOneServer();
        var runs = await Task.WhenAll(
            new Scheduler(schedule, queue).RunAsync(Token),
            new Scheduler(schedule, harness.Manager()).RunAsync(Token)).ConfigureAwait(true);
        Assert.Equal(1, runs.SelectMany(run => run).Count(run => run.Dispatched));
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        using var output = new StringWriter();
        Assert.Equal(0, await ScheduleCommands.RunAsync(new Scheduler(schedule, queue), output, Token).ConfigureAwait(true));
        Assert.Contains("Dispatched", output.ToString(), StringComparison.Ordinal);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task SkipsARunWhileThePreviousJobIsUnfinished() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var scheduler = new Scheduler(Overlapping(), queue);
        var worker = new Worker(queue, new WorkerOptions());
        Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
        Assert.Equal([JobOutcome.Released], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var skipped = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("previous run still going", skipped.Reason);
        Assert.Equal([JobOutcome.Failed], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
    });

    private static Schedule Overlapping()
    {
        var schedule = new Schedule();
        schedule.Job(new FlakyJob { Name = "sync", MaxTries = 2, Delays = [0] }).WithoutOverlapping();
        return schedule;
    }

    [Fact]
    public Task ContinuesAfterPushFailure() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Job(new UniqueJob { Key = "first" }).WithoutOverlapping();
        schedule.Job(new RecordJob { Name = "later" }).EveryMinute();
        var scheduler = new Scheduler(schedule, harness.Manager(new ThrowOnceDriver()));
        using var shutdown = new CancellationTokenSource();
        await shutdown.CancelAsync().ConfigureAwait(true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scheduler.RunAsync(shutdown.Token)).ConfigureAwait(true);
        var runs = await scheduler.RunAsync(Token).ConfigureAwait(true);
        Assert.False(runs[0].Dispatched);
        Assert.True(runs[1].Dispatched);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.All(await scheduler.RunAsync(Token).ConfigureAwait(true), run => Assert.True(run.Dispatched));
    });

    private sealed class ThrowOnceDriver : NullQueueDriver
    {
        private int pushes;

        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken) =>
            ++pushes == 1 ? throw new InvalidOperationException("push failed") : Task.CompletedTask;
    }

    [Fact]
    public Task WorkUsesTheApplicationClockAndStopsDuringSleep() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "minute" }).EveryMinute();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var driver = new MinuteDriver(stop);
        var scheduler = new Scheduler(schedule, harness.Manager(driver));
        var work = scheduler.WorkAsync(stop.Token);
        Assert.Equal(1, driver.Pushes);
        harness.Time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(1, driver.Pushes);
        harness.Time.Advance(TimeSpan.FromSeconds(1));
        await work.WaitAsync(TimeSpan.FromSeconds(5), Token).ConfigureAwait(true);
        Assert.Equal(2, driver.Pushes);
    });

    private sealed class MinuteDriver(CancellationTokenSource stop) : NullQueueDriver
    {
        public int Pushes { get; private set; }

        public override Task PushAsync(JobPayload payload, DateTimeOffset availableAt, CancellationToken cancellationToken)
        {
            if (++Pushes == 2)
                return stop.CancelAsync();
            return Task.CompletedTask;
        }
    }

    [Fact]
    public Task ReleasesOneServerAndOverlapLocksWhenDispatchFailsOrSkips() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var schedule = new Schedule();
        schedule.Job(new UniqueJob { Key = "same-minute" }).WithoutOverlapping().OnOneServer();
        var driver = new ThrowOnceDriver();
        var scheduler = new Scheduler(schedule, harness.Manager(driver));

        var failed = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("dispatch failed", failed.Reason);

        var recovered = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.True(recovered.Dispatched);

        var blocked = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("another scheduler ran it", blocked.Reason);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var overlapping = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("previous run still going", overlapping.Reason);
        var secondServer = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("another scheduler ran it", secondServer.Reason);

        using var clearOutput = new StringWriter();
        Assert.Equal(0, await ScheduleCommands.ClearCacheAsync(scheduler, clearOutput, Token).ConfigureAwait(true));
        Assert.Contains("Cleared overlap lock for", clearOutput.ToString(), StringComparison.Ordinal);

        harness.Time.Advance(TimeSpan.FromMinutes(1));
        var pending = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("unique job pending", pending.Reason);

        using var emptyOutput = new StringWriter();
        var plain = new Schedule();
        plain.Job(new RecordJob { Name = "plain" }).EveryMinute();
        Assert.Equal(0, await ScheduleCommands.ClearCacheAsync(new Scheduler(plain, harness.Manager()), emptyOutput, Token).ConfigureAwait(true));
        Assert.Contains("No scheduled overlap locks configured.", emptyOutput.ToString(), StringComparison.Ordinal);
    });

    [Fact]
    public Task ReleasesOneServerLockWhenOverlapLockThrows() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var atomics = new ThrowSecondLockStore(harness.CreateAtomics());
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("main", new NullQueueDriver())],
            Default = "main",
            Registry = JobDiscovery.Discover(typeof(Harness).Assembly),
            Time = harness.Time,
            Atomics = atomics,
            Failed = new NullFailedJobStore(),
        });
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "fragile" }).WithoutOverlapping().OnOneServer();
        var scheduler = new Scheduler(schedule, queue);

        var first = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.Equal("dispatch failed", first.Reason);
        var retry = Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true));
        Assert.True(retry.Dispatched);
    });

    [Trait("Category", "Integration")]
    [Theory]
    [MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task ClearsStuckOverlapLocksOnDurableStores(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var schedule = new Schedule();
        schedule.Job(new RecordJob { Name = "stuck" }).WithoutOverlapping();
        var scheduler = new Scheduler(schedule, queue);

        Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
        harness.Time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal("previous run still going", Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Reason);

        var cleared = await scheduler.ClearLocksAsync(Token).ConfigureAwait(true);
        Assert.Single(cleared);
        Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task ReleasesOverlapLockWhenTransactionRollsBackOrDeferredPushRejects() =>
        VerifyDeferredLockReleaseAsync(oneServer: false);

    [Trait("Category", "Integration")]
    [Fact]
    public Task ReleasesOneServerLockWhenTransactionRollsBackOrDeferredPushRejects() =>
        VerifyDeferredLockReleaseAsync(oneServer: true);

    private static Task VerifyDeferredLockReleaseAsync(bool oneServer) => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var schedule = new Schedule();
        var scheduled = schedule.Job(new UniqueJob { Key = $"tx-lock-{oneServer}" }, new DispatchOptions { AfterCommit = true }).WithoutOverlapping();
        if (oneServer)
            scheduled.OnOneServer();
        var scheduler = new Scheduler(schedule, queue);

        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
            throw new InvalidOperationException("rollback");
        }, Token)).ConfigureAwait(true);

        Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
        await scheduler.ClearLocksAsync(Token).ConfigureAwait(true);

        if (oneServer)
            harness.Time.Advance(TimeSpan.FromMinutes(1));
        await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            Assert.True(Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Dispatched);
        }, Token).ConfigureAwait(true);
        Assert.Equal("unique job pending", Assert.Single(await scheduler.RunAsync(Token).ConfigureAwait(true)).Reason);
    });

    private sealed class ThrowSecondLockStore(IAtomicStore inner) : IAtomicStore
    {
        private int attempts;

        public StoreReach Reach => inner.Reach;

        public Task<bool> LockAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken) =>
            ++attempts == 2 ? throw new IOException("lock store failed") : inner.LockAsync(key, owner, ttl, cancellationToken);

        public Task UnlockAsync(string key, string owner, CancellationToken cancellationToken) => inner.UnlockAsync(key, owner, cancellationToken);
        public Task<AtomicCount> IncrementAsync(string key, TimeSpan window, CancellationToken cancellationToken) => inner.IncrementAsync(key, window, cancellationToken);
        public Task ForgetAsync(string key, CancellationToken cancellationToken) => inner.ForgetAsync(key, cancellationToken);
        public Task SetAsync(string key, long value, TimeSpan ttl, CancellationToken cancellationToken) => inner.SetAsync(key, value, ttl, cancellationToken);
        public Task<long?> GetAsync(string key, CancellationToken cancellationToken) => inner.GetAsync(key, cancellationToken);
        public Task<int> PruneAsync(CancellationToken cancellationToken) => inner.PruneAsync(cancellationToken);
    }
}
