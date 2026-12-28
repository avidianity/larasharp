using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Failures;
using Larasharp.Framework.Queue.Locks;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

[Trait("Category", "Integration")]
public sealed class PostgresQueueHardeningTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task MissingJobsTablePreservesPushErrorAndRollsBackUniqueLock() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            await ExecuteAsync(harness, "alter table framework.jobs rename to unavailable_jobs").ConfigureAwait(true);
            var job = new UniqueJob { Key = "missing-table" };
            var error = await Assert.ThrowsAsync<Larasharp.Framework.Console.CommandFailedException>(() =>
                DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
                {
                    await queue.DispatchAsync(job, Token).ConfigureAwait(true);
                }, Token)).ConfigureAwait(true);
            Assert.Equal(PostgresErrorCodes.UndefinedTable, Assert.IsType<PostgresException>(error.InnerException).SqlState);
            await ExecuteAsync(harness, "alter table framework.unavailable_jobs rename to jobs").ConfigureAwait(true);
            Assert.True(await queue.DispatchAsync(job, Token).ConfigureAwait(true));
        });

    [Fact]
    public Task PruneSkipsLockedRowsUntilTheNextPass() =>
        Harness.RunAsync(Harness.Database, async harness =>
        {
            var store = harness.CreateAtomics();
            await store.SetAsync("busy", 1, TimeSpan.FromSeconds(1), Token).ConfigureAwait(true);
            await store.SetAsync("free", 1, TimeSpan.FromSeconds(1), Token).ConfigureAwait(true);
            await harness.AdvanceAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(true);
            var connection = await harness.DataSource!.OpenConnectionAsync(Token).ConfigureAwait(true);
            await using var connectionLifetime = connection.ConfigureAwait(true);
            var transaction = await connection.BeginTransactionAsync(Token).ConfigureAwait(true);
            await using var transactionLifetime = transaction.ConfigureAwait(true);
            var command = connection.CreateCommand();
            await using var commandLifetime = command.ConfigureAwait(true);
            command.CommandText = "select key from framework.job_atomics where key = 'busy' for update";
            Assert.Equal("busy", await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
            limit.CancelAfter(TimeSpan.FromSeconds(5));
            Assert.Equal(1, await store.PruneAsync(limit.Token).ConfigureAwait(true));
            await transaction.RollbackAsync(Token).ConfigureAwait(true);
            Assert.Equal(1, await store.PruneAsync(Token).ConfigureAwait(true));
        });

    [Fact]
    public Task BatchPruneSkipsInFlightCancelledBatchUntilRemainingJobsSettle() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batchId = await queue.BatchAsync(
                new BatchDispatch("in-flight", [new ControlJob(), new ControlJob()]),
                new DispatchOptions(),
                Token).ConfigureAwait(true);

            await queue.Batches!.CancelAsync(batchId, Token).ConfigureAwait(true);
            var cancelled = await queue.Batches.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(cancelled?.CancelledAt);
            Assert.NotNull(cancelled.FinishedAt);

            var cutoff = cancelled.FinishedAt.Value.AddHours(1);
            Assert.Equal(0, await queue.Batches.PruneAsync(cutoff, Token).ConfigureAwait(true));
            Assert.NotNull(await queue.Batches.FindAsync(batchId, Token).ConfigureAwait(true));

            var worker = new Worker(queue, new WorkerOptions());
            Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
            Assert.Equal(2, harness.Journal.Entries.Count(entry => entry == "batch-cancelled"));

            Assert.Equal(1, await queue.Batches.PruneAsync(cutoff, Token).ConfigureAwait(true));
            Assert.Null(await queue.Batches.FindAsync(batchId, Token).ConfigureAwait(true));
        });

    [Fact]
    public Task BatchAddJobsIncrementsAtomicallyAndRejectsClosedOrMissingBatches() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batches = new DatabaseBatchStore(harness.Central!.Files, harness.Central.Databases, harness.Time);
            Assert.Null(await batches.AddJobsAsync(Guid.NewGuid(), 2, Token).ConfigureAwait(true));

            var openId = await queue.BatchAsync(
                new BatchDispatch("open", [new RecordJob { Name = "a" }]),
                new DispatchOptions(),
                Token).ConfigureAwait(true);
            var added = await Task.WhenAll(
                batches.AddJobsAsync(openId, 2, Token),
                batches.AddJobsAsync(openId, 3, Token)).ConfigureAwait(true);
            Assert.All(added, Assert.NotNull);
            var current = await batches.FindAsync(openId, Token).ConfigureAwait(true);
            Assert.Equal((6, 6), (current!.TotalJobs, current.PendingJobs));

            await batches.CancelAsync(openId, Token).ConfigureAwait(true);
            Assert.Null(await batches.AddJobsAsync(openId, 1, Token).ConfigureAwait(true));

            var finishedId = await queue.BatchAsync(
                new BatchDispatch("done", [new RecordJob { Name = "ok" }]),
                new DispatchOptions(),
                Token).ConfigureAwait(true);
            await QueueDriverTests.DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
            Assert.Null(await batches.AddJobsAsync(finishedId, 1, Token).ConfigureAwait(true));
        });

    [Theory]
    [InlineData(Harness.Database)]
    [InlineData(Harness.Redis)]
    public Task DeleteOwnedReturnsTrueForActiveOwnerAndFalseAfterReclamation(string driverName) =>
        Harness.QueueAsync(driverName, async (harness, queue) =>
        {
            var driver = queue.Connection(null).Driver;
            await queue.DispatchAsync(new RecordJob { Name = "owned" }, Token).ConfigureAwait(true);
            var stale = (await driver.PopAsync(["default"], TimeSpan.FromMilliseconds(100), Token).ConfigureAwait(true))!;
            harness.Time.Advance(TimeSpan.FromMilliseconds(110));
            if (driverName == Harness.Database)
                await Task.Delay(110, Token).ConfigureAwait(true);
            var active = (await driver.PopAsync(["default"], TimeSpan.FromMilliseconds(100), Token).ConfigureAwait(true))!;

            Assert.False(await DeleteOwnedAsync(driver, stale).ConfigureAwait(true));
            Assert.Equal(1, await driver.SizeAsync("default", Token).ConfigureAwait(true));
            Assert.True(await DeleteOwnedAsync(driver, active).ConfigureAwait(true));
            Assert.False(await DeleteOwnedAsync(driver, active).ConfigureAwait(true));
            Assert.Equal(0, await driver.SizeAsync("default", Token).ConfigureAwait(true));
        });

    [Theory]
    [InlineData(Harness.Database, "{}")]
    [InlineData(Harness.Redis, "not-json")]
    public Task CorruptOuterPayloadFailsCleanlyWithoutWedgingQueue(string driverName, string corruptRaw) =>
        Harness.QueueAsync(driverName, async (harness, queue) =>
        {
            if (driverName == Harness.Database)
            {
                var now = harness.Time.GetUtcNow();
                await ExecuteAsync(harness,
                    $"insert into framework.jobs (queue, payload, attempts, available_at, created_at) values ('default', '{corruptRaw}'::jsonb, 0, '{now:O}', '{now:O}')")
                    .ConfigureAwait(true);
            }
            else
            {
                await harness.RedisDatabase!.ListRightPushAsync($"{harness.Schema}:queues:{{default}}", corruptRaw).ConfigureAwait(true);
            }
            await Harness.DispatchAsync(queue, new RecordJob { Name = "healthy" }).ConfigureAwait(true);

            var worker = new Worker(queue, new WorkerOptions());
            Assert.Equal([JobOutcome.Failed, JobOutcome.Succeeded, JobOutcome.None],
                await Harness.StepsAsync(worker, 3).ConfigureAwait(true));

            var failed = Assert.Single(await queue.Failed.ListAsync(null, Token).ConfigureAwait(true));
            Assert.Equal("__corrupt_payload__", failed.Payload.Job);
            Assert.Equal(corruptRaw, failed.Payload.Data);
            Assert.Equal(["healthy:1"], harness.Journal.Entries);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        });

    [Fact]
    public Task DatabaseAtomicStorePrunesExpiredRowsAndHasExpiryIndex() =>
        Harness.QueueAsync(Harness.Database, async (harness, _) =>
        {
            var store = new DatabaseAtomicStore(harness.Central!.Files, harness.Central.Databases, TimeProvider.System);
            await store.SetAsync("live-val", 2, TimeSpan.FromMinutes(5), Token).ConfigureAwait(true);
            var slowClient = new DatabaseAtomicStore(harness.Central.Files, harness.Central.Databases, harness.Time);
            Assert.True(await slowClient.LockAsync("expired-lock", "a", TimeSpan.FromSeconds(5), Token).ConfigureAwait(true));
            await slowClient.SetAsync("expired-val", 1, TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);

            harness.Time.Advance(DateTimeOffset.UtcNow.AddHours(1) - harness.Time.GetUtcNow());
            var fastClient = new DatabaseAtomicStore(harness.Central.Files, harness.Central.Databases, harness.Time);
            Assert.Equal(0, await fastClient.PruneAsync(Token).ConfigureAwait(true));
            await harness.AdvanceAsync(TimeSpan.FromSeconds(11)).ConfigureAwait(true);
            Assert.Equal(2, await fastClient.PruneAsync(Token).ConfigureAwait(true));
            Assert.Equal(2L, await store.GetAsync("live-val", Token).ConfigureAwait(true));
            Assert.Null(await store.GetAsync("expired-val", Token).ConfigureAwait(true));

            var indexDef = await ScalarStringAsync(harness,
                "select indexdef from pg_indexes where schemaname = 'framework' and indexname = 'job_atomics_expires_at'")
                .ConfigureAwait(true);
            Assert.Contains("expires_at", indexDef, StringComparison.Ordinal);
        });

    [Fact]
    public Task RedisIncrementLuaRestoresMissingTtlOnPersistentKey() =>
        Harness.QueueAsync(Harness.Redis, async (harness, _) =>
        {
            var redis = harness.RedisDatabase!;
            var store = harness.CreateAtomics();
            var scope = $"locks::atomic:{harness.Schema}";
            var fullKey = $"framework:{scope.Length}:{scope}:persistent";
            await redis.StringSetAsync(fullKey, 5).ConfigureAwait(true);
            Assert.Null(await redis.KeyTimeToLiveAsync(fullKey).ConfigureAwait(true));

            var first = await store.IncrementAsync("persistent", TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
            var ttl = await redis.KeyTimeToLiveAsync(fullKey).ConfigureAwait(true);
            Assert.Equal(6L, first.Value);
            Assert.True(first.ResetAt > harness.Time.GetUtcNow());
            Assert.NotNull(ttl);
            Assert.True(ttl.Value > TimeSpan.Zero && ttl.Value <= TimeSpan.FromSeconds(30));

            var second = await store.IncrementAsync("persistent", TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
            Assert.Equal(7L, second.Value);
        });

    [Fact]
    public Task PostgresStoresNormalizeNonUtcDateTimeOffsetsAndUpdateFailedConflictColumns() =>
        Harness.QueueAsync(Harness.Database, async (harness, _) =>
        {
            var driver = new DatabaseQueueDriver(harness.Central!.Files, harness.Central.Databases);
            var failed = new DatabaseFailedJobStore(harness.Central!.Files, harness.Central.Databases);
            var batches = new DatabaseBatchStore(harness.Central!.Files, harness.Central.Databases, harness.Time);
            var nonUtc = harness.Time.GetUtcNow().ToOffset(TimeSpan.FromHours(8));
            var payload = new JobPayload { Id = Guid.NewGuid(), Job = "example", Data = "{}", CreatedAt = nonUtc };

            await driver.PushAsync(payload, TimeSpan.Zero, Token).ConfigureAwait(true);
            var reserved = await driver.PopAsync(["default"], TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
            Assert.NotNull(reserved);
            await driver.ReleaseAsync(reserved with { ReservedAt = reserved.ReservedAt.ToOffset(TimeSpan.FromHours(-5)) },
                TimeSpan.FromSeconds(5), Token).ConfigureAwait(true);

            var firstFail = new FailedJob(payload.Id, "conn-a", "queue-a", payload, "first", nonUtc);
            var secondFail = new FailedJob(payload.Id, "conn-b", "queue-b", payload, "second", nonUtc.AddMinutes(1));
            await failed.LogAsync(firstFail, Token).ConfigureAwait(true);
            await failed.LogAsync(secondFail, Token).ConfigureAwait(true);
            var stored = Assert.Single(await failed.ListAsync(payload.Id, Token).ConfigureAwait(true));
            Assert.Equal(("conn-b", "queue-b", "second"), (stored.Connection, stored.Queue, stored.Exception));
            Assert.Equal(1, await failed.PruneAsync(nonUtc.AddMinutes(2), Token).ConfigureAwait(true));
            Assert.Equal(0, await batches.PruneAsync(nonUtc, Token).ConfigureAwait(true));

            var availableIdx = await ScalarStringAsync(harness,
                "select indexdef from pg_indexes where schemaname = 'framework' and indexname = 'jobs_queue_available'")
                .ConfigureAwait(true);
            var reservedIdx = await ScalarStringAsync(harness,
                "select indexdef from pg_indexes where schemaname = 'framework' and indexname = 'jobs_queue_reserved'")
                .ConfigureAwait(true);
            Assert.Contains("(queue, available_at, id)", availableIdx, StringComparison.Ordinal);
            Assert.Contains("(queue, reserved_at, id)", reservedIdx, StringComparison.Ordinal);
        });

    [Fact]
    public Task PostgresQueueManagerAddToBatchDispatchesAddedJobsAndFiresThen() =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batchId = await queue.BatchAsync(new BatchDispatch("dynamic", [new RecordJob { Name = "first" }])
            {
                Then = new RecordJob { Name = "then" },
            }, new DispatchOptions(), Token).ConfigureAwait(true);

            var added = await queue.AddToBatchAsync(batchId, [new RecordJob { Name = "second" }], null, Token).ConfigureAwait(true);
            Assert.NotNull(added);
            Assert.Equal(2, added.TotalJobs);
            Assert.Equal(2, added.PendingJobs);

            var worker = new Worker(queue, new WorkerOptions());
            Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded, JobOutcome.Succeeded],
                await Harness.StepsAsync(worker, 3).ConfigureAwait(true));
            Assert.Equal(["first:1", "second:1", "then:1"], harness.Journal.Entries);

            var finished = await queue.Batches!.FindAsync(batchId, Token).ConfigureAwait(true);
            Assert.NotNull(finished?.FinishedAt);
            Assert.Null(await queue.AddToBatchAsync(batchId, [new RecordJob { Name = "late" }], null, Token).ConfigureAwait(true));
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task SuccessRollsBackDeleteWhenFollowUpFails(bool chain) =>
        Harness.QueueAsync(Harness.Database, async (harness, queue) =>
        {
            var batchId = Guid.Empty;
            if (chain)
                await queue.ChainAsync([new RecordJob { Name = "first" }, new RecordJob { Name = "next" }], new DispatchOptions(), null, Token)
                    .ConfigureAwait(true);
            else
                batchId = await queue.BatchAsync(
                    new BatchDispatch("atomic", [new RecordJob { Name = "first" }]) { Then = new RecordJob { Name = "next" } },
                    new DispatchOptions(),
                    Token).ConfigureAwait(true);
            var (breakSql, repairSql) = chain
                ? ("""
                   create function framework.reject_push() returns trigger language plpgsql as $$
                   begin
                       raise exception 'push rejected';
                   end;
                   $$;
                   create trigger reject_push before insert on framework.jobs
                   for each row execute function framework.reject_push();
                   """,
                   "drop trigger reject_push on framework.jobs; drop function framework.reject_push();")
                : ("alter table framework.job_batches rename to unavailable_batches",
                   "alter table framework.unavailable_batches rename to job_batches");
            await ExecuteAsync(harness, breakSql).ConfigureAwait(true);
            var worker = new Worker(queue, new WorkerOptions { Tries = 2 });

            if (chain)
                await Assert.ThrowsAsync<PostgresException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
            else
            {
                var missing = await Assert.ThrowsAsync<Larasharp.Framework.Console.CommandFailedException>(() => worker.RunNextAsync(Token)).ConfigureAwait(true);
                Assert.Equal(PostgresErrorCodes.UndefinedTable, Assert.IsType<PostgresException>(missing.InnerException).SqlState);
                Assert.Contains("dotnet run --project app -- migrate", missing.Message, StringComparison.Ordinal);
            }
            Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));

            await ExecuteAsync(harness, repairSql).ConfigureAwait(true);
            await harness.AdvanceAsync(TimeSpan.FromSeconds(91)).ConfigureAwait(true);
            Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded], await Harness.StepsAsync(worker, 2).ConfigureAwait(true));
            Assert.Equal(["first:1", "first:2", "next:1"], harness.Journal.Entries);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            if (!chain)
                Assert.NotNull((await queue.Batches!.FindAsync(batchId, Token).ConfigureAwait(true))!.FinishedAt);
        });

    [Fact]
    public Task ForgetLoggedDeletesOnlyTheExactFailedRow() =>
        Harness.QueueAsync(Harness.Database, async (harness, _) =>
        {
            var failed = new DatabaseFailedJobStore(harness.Central!.Files, harness.Central.Databases);
            var payload = new JobPayload { Id = Guid.NewGuid(), Job = "example", Data = "{}", Attempts = 1, CreatedAt = harness.Time.GetUtcNow() };
            var mine = new FailedJob(payload.Id, "main", "default", payload, "mine", harness.Time.GetUtcNow());
            var rival = mine with { Payload = payload with { Attempts = 2 }, Exception = "rival" };

            Assert.False(await failed.ForgetLoggedAsync(mine, Token).ConfigureAwait(true));
            await failed.LogAsync(mine, Token).ConfigureAwait(true);
            await failed.LogAsync(rival, Token).ConfigureAwait(true);
            Assert.False(await failed.ForgetLoggedAsync(mine, Token).ConfigureAwait(true));
            Assert.Equal("rival", Assert.Single(await failed.ListAsync(payload.Id, Token).ConfigureAwait(true)).Exception);
            Assert.True(await failed.ForgetLoggedAsync(rival, Token).ConfigureAwait(true));
            Assert.Empty(await failed.ListAsync(payload.Id, Token).ConfigureAwait(true));
            await Assert.ThrowsAsync<ArgumentNullException>(() => failed.ForgetLoggedAsync(null!, Token)).ConfigureAwait(true);
        });

    [Fact]
    public Task PopTakesLowestIdAcrossReadyAndExpiredReservationsUsingReadyIndex() =>
        Harness.QueueAsync(Harness.Database, async (harness, _) =>
        {
            var driver = new DatabaseQueueDriver(harness.Central!.Files, harness.Central.Databases);
            var now = harness.Time.GetUtcNow();
            var first = new JobPayload { Id = Guid.NewGuid(), Job = "first", Data = "{}", CreatedAt = now };
            var second = new JobPayload { Id = Guid.NewGuid(), Job = "second", Data = "{}", CreatedAt = now };
            var delayed = new JobPayload { Id = Guid.NewGuid(), Job = "delayed", Data = "{}", CreatedAt = now };
            await driver.PushAsync(delayed, TimeSpan.FromHours(1), Token).ConfigureAwait(true);
            await driver.PushAsync(first, TimeSpan.Zero, Token).ConfigureAwait(true);
            await driver.PushAsync(second, TimeSpan.Zero, Token).ConfigureAwait(true);
            var retryAfter = TimeSpan.FromSeconds(30);

            Assert.Equal("first", (await driver.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true))!.Payload.Job);
            await Task.Delay(110, Token).ConfigureAwait(true);
            var reclaimed = await driver.PopAsync(["default"], TimeSpan.FromMilliseconds(100), Token).ConfigureAwait(true);
            Assert.Equal(("first", 2), (reclaimed!.Payload.Job, reclaimed.Payload.Attempts));
            Assert.Equal("second", (await driver.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true))!.Payload.Job);
            Assert.Null(await driver.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true));

            var readyIdx = await ScalarStringAsync(harness,
                "select indexdef from pg_indexes where schemaname = 'framework' and indexname = 'jobs_queue_ready'")
                .ConfigureAwait(true);
            Assert.Contains("(queue, id) WHERE (reserved_at IS NULL)", readyIdx, StringComparison.Ordinal);
        });

    private static Task<bool> DeleteOwnedAsync(IQueueDriver driver, ReservedJob job) =>
        driver.DeleteOwnedAsync(job, Token);

    private static async Task ExecuteAsync(Harness harness, string sql)
    {
        var command = harness.DataSource!.CreateCommand(sql);
        await using (command.ConfigureAwait(true))
            await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
    }

    private static async Task<string> ScalarStringAsync(Harness harness, string sql)
    {
        var command = harness.DataSource!.CreateCommand(sql);
        await using (command.ConfigureAwait(true))
            return (string)(await command.ExecuteScalarAsync(Token).ConfigureAwait(true))!;
    }
}
