using Larasharp.Framework.Foundation;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Commands;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Console;

public sealed class JobCommandsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RetryReportsInvalidGuidWithoutThrowing()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.RetryAsync(queue, ["not-a-guid"], stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains("not-a-guid", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryAllReportsEmptyFailedJobsClearly()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.RetryAsync(queue, ["all"], stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Equal("No retryable failed jobs found.", error.Trim());
    }

    [Fact]
    public async Task ForgetReportsInvalidGuidWithoutThrowing()
    {
        var (exit, output, error) = await RunAsync((queue, stdout, stderr) =>
            JobCommands.ForgetAsync(queue, "not-a-guid", stdout, stderr, Token));
        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains("not-a-guid", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryRejectsEmptyIdList()
    {
        var result = await RunAsync((queue, stdout, stderr) => JobCommands.RetryAsync(queue, [], stdout, stderr, Token));
        Assert.True(result.Exit == 1 && result.Output.Length == 0 && result.Error.Length > 0);
    }

    [Fact]
    public async Task PruneFailedRejectsNegativeDuration()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            RunAsync((queue, stdout, _) => JobCommands.PruneFailedAsync(queue, TimeSpan.FromSeconds(-1), stdout, Token)));
    }

    [Fact]
    public async Task RetryRefreshesRetryUntilFromJobDefinition()
    {
        var dispatchedAt = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var (clock, queue, driver, failedPayload) = await CreateFailedExpiringAsync(dispatchedAt, attempts: 3, retryUntil: dispatchedAt.AddMinutes(5));

        clock.Advance(TimeSpan.FromHours(2));
        var (exit, _, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [failedPayload.Id.ToString()], stdout, stderr, Token));

        Assert.Equal(0, exit);
        Assert.Empty(error);
        var retried = Assert.Single(driver.Payloads);
        Assert.Equal(0, retried.Attempts);
        Assert.Equal(clock.Now().AddMinutes(10), retried.RetryUntil);
    }

    [Fact]
    public async Task RetryReportsPartialFailureWhenOneIdIsMissing()
    {
        var (_, queue, driver, failedPayload) = await CreateFailedExpiringAsync(null, attempts: 1, retryUntil: null);
        var missingId = Guid.NewGuid();

        var (exit, output, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [failedPayload.Id.ToString(), missingId.ToString()], stdout, stderr, Token));

        Assert.Equal(1, exit);
        Assert.Single(driver.Payloads);
        Assert.Contains(failedPayload.Id.ToString(), output, StringComparison.Ordinal);
        Assert.Contains(missingId.ToString(), error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryDeduplicatesRepeatedJobIds()
    {
        var (_, queue, driver, failedPayload) = await CreateFailedExpiringAsync(null, attempts: 1, retryUntil: null);
        var id = failedPayload.Id.ToString();

        var (exit, output, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [id, id], stdout, stderr, Token));

        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Single(driver.Payloads);
        Assert.Contains(id, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryDeduplicatesEquivalentGuidFormats()
    {
        var (_, queue, driver, failedPayload) = await CreateFailedExpiringAsync(null, attempts: 1, retryUntil: null);
        var lower = failedPayload.Id.ToString("d");
        var upper = failedPayload.Id.ToString("D").ToUpperInvariant();
        var compact = failedPayload.Id.ToString("N");

        var (exit, output, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [lower, upper, compact], stdout, stderr, Token));

        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Single(driver.Payloads);
        Assert.Contains(lower, output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RetryPreservesFailedJobWhenUniqueLockBlocksPush()
    {
        var clock = new Clock();
        var (queue, driver, failed) = CreateRetryHarness(clock);
        var lockInfo = new Larasharp.Framework.Queue.Locks.JobLock("unique:k", "other", TimeSpan.FromMinutes(10));
        Assert.True(await queue.Runtime.Atomics.LockAsync(lockInfo.Key, lockInfo.Owner, lockInfo.Ttl, Token));
        var payload = CreateExpiringPayload(attempts: 1, retryUntil: null) with
        {
            Unique = new Larasharp.Framework.Queue.Locks.JobLock("unique:k", "retry-owner", TimeSpan.FromMinutes(10)),
        };
        await failed.LogAsync(new FailedJob(payload.Id, "fake", "default", payload, "boom", clock.Now()), Token);

        var (exit, output, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [payload.Id.ToString()], stdout, stderr, Token));

        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains(payload.Id.ToString(), error, StringComparison.Ordinal);
        Assert.Empty(driver.Payloads);
        Assert.Single(await failed.ListAsync(payload.Id, Token));

        var (allExit, allOutput, allError) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, ["all"], stdout, stderr, Token));

        Assert.Equal(1, allExit);
        Assert.Empty(allOutput);
        Assert.Contains(payload.Id.ToString(), allError, StringComparison.Ordinal);
        Assert.Single(await failed.ListAsync(payload.Id, Token));
    }

    [Fact]
    public async Task RetryRecomputesRetryUntilWhenStoredDeadlineIsNull()
    {
        var dispatchedAt = new DateTimeOffset(2031, 6, 1, 12, 0, 0, TimeSpan.Zero);
        var (clock, queue, driver, failedPayload) = await CreateFailedExpiringAsync(dispatchedAt, attempts: 1, retryUntil: null);

        clock.Advance(TimeSpan.FromHours(1));
        var (exit, _, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [failedPayload.Id.ToString()], stdout, stderr, Token));

        Assert.Equal(0, exit);
        Assert.Empty(error);
        var retried = Assert.Single(driver.Payloads);
        Assert.Equal(clock.Now().AddMinutes(10), retried.RetryUntil);
    }

    [Fact]
    public async Task RetryAllSkipsUnknownConnectionAndContinuesRemainingJobs()
    {
        var clock = new Clock();
        var (queue, driver, failed) = CreateRetryHarness(clock);
        var retired = CreateExpiringPayload(attempts: 1, retryUntil: null);
        var valid = CreateExpiringPayload(attempts: 1, retryUntil: null);
        await failed.LogAsync(new FailedJob(retired.Id, "retired", "default", retired, "boom", clock.Now()), Token);
        await failed.LogAsync(new FailedJob(valid.Id, "fake", "default", valid, "boom", clock.Now()), Token);

        var (exit, output, error) = await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, ["all"], stdout, stderr, Token));

        Assert.Equal(1, exit);
        Assert.Contains(retired.Id.ToString(), error, StringComparison.Ordinal);
        Assert.DoesNotContain("retired", error, StringComparison.Ordinal);
        Assert.Contains("Registered: fake.", error, StringComparison.Ordinal);
        Assert.Contains(valid.Id.ToString(), output, StringComparison.Ordinal);
        var pushed = Assert.Single(driver.Payloads);
        Assert.Equal(valid.Id, pushed.Id);
        var remaining = Assert.Single(await failed.ListAsync(null, Token));
        Assert.Equal(retired.Id, remaining.Id);
    }

    [Fact]
    public async Task RetryBlocksWhenOverlapLockIsAlreadyHeld()
    {
        var clock = new Clock();
        var (queue, driver, failed) = CreateRetryHarness(clock);
        Assert.True(await queue.Runtime.Atomics.LockAsync("schedule-overlap:report", "active-run", TimeSpan.FromMinutes(10), Token));
        var payload = CreateExpiringPayload(attempts: 1, retryUntil: null) with
        {
            Overlap = new JobLock("schedule-overlap:report", "retry-owner", TimeSpan.FromMinutes(10)),
        };

        var (exit, output, error) = await LogAndRetryAsync(queue, failed, clock, payload);

        Assert.Equal(1, exit);
        Assert.Empty(output);
        Assert.Contains(payload.Id.ToString(), error, StringComparison.Ordinal);
        Assert.Contains("overlap", error, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(driver.Payloads);
        Assert.Single(await failed.ListAsync(payload.Id, Token));
    }

    [Fact]
    public async Task RetryAcquiresOverlapLockAndReleasesItWhenUniqueBlocksPush()
    {
        var clock = new Clock();
        var (queue, driver, failed) = CreateRetryHarness(clock);
        var overlapOnly = CreateExpiringPayload(attempts: 1, retryUntil: null) with
        {
            Overlap = new JobLock("schedule-overlap:sync", "retry-owner-1", TimeSpan.FromMinutes(10)),
        };

        var (exit, _, error) = await LogAndRetryAsync(queue, failed, clock, overlapOnly);

        Assert.Equal(0, exit);
        Assert.Empty(error);
        Assert.Single(driver.Payloads);
        Assert.False(await queue.Runtime.Atomics.LockAsync("schedule-overlap:sync", "other", TimeSpan.FromMinutes(10), Token));

        Assert.True(await queue.Runtime.Atomics.LockAsync("unique:both", "other", TimeSpan.FromMinutes(10), Token));
        var bothLocks = CreateExpiringPayload(attempts: 1, retryUntil: null) with
        {
            Unique = new JobLock("unique:both", "retry-owner-2", TimeSpan.FromMinutes(10)),
            Overlap = new JobLock("schedule-overlap:both", "retry-owner-2", TimeSpan.FromMinutes(10)),
        };

        var (blockedExit, _, blockedError) = await LogAndRetryAsync(queue, failed, clock, bothLocks);

        Assert.Equal(1, blockedExit);
        Assert.Contains(bothLocks.Id.ToString(), blockedError, StringComparison.Ordinal);
        Assert.True(await queue.Runtime.Atomics.LockAsync("schedule-overlap:both", "other", TimeSpan.FromMinutes(10), Token));
    }

    private static async Task<(int Exit, string Output, string Error)> LogAndRetryAsync(
        QueueManager queue, InMemoryFailedJobStore failed, Clock clock, JobPayload payload)
    {
        await failed.LogAsync(new FailedJob(payload.Id, "fake", "default", payload, "boom", clock.Now()), Token).ConfigureAwait(false);
        return await RunWithAsync(queue, (q, stdout, stderr) =>
            JobCommands.RetryAsync(q, [payload.Id.ToString()], stdout, stderr, Token)).ConfigureAwait(false);
    }

    private static async Task<(Clock Clock, QueueManager Queue, QueueFake Driver, JobPayload Payload)> CreateFailedExpiringAsync(
        DateTimeOffset? freezeAt, int attempts, DateTimeOffset? retryUntil)
    {
        var clock = new Clock();
        if (freezeAt is { } frozen)
            clock.Freeze(frozen);
        var (queue, driver, failed) = CreateRetryHarness(clock);
        var payload = CreateExpiringPayload(attempts, retryUntil);
        await failed.LogAsync(new FailedJob(payload.Id, "fake", "default", payload, "boom", clock.Now()), Token).ConfigureAwait(false);
        return (clock, queue, driver, payload);
    }

    private static (QueueManager Queue, QueueFake Driver, InMemoryFailedJobStore Failed) CreateRetryHarness(Clock clock)
    {
        var registry = new JobRegistry().Add(typeof(ExpiringJob));
        var driver = new QueueFake(registry);
        var failed = new InMemoryFailedJobStore();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("fake", driver)],
            Default = "fake",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Failed = failed,
            Time = clock,
        });
        return (queue, driver, failed);
    }

    private static JobPayload CreateExpiringPayload(int attempts, DateTimeOffset? retryUntil) => new()
    {
        Id = Guid.NewGuid(),
        Job = JobRegistry.NameOf(typeof(ExpiringJob)),
        Data = JobRegistry.Serialize(new ExpiringJob()),
        Attempts = attempts,
        RetryUntil = retryUntil,
    };

    internal static async Task<(int Exit, string Output, string Error)> RunWithAsync(
        QueueManager queue, Func<QueueManager, StringWriter, StringWriter, Task<int>> command)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await command(queue, output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task WorkAsyncReturnsOneWhenJobTimesOut()
    {
        var clock = new Clock();
        var registry = new JobRegistry().Add(typeof(SlowJob));
        var driver = new SinglePopDriver();
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("mem", driver) { RetryAfter = TimeSpan.FromSeconds(5) }],
            Default = "mem",
            Registry = registry,
            Atomics = new MemoryAtomicStore(clock),
            Time = clock,
        });
        await queue.DispatchAsync(new SlowJob(), new DispatchOptions { Connection = "mem", Queue = "default" }, Token);
        var exit = await JobCommands.WorkAsync(queue, new WorkerOptions
        {
            Connection = "mem",
            Queues = ["default"],
            Timeout = TimeSpan.FromMilliseconds(50),
            StopWhenEmpty = true,
        }, Token);
        Assert.Equal(1, exit);
    }

    private sealed class ExpiringJob : Job
    {
        protected internal override DateTimeOffset? RetryUntil(DateTimeOffset now) => now.AddMinutes(10);
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class SlowJob : Job
    {
        public override Task HandleAsync(JobContext context, CancellationToken cancellationToken) =>
            Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
    }

    internal class InMemoryFailedJobStore : IFailedJobStore
    {
        private readonly List<FailedJob> jobs = [];

        public Task LogAsync(FailedJob job, CancellationToken cancellationToken)
        {
            jobs.Add(job);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<FailedJob>> ListAsync(Guid? id, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<FailedJob>>(id is null ? [.. jobs] : [.. jobs.Where(item => item.Id == id)]);

        public virtual Task<int> ForgetAsync(Guid? id, CancellationToken cancellationToken) =>
            Task.FromResult(id is null ? ClearAll() : jobs.RemoveAll(item => item.Id == id));

        public Task<int> PruneAsync(DateTimeOffset before, CancellationToken cancellationToken) =>
            Task.FromResult(jobs.RemoveAll(item => item.FailedAt < before));

        private int ClearAll()
        {
            var count = jobs.Count;
            jobs.Clear();
            return count;
        }
    }

    private sealed class SinglePopDriver : IQueueDriver
    {
        public StoreReach Reach => StoreReach.Process;
        private JobPayload? pending;

        public bool JoinsTransactions => false;

        public Task PushAsync(JobPayload payload, TimeSpan delay, CancellationToken cancellationToken)
        {
            pending = payload;
            return Task.CompletedTask;
        }

        public Task<ReservedJob?> PopAsync(IReadOnlyList<string> queues, TimeSpan retryAfter, CancellationToken cancellationToken)
        {
            if (pending is not { } payload)
                return Task.FromResult<ReservedJob?>(null);
            pending = null;
            return Task.FromResult<ReservedJob?>(new ReservedJob(payload with { Attempts = payload.Attempts + 1 }, "default", 1, DateTimeOffset.UtcNow));
        }

        public Task DeleteAsync(ReservedJob job, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReleaseAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PostponeAsync(ReservedJob job, TimeSpan delay, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<long> SizeAsync(string queue, CancellationToken cancellationToken) => Task.FromResult(pending is null ? 0L : 1L);
        public Task ClearAsync(string queue, CancellationToken cancellationToken) { pending = null; return Task.CompletedTask; }
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(
        Func<QueueManager, StringWriter, StringWriter, Task<int>> command)
    {
        var queue = new QueueManager(new QueueSetup
        {
            Connections = [new QueueConnection("null", new NullQueueDriver())],
            Default = "null",
            Registry = new JobRegistry(),
            Atomics = new MemoryAtomicStore(new Clock()),
        });
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await command(queue, output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }
}
