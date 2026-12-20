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
        await Assert.ThrowsAsync<PostgresException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.None, await worker.RunNextAsync(Token).ConfigureAwait(true));
        await ExecuteAsync(harness, "alter table framework.unavailable rename to failed_jobs").ConfigureAwait(true);
        harness.Time.Advance(TimeSpan.FromSeconds(91));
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
}
