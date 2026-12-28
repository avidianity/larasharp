using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

/// <summary>The shared driver contract, run against every durable driver.</summary>
[Trait("Category", "Integration")]
public sealed class QueueDriverTests
{
    private static readonly string[] UniqueKeys = ["report", "report", "other"];

    private static readonly HashSet<string> BatchCallbacks = ["then:1", "finally:1", "catch:1", "batch-cancelled"];

    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task RedisCountsReservationsWithoutEditingNestedPayloads() => Harness.QueueAsync(Harness.Redis, async (harness, queue) =>
    {
        var driver = queue.Connection(null).Driver;
        var child = new JobPayload { Id = Guid.NewGuid(), Job = "child", Data = "{}", Attempts = 9 };
        var raw = $$"""{"chain":[{{PayloadJson.Write(child)}}],"attempts":3,"id":"{{Guid.NewGuid()}}","job":"parent","data":"{}"}""";
        await harness.RedisDatabase!.ListRightPushAsync($"{harness.Schema}:queues:{{default}}", raw).ConfigureAwait(true);
        var lifetime = TimeSpan.FromSeconds(2);
        var first = await ReserveAsync(4).ConfigureAwait(true);
        await driver.PostponeAsync(first, TimeSpan.Zero, Token).ConfigureAwait(true);
        var second = await ReserveAsync(4).ConfigureAwait(true);
        await driver.ReleaseAsync(second, TimeSpan.Zero, Token).ConfigureAwait(true);
        await ReserveAsync(5).ConfigureAwait(true);
        harness.Time.Advance(lifetime);
        await ReserveAsync(6).ConfigureAwait(true);

        async Task<Framework.Queue.Contracts.ReservedJob> ReserveAsync(int attempts)
        {
            var job = await driver.PopAsync(["default"], lifetime, Token).ConfigureAwait(true);
            Assert.NotNull(job);
            Assert.Equal(attempts, job.Payload.Attempts);
            Assert.Equal(9, Assert.Single(job.Payload.Chain).Attempts);
            return job;
        }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task FastWorkerCannotTakeJobEarly(bool delayed) => Harness.QueueAsync(Harness.Database, async (harness, queue) =>
    {
        var driver = queue.Connection(null).Driver;
        var lifetime = TimeSpan.FromSeconds(4);
        await queue.DispatchAsync(new RecordJob { Name = "clock" },
            new DispatchOptions { Delay = delayed ? lifetime : TimeSpan.Zero }, Token).ConfigureAwait(true);
        if (!delayed)
            Assert.NotNull(await driver.PopAsync(["default"], lifetime, Token).ConfigureAwait(true));
        harness.Time.Advance(TimeSpan.FromSeconds(5));
        Assert.Null(await driver.PopAsync(["default"], lifetime, Token).ConfigureAwait(true));
    });

    [Fact]
    public Task RedisCountsEachJobOnceDuringConcurrentReservations() => Harness.QueueAsync(Harness.Redis, async (_, queue) =>
    {
        var driver = queue.Connection(null).Driver;
        for (var attempt = 0; attempt < 12; attempt++)
        {
            await queue.DispatchAsync(new RecordJob { Name = "moving" }, Token).ConfigureAwait(true);
            var count = driver.SizeAsync("default", Token);
            var job = await driver.PopAsync(["default"], TimeSpan.FromMinutes(1), Token).ConfigureAwait(true);
            Assert.Equal(1, await count.ConfigureAwait(true));
            Assert.NotNull(job);
            await driver.DeleteAsync(job, Token).ConfigureAwait(true);
        }
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task SatisfiesTheQueueDriverContract(string driver) => Harness.QueueAsync(driver, (harness, queue) =>
        DriverContracts.VerifyQueueDriverAsync(
            () => queue.Connection(null).Driver,
            advanceTime: harness.AdvanceAsync,
            cancellationToken: Token));

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task StoresReservesAndDeletesInOrder(string driver) => Harness.QueueAsync(driver, async (_, queue) =>
    {
        await Harness.DispatchAsync(queue, new RecordJob { Name = "first" }, new RecordJob { Name = "second" }).ConfigureAwait(true);
        Assert.Equal(2, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        var store = queue.Connection(null).Driver;
        var reserved = await store.PopAsync(["default"], TimeSpan.FromSeconds(90), Token).ConfigureAwait(true);
        Assert.Equal(1, reserved!.Payload.Attempts);
        Assert.Contains("first", reserved.Payload.Data, StringComparison.Ordinal);
        await store.DeleteAsync(reserved, Token).ConfigureAwait(true);
        Assert.Equal(1, await queue.SizeAsync("default", "main", Token).ConfigureAwait(true));
        await store.ClearAsync("default", Token).ConfigureAwait(true);
        Assert.Equal(0, await store.SizeAsync("default", Token).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task HonorsPriorityAndDelay(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await queue.DispatchAsync(new RecordJob { Name = "later" }, new DispatchOptions { Queue = "high", Delay = TimeSpan.FromMinutes(1) }, Token)
            .ConfigureAwait(true);
        await queue.DispatchAsync(new RecordJob { Name = "low" }, new DispatchOptions { Queue = "low" }, Token).ConfigureAwait(true);
        await queue.DispatchAsync(new RecordJob { Name = "high" }, new DispatchOptions { Queue = "high" }, Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Queues = ["high", "low"] });
        Assert.Equal([JobOutcome.Succeeded, JobOutcome.Succeeded, JobOutcome.None], await Harness.StepsAsync(worker, 3).ConfigureAwait(true));
        Assert.Equal(["high:1", "low:1"], harness.Journal.Entries);
        await harness.AdvanceAsync(TimeSpan.FromMinutes(1)).ConfigureAwait(true);
        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        Assert.Equal("later:1", harness.Journal.Entries[^1]);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task RedeliversAfterAWorkerDiesHoldingAReservation(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new RecordJob { Name = "orphan" }).ConfigureAwait(true);
        var store = queue.Connection(null).Driver;
        var abandoned = await store.PopAsync(["default"], TimeSpan.FromSeconds(90), Token).ConfigureAwait(true);
        var worker = new Worker(queue, new WorkerOptions { Tries = 3 });
        await harness.AdvanceAsync(TimeSpan.FromSeconds(89)).ConfigureAwait(true);
        Assert.Equal([JobOutcome.None], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        await harness.AdvanceAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(true);
        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(worker, 1).ConfigureAwait(true));
        await store.DeleteAsync(abandoned!, Token).ConfigureAwait(true);
        Assert.Equal(["orphan:2"], harness.Journal.Entries);
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task PostponedJobComesBackWithoutACountedAttempt(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await Harness.DispatchAsync(queue, new RecordJob { Name = "\"attempts\":7" }).ConfigureAwait(true);
        var (store, retryAfter) = (queue.Connection(null).Driver, TimeSpan.FromSeconds(90));
        for (var round = 0; round < 3; round++)
        {
            var reserved = await store.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true);
            Assert.Equal(1, reserved!.Payload.Attempts);
            await store.PostponeAsync(reserved, TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
            await store.PostponeAsync(reserved, TimeSpan.Zero, Token).ConfigureAwait(true);
            Assert.Null(await store.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true));
            await harness.AdvanceAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        }

        Assert.Equal([JobOutcome.Succeeded], await Harness.StepsAsync(new Worker(queue, new WorkerOptions()), 1).ConfigureAwait(true));
        Assert.Equal(["\"attempts\":7:1"], harness.Journal.Entries);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task ParallelPostponementsNeitherLoseNorDuplicateJobs(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var names = Enumerable.Range(0, 20).Select(static index => $"job {index:00}").ToArray();
        await Harness.DispatchAsync(queue, [.. names.Select(static name => new RecordJob { Name = name })]).ConfigureAwait(true);
        var (store, retryAfter) = (queue.Connection(null).Driver, TimeSpan.FromSeconds(90));
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(async () =>
        {
            for (var round = 0; round < 25; round++)
            {
                if (await store.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true) is not { } reserved)
                    continue;
                Assert.Equal(1, reserved.Payload.Attempts);
                await store.PostponeAsync(reserved, TimeSpan.Zero, Token).ConfigureAwait(true);
            }
        }, Token))).ConfigureAwait(true);
        Assert.Equal(names.Length, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));

        for (var index = 0; index < names.Length; index++)
        {
            var reserved = await store.PopAsync(["default"], retryAfter, Token).ConfigureAwait(true);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => store.PostponeAsync(reserved!, TimeSpan.FromSeconds(30), Token))).ConfigureAwait(true);
        }

        await harness.AdvanceAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(true);
        await Harness.StepsAsync(new Worker(queue, new WorkerOptions()), names.Length).ConfigureAwait(true);
        Assert.Equal(names.Select(static name => name + ":1"), harness.Journal.Entries.Order(StringComparer.Ordinal));
        Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task DropsDuplicateUniqueJobsUntilTheFirstFinishes(string driver) => Harness.QueueAsync(driver, async (_, queue) =>
    {
        var dispatched = new List<bool>();
        foreach (var key in UniqueKeys)
            dispatched.Add(await queue.DispatchAsync(new UniqueJob { Key = key }, Token).ConfigureAwait(true));
        Assert.Equal([true, false, true], dispatched);
        await Harness.StepsAsync(new Worker(queue, new WorkerOptions()), 1).ConfigureAwait(true);
        Assert.True(await queue.DispatchAsync(new UniqueJob { Key = "report" }, Token).ConfigureAwait(true));
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task RunsChainsInOrderAndStopsAtAFailure(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        await queue.ChainAsync([new RecordJob { Name = "a" }, new RecordJob { Name = "b" }], new DispatchOptions(), null, Token).ConfigureAwait(true);
        await queue.ChainAsync([new FlakyJob { Name = "x", MaxTries = 1 }, new RecordJob { Name = "never" }], new DispatchOptions(),
            new RecordJob { Name = "caught" }, Token).ConfigureAwait(true);
        await DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
        Assert.Equal(["a:1", "x:1", "failed:x:x broke", "b:1", "caught:1"], harness.Journal.Entries);
    });

    [Theory, MemberData(nameof(Harness.Durable), MemberType = typeof(Harness))]
    public Task RecordsBatchesAndRunsTheirCallbacks(string driver) => Harness.QueueAsync(driver, async (harness, queue) =>
    {
        var good = await queue.BatchAsync(new BatchDispatch("good", [new RecordJob { Name = "one" }, new RecordJob { Name = "two" }])
        {
            Then = new RecordJob { Name = "then" },
            Finally = new RecordJob { Name = "finally" },
        }, new DispatchOptions(), Token).ConfigureAwait(true);
        var bad = await queue.BatchAsync(new BatchDispatch("bad", [new FlakyJob { Name = "bad", MaxTries = 1 }, new ControlJob()])
        {
            Then = new RecordJob { Name = "never" },
            Catch = new RecordJob { Name = "catch" },
        }, new DispatchOptions(), Token).ConfigureAwait(true);
        await DrainAsync(new Worker(queue, new WorkerOptions())).ConfigureAwait(true);
        var finished = await queue.Batches!.FindAsync(good, Token).ConfigureAwait(true);
        Assert.Equal((0, 0), (finished!.PendingJobs, finished.FailedJobs));
        Assert.NotNull(finished.FinishedAt);
        var cancelled = await queue.Batches.FindAsync(bad, Token).ConfigureAwait(true);
        Assert.NotNull(cancelled!.CancelledAt);
        Assert.Equal(1, cancelled.FailedJobs);
        Assert.Subset(harness.Journal.Entries.ToHashSet(), BatchCallbacks);
        Assert.DoesNotContain("never:1", harness.Journal.Entries);
    });

    internal static async Task DrainAsync(Worker worker)
    {
        while (await worker.RunNextAsync(Token).ConfigureAwait(true) != JobOutcome.None)
        {
        }
    }
}
