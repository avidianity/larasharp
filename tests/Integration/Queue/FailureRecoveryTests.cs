using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

public sealed class FailureRecoveryTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task StopsSyncChainOnExplicitFailure() => Harness.QueueAsync(Harness.Sync, async (harness, queue) =>
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ChainAsync(
            [new ControlJob { FailItself = true }, new RecordJob { Name = "never" }],
            new DispatchOptions(), new RecordJob { Name = "caught" }, Token)).ConfigureAwait(true);
        Assert.Equal("gave up", error.Message);
        Assert.Equal(["control:1", "caught:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task PreservesReservationWhenLoggingFails(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new ControlJob { FailItself = true }).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        await ExecuteAsync(harness, "alter table framework.failed_jobs rename to unavailable").ConfigureAwait(true);
        var missing = await Assert.ThrowsAsync<Larasharp.Framework.Console.CommandFailedException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.UndefinedTable, Assert.IsType<PostgresException>(missing.InnerException).SqlState);
        Assert.Contains("dotnet run --project app -- migrate", missing.Message, StringComparison.Ordinal);
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.None, await worker.RunNextAsync(Token).ConfigureAwait(true));
        await ExecuteAsync(harness, "alter table framework.unavailable rename to failed_jobs").ConfigureAwait(true);
        await harness.AdvanceAsync(TimeSpan.FromSeconds(91)).ConfigureAwait(true);
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
        Assert.Single(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(Harness.Database, false)]
    [InlineData(Harness.Database, true)]
    [InlineData(Harness.Redis, false)]
    public Task CompletesBatchWithSkippedDuplicates(string driver, bool deferred) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var job = new UniqueJob { Key = "report" };
        var batch = new BatchDispatch("reports", [job, job])
        {
            Then = new RecordJob { Name = "then" },
            Finally = new RecordJob { Name = "finally" },
        };
        var id = Guid.Empty;
        await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            id = await queue.BatchAsync(batch, new DispatchOptions { AfterCommit = deferred }, Token).ConfigureAwait(true);
        }, Token).ConfigureAwait(true);
        Assert.False(await queue.DispatchAsync(job, Token).ConfigureAwait(true));
        await QueueDriverTests.DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
        var finished = await queue.Batches!.FindAsync(id, Token).ConfigureAwait(true);
        Assert.Equal(0, finished!.PendingJobs);
        Assert.NotNull(finished.FinishedAt);
        Assert.Equal(["unique:report", "then:1", "finally:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task PublishesRemainingJobsAfterCommitCallbackFails() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var failure = new InvalidOperationException("callback failed");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, async transaction =>
        {
            await Harness.InsertOrderAsync(transaction, 1).ConfigureAwait(true);
            transaction.AfterCommit(_ => throw failure);
            await queue.DispatchAsync(new RecordJob { Name = "next" }, new DispatchOptions { AfterCommit = true }, Token).ConfigureAwait(true);
        }, Token)).ConfigureAwait(true);
        Assert.Same(failure, error);
        Assert.Equal(1, await harness.CountOrdersAsync().ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task RollsBackFailureRecordWhenDeletionFails() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new ControlJob { FailItself = true }).ConfigureAwait(true);
        await ExecuteAsync(harness, "create table holds (job_id bigint references framework.jobs(id))").ConfigureAwait(true);
        await ExecuteAsync(harness, "insert into holds select id from framework.jobs").ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions());
        var error = await Assert.ThrowsAsync<PostgresException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, error.SqlState);
        Assert.Empty(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task ReportsAllCommitCallbackFailuresInOrder() => Harness.RunAsync(Harness.Database, async harness =>
    {
        var first = new InvalidOperationException("first");
        var second = new InvalidOperationException("second");
        var error = await Assert.ThrowsAsync<AggregateException>(() => DatabaseTransaction.RunAsync(harness.DataSource!, transaction =>
        {
            transaction.AfterCommit(_ => Task.FromException(first));
            transaction.AfterCommit(_ => throw second);
            return Task.CompletedTask;
        }, Token)).ConfigureAwait(true);
        Assert.Equal([first, second], error.InnerExceptions);
    });

    private static async Task ExecuteAsync(Harness harness, string sql)
    {
        var command = harness.DataSource!.CreateCommand(sql);
        await using (command.ConfigureAwait(true))
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }

    [Fact]
    public Task RecoversBeforeThrowingFailureHook() => Harness.QueueAsync(Harness.Sync, async (harness, queue) =>
    {
        var job = new ControlJob { FailItself = true, FailureKey = "failure" };
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ChainAsync(
            [job, new RecordJob { Name = "never" }], new DispatchOptions(), new RecordJob { Name = "caught" }, Token)).ConfigureAwait(true);
        Assert.Equal("gave up", error.Message);
        Assert.Equal(["control:1", "caught:1"], harness.Journal.Entries);
        Assert.True(await queue.DispatchAsync(new ControlJob { FailureKey = job.FailureKey }, Token).ConfigureAwait(true));
    });

    [Fact]
    public Task RejectsSyncRelease() => Harness.QueueAsync(Harness.Sync, async (harness, queue) =>
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => queue.ChainAsync(
            [new ControlJob { ReleaseOnce = true }, new RecordJob { Name = "never" }], new DispatchOptions(), null, Token)).ConfigureAwait(true);
        Assert.Equal(["control:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(Harness.Sync)]
    [InlineData(Harness.Database)]
    [InlineData(Harness.Redis)]
    public Task ChainsIdenticalUniqueJobs(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var job = new UniqueJob { Key = "report" };
        await queue.ChainAsync([job, job, new RecordJob { Name = "last" }], new DispatchOptions(), null, Token).ConfigureAwait(true);
        if (driver != Harness.Sync)
            await QueueDriverTests.DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
        Assert.Equal(["unique:report", "unique:report", "last:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task FailsChainWhenSuccessorIsPending() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var job = new UniqueJob { Key = "pending" };
        await queue.ChainAsync([new RecordJob { Name = "first" }, job], new DispatchOptions(),
            new RecordJob { Name = "caught" }, Token).ConfigureAwait(true);
        Assert.True(await queue.DispatchAsync(job, Token).ConfigureAwait(true));
        var worker = new Worker(queue, new WorkerOptions());
        Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
        await QueueDriverTests.DrainAsync(worker).ConfigureAwait(true);
        Assert.Equal(["first:1", "unique:pending", "caught:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task FailsReleasedSyncBatch() => Harness.RunAsync(Harness.Sync, async harness =>
    {
        var batch = new BatchDispatch("released", [new ControlJob { ReleaseOnce = true }])
        {
            Then = new RecordJob { Name = "never" },
            Catch = new RecordJob { Name = "caught" },
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Manager().BatchAsync(batch, new DispatchOptions(), Token)).ConfigureAwait(true);
        Assert.Equal(["control:1", "caught:1"], harness.Journal.Entries);
    }, database: true);

    [Trait("Category", "Integration")]
    [Fact]
    public Task CancelledBatchSkipsThenCallbackAndRunsFinally() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var id = await DispatchBatchAsync(queue, "cancelled", [new RecordJob { Name = "one" }, new RecordJob { Name = "two" }]).ConfigureAwait(true);
        await queue.Batches!.CancelAsync(id, Token).ConfigureAwait(true);
        await QueueDriverTests.DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
        var cancelled = await queue.Batches.FindAsync(id, Token).ConfigureAwait(true);
        Assert.NotNull(cancelled!.CancelledAt);
        Assert.NotNull(cancelled.FinishedAt);
        Assert.Equal(["one:1", "two:1", "finally:1"], harness.Journal.Entries);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task MissingBatchRecordDoesNotCrashSuccessOrFailureHooks() => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var id = await DispatchBatchAsync(queue, "pruned", [new RecordJob { Name = "ok" }, new ControlJob { FailItself = true }]).ConfigureAwait(true);
        await ExecuteAsync(harness, $"delete from framework.job_batches where id = '{id}'").ConfigureAwait(true);

        var outcomes = await Harness.StepsAsync(new Worker(queue, new WorkerOptions()), 2).ConfigureAwait(true);
        Assert.Equal([JobOutcome.Succeeded, JobOutcome.Failed], outcomes);
        Assert.Equal(["ok:1", "control:1"], harness.Journal.Entries);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    private static Task<Guid> DispatchBatchAsync(QueueManager queue, string name, Job[] jobs) =>
        queue.BatchAsync(new BatchDispatch(name, jobs)
        {
            Then = new RecordJob { Name = "then" },
            Catch = new RecordJob { Name = "catch" },
            Finally = new RecordJob { Name = "finally" },
        }, new DispatchOptions(), Token);
}
