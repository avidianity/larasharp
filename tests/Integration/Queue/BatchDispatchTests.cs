using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

public sealed class BatchDispatchTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task RejectsEmptyChainBeforeDispatch() => Harness.QueueAsync(Harness.Memory, async (_, queue) =>
    {
        await Assert.ThrowsAsync<ArgumentException>("jobs", () =>
            queue.ChainAsync([], new DispatchOptions(), null, Token)).ConfigureAwait(true);
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task RejectsEmptyBatchWithoutCreatingAnUnfinishableRecord() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            await Assert.ThrowsAsync<ArgumentException>("batch", () =>
                queue.BatchAsync(new BatchDispatch("empty", []), new DispatchOptions(), Token)).ConfigureAwait(true);
            await AssertNoBatchAsync(harness).ConfigureAwait(true);
        });

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(Harness.Database)]
    [InlineData(Harness.Redis)]
    [InlineData(Harness.Sync)]
    public Task InvalidSecondJobDoesNotPublishFirst(string driver) => Harness.RunAsync(driver, async harness =>
    {
        var queue = harness.Manager(retryAfter: TimeSpan.FromSeconds(5));
        var batch = new BatchDispatch("invalid", [new RecordJob { Name = "first" }, new SlowJob()]);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            queue.BatchAsync(batch, new DispatchOptions(), Token)).ConfigureAwait(true);
        Assert.Empty(harness.Journal.Entries);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        await AssertNoBatchAsync(harness).ConfigureAwait(true);
    }, database: true);

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task DatabaseRejectsWholeBatchOnSecondInsertFailure(bool nested, bool deferred) =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var source = harness.DataSource!;
            var command = source.CreateCommand("""
                alter table framework.jobs add constraint refuse_second
                check (payload->>'data' not like '%second%')
                """);
            await using var lifetime = command.ConfigureAwait(true);
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
            var first = new UniqueJob { Key = "report" };
            var batch = new BatchDispatch("reports", [first, new UniqueJob { Key = "second" }]);
            async Task RejectAsync()
            {
                var failure = await Assert.ThrowsAsync<PostgresException>(() =>
                    queue.BatchAsync(batch, new DispatchOptions(), Token)).ConfigureAwait(true);
                Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
            }
            if (deferred)
            {
                var failure = await Assert.ThrowsAsync<PostgresException>(() =>
                    DatabaseTransaction.RunAsync(source, async transaction =>
                    {
                        await Harness.InsertOrderAsync(transaction, 1).ConfigureAwait(true);
                        var id = await queue.BatchAsync(batch, new DispatchOptions { AfterCommit = true }, Token).ConfigureAwait(true);
                        Assert.Null(await queue.Batches!.FindAsync(id, Token).ConfigureAwait(true));
                    }, Token)).ConfigureAwait(true);
                Assert.Equal(PostgresErrorCodes.CheckViolation, failure.SqlState);
                Assert.Equal(1, await harness.CountOrdersAsync().ConfigureAwait(true));
            }
            else if (nested)
            {
                await DatabaseTransaction.RunAsync(source, async transaction =>
                {
                    await RejectAsync().ConfigureAwait(true);
                    await Harness.InsertOrderAsync(transaction, 1).ConfigureAwait(true);
                }, Token).ConfigureAwait(true);
                Assert.Equal(1, await harness.CountOrdersAsync().ConfigureAwait(true));
            }
            else
                await RejectAsync().ConfigureAwait(true);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            await AssertNoBatchAsync(harness).ConfigureAwait(true);
            Assert.True(await queue.DispatchAsync(first, Token).ConfigureAwait(true));
        });

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(Harness.Redis, false)]
    [InlineData(Harness.Redis, true)]
    [InlineData(Harness.Memory, false)]
    [InlineData(Harness.Memory, true)]
    public Task NonDatabaseBatchInsideTransactionDefersUntilCommit(string driver, bool commit) =>
        Harness.RunAsync(driver, async harness =>
        {
            var queue = harness.Manager();
            var batch = new BatchDispatch("deferred", [new RecordJob { Name = "one" }]);
            var id = Guid.Empty;
            async Task RunAsync() => await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
            {
                id = await queue.BatchAsync(batch, new DispatchOptions(), Token).ConfigureAwait(true);
                Assert.Null(await queue.Batches!.FindAsync(id, Token).ConfigureAwait(true));
                if (!commit)
                    throw new InvalidOperationException("roll back");
            }, Token).ConfigureAwait(true);
            if (commit)
            {
                await RunAsync().ConfigureAwait(true);
                Assert.NotNull(await queue.Batches!.FindAsync(id, Token).ConfigureAwait(true));
            }
            else
            {
                await Assert.ThrowsAsync<InvalidOperationException>(RunAsync).ConfigureAwait(true);
                await AssertNoBatchAsync(harness).ConfigureAwait(true);
                Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            }
        }, database: true);

    [Trait("Category", "Integration")]
    [Fact]
    public Task RetryingFailedBatchJobDeduplicatesFailuresAndClearsIdOnSuccess() =>
        Harness.QueueAsync(Harness.Database, async (_, queue) =>
        {
            var batchId = await queue.BatchAsync(CreateRetryableBatch("retryable"), new DispatchOptions(), Token).ConfigureAwait(true);
            var worker = new Worker(queue, new WorkerOptions());

            Assert.Equal([JobOutcome.Failed, JobOutcome.Succeeded], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
            var afterFirstFailure = await queue.Batches!.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(afterFirstFailure);
            Assert.Equal(1, afterFirstFailure.PendingJobs);
            Assert.Equal(1, afterFirstFailure.FailedJobs);
            var failedId = Assert.Single(afterFirstFailure.FailedJobIds);

            await RetryFailedAsync(queue, failedId).ConfigureAwait(true);
            Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
            var afterSecondFailure = await queue.Batches.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(afterSecondFailure);
            Assert.Equal(1, afterSecondFailure.PendingJobs);
            Assert.Equal(1, afterSecondFailure.FailedJobs);
            Assert.Equal([failedId], afterSecondFailure.FailedJobIds);

            await PushFixedFlakyAsync(queue, failedId).ConfigureAwait(true);
            Assert.Equal(JobOutcome.Succeeded, await worker.RunNextAsync(Token).ConfigureAwait(true));
            var afterSuccess = await queue.Batches.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(afterSuccess);
            Assert.Equal(0, afterSuccess.PendingJobs);
            Assert.Equal(0, afterSuccess.FailedJobs);
            Assert.Empty(afterSuccess.FailedJobIds);
        });

    [Trait("Category", "Integration")]
    [Fact]
    public Task RetriedBatchJobFiresCatchAndFinallyAtMostOnce() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batchId = await queue.BatchAsync(CreateRetryableBatch("callbacks") with
            {
                Then = new RecordJob { Name = "then" },
                Catch = new RecordJob { Name = "catch" },
                Finally = new RecordJob { Name = "finally" },
            }, new DispatchOptions(), Token).ConfigureAwait(true);
            var worker = new Worker(queue, new WorkerOptions());

            Assert.Equal([JobOutcome.Failed, JobOutcome.Succeeded, JobOutcome.Succeeded, JobOutcome.Succeeded],
                await Harness.StepsAsync(worker, 4).ConfigureAwait(true));
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "catch:1"));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "finally:1"));
            Assert.DoesNotContain("then:1", harness.Journal.Entries);

            var batch = await queue.Batches!.FindAsync(batchId, Token).ConfigureAwait(true);
            var failedId = Assert.Single(batch!.FailedJobIds);

            await RetryFailedAsync(queue, failedId).ConfigureAwait(true);
            Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "catch:1"));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "finally:1"));

            await PushFixedFlakyAsync(queue, failedId).ConfigureAwait(true);
            Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "catch:1"));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "finally:1"));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "then:1"));
        });

    [Trait("Category", "Integration")]
    [Fact]
    public Task FailingBatchCallbackDoesNotSkipFinallyOrJobFailedHook() =>
        Harness.RunAsync(Harness.Sync, async harness =>
        {
            var queue = harness.Manager(new SyncQueueDriver());
            await queue.BatchAsync(new BatchDispatch("sync-then-fails", [new RecordJob { Name = "ok" }])
            {
                Then = new FlakyJob { Name = "broken-then", MaxTries = 1, SucceedOnAttempt = 99 },
                Finally = new RecordJob { Name = "finally-after-then" },
            }, new DispatchOptions(), Token).ConfigureAwait(true);

            Assert.Contains("ok:1", harness.Journal.Entries);
            Assert.Contains("finally-after-then:1", harness.Journal.Entries);

            await Assert.ThrowsAsync<InvalidOperationException>(() => queue.BatchAsync(
                new BatchDispatch("sync-catch-fails", [new FlakyJob { Name = "boom", MaxTries = 1, SucceedOnAttempt = 99 }])
                {
                    Catch = new FlakyJob { Name = "broken-catch", MaxTries = 1, SucceedOnAttempt = 99 },
                    Finally = new RecordJob { Name = "finally-after-catch" },
                }, new DispatchOptions(), Token)).ConfigureAwait(true);

            Assert.Contains("finally-after-catch:1", harness.Journal.Entries);
            Assert.Contains("failed:boom:boom broke", harness.Journal.Entries);
        }, database: true);

    [Trait("Category", "Integration")]
    [Fact]
    public Task AutoCancelledBatchSetsFinishedAtWhileOtherJobsRemainPending() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batchId = await queue.BatchAsync(new BatchDispatch(
                "auto-cancel",
                [new FlakyJob { Name = "boom", MaxTries = 1, SucceedOnAttempt = 99 }, new RecordJob { Name = "later" }])
            {
                AllowFailures = false,
                Catch = new RecordJob { Name = "catch" },
                Finally = new RecordJob { Name = "finally" },
            }, new DispatchOptions(), Token).ConfigureAwait(true);
            var worker = new Worker(queue, new WorkerOptions());

            Assert.Equal(JobOutcome.Failed, await worker.RunNextAsync(Token).ConfigureAwait(true));
            var afterFailure = await queue.Batches!.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(afterFailure);
            Assert.NotNull(afterFailure.CancelledAt);
            Assert.NotNull(afterFailure.FinishedAt);
            Assert.Equal(2, afterFailure.PendingJobs);
            Assert.Equal(1, afterFailure.FailedJobs);
            Assert.DoesNotContain("finally:1", harness.Journal.Entries);

            Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded, JobOutcome.Succeeded],
                await Harness.StepsAsync(worker, 3).ConfigureAwait(true));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "catch:1"));
            Assert.Equal(1, harness.Journal.Entries.Count(entry => entry == "finally:1"));

            var pruned = await queue.Batches.PruneAsync(afterFailure.FinishedAt.Value.AddSeconds(1), Token).ConfigureAwait(true);
            Assert.Equal(1, pruned);
        });

    private static BatchDispatch CreateRetryableBatch(string name) =>
        new(name, [new FlakyJob { Name = "flaky", MaxTries = 1, SucceedOnAttempt = 2 }, new RecordJob { Name = "ok" }])
        {
            AllowFailures = true,
        };

    private static async Task RetryFailedAsync(QueueManager queue, Guid failedId)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await JobCommands.RetryAsync(queue, [failedId.ToString()], output, error, Token).ConfigureAwait(true));
    }

    private static async Task PushFixedFlakyAsync(QueueManager queue, Guid failedId)
    {
        var failedRecord = Assert.Single(await queue.Failed.ListAsync(failedId, Token).ConfigureAwait(true));
        var fixedPayload = failedRecord.Payload with
        {
            Attempts = 0,
            Data = JobRegistry.Serialize(new FlakyJob { Name = "flaky", MaxTries = 1, SucceedOnAttempt = 1 }),
        };
        await queue.PushAsync(fixedPayload, queue.Connection(null), TimeSpan.Zero, Token).ConfigureAwait(true);
    }

    [Trait("Category", "Integration")]
    [Fact]
    public Task RedisReleaseFencingReturnsZeroAfterReclamation() => Harness.RunAsync(Harness.Redis, async harness =>
    {
        var driver = new RedisQueueDriver(harness.RedisDatabase!, harness.Time, $"{harness.Schema}:queues:");
        var queue = harness.Manager(driver, retryAfter: TimeSpan.FromSeconds(10));
        await queue.DispatchAsync(new RecordJob { Name = "fenced" }, Token).ConfigureAwait(true);

        var first = await driver.PopAsync(["default"], TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);
        Assert.NotNull(first);
        harness.Time.Advance(TimeSpan.FromSeconds(11));

        var reclaimed = await driver.PopAsync(["default"], TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);
        Assert.NotNull(reclaimed);
        Assert.Equal(2, reclaimed.Payload.Attempts);

        var delayedKey = $"{harness.Schema}:queues:{{default}}:delayed";
        var reservedKey = $"{harness.Schema}:queues:{{default}}:reserved";
        Assert.True(await harness.RedisDatabase!.KeyExistsAsync(reservedKey).ConfigureAwait(true));
        var fenced = (long)await harness.RedisDatabase.ScriptEvaluateAsync(
            QueueSql.Text("release.lua"),
            [delayedKey, reservedKey],
            [first.Raw, harness.Time.GetUtcNow().AddSeconds(30).ToUnixTimeMilliseconds()]).ConfigureAwait(true);
        Assert.Equal(0L, fenced);
    });

    private static async Task AssertNoBatchAsync(Harness harness)
    {
        var command = harness.DataSource!.CreateCommand("select count(*) from framework.job_batches");
        await using var lifetime = command.ConfigureAwait(true);
        Assert.Equal(0L, await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
    }
}
