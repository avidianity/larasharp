using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Tests.Support.Queue;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

public sealed class TransactionTests
{
    private static CancellationToken Token => Harness.Token;

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(Harness.Database, false)]
    [InlineData(Harness.Database, true)]
    [InlineData(Harness.Redis, false)]
    public Task PublishesOnlyCommittedWork(string driver, bool afterCommit) => Harness.RunAsync(driver, async harness =>
    {
        var queue = harness.Manager(afterCommit: afterCommit);
        var source = harness.DataSource!;
        await DatabaseTransaction.RunAsync(source, async transaction =>
        {
            await Harness.InsertOrderAsync(transaction, 1).ConfigureAwait(true);
            await queue.DispatchAsync(new UniqueJob { Key = "receipt-1" }, Token).ConfigureAwait(true);
        }, Token).ConfigureAwait(true);
        Assert.Equal(1, await harness.CountOrdersAsync().ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseTransaction.RunAsync(source, async transaction =>
        {
            await Harness.InsertOrderAsync(transaction, 2).ConfigureAwait(true);
            await queue.DispatchAsync(new UniqueJob { Key = "receipt-2" }, Token).ConfigureAwait(true);
            throw new InvalidOperationException("payment declined");
        }, Token)).ConfigureAwait(true);
        Assert.Equal(1, await harness.CountOrdersAsync().ConfigureAwait(true));
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.True(await queue.DispatchAsync(new UniqueJob { Key = "receipt-2" }, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task WaitsForTheCommitBeforePushingToRedis() => Harness.RunAsync(Harness.Redis, async harness =>
    {
        var queue = harness.Manager();
        await DatabaseTransaction.RunAsync(harness.DataSource!, async _ =>
        {
            await queue.DispatchAsync(new RecordJob { Name = "after" }, Token).ConfigureAwait(true);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
        }, Token).ConfigureAwait(true);
        Assert.Equal(1, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Fact]
    public Task ClaimsEachJobOnceAcrossRacingWorkers() => Harness.RunAsync(Harness.Database, async harness =>
    {
        var queue = harness.Manager();
        foreach (var index in Enumerable.Range(0, 60))
            await queue.DispatchAsync(new RecordJob { Name = $"job{index}" }, Token).ConfigureAwait(true);
        var workers = Enumerable.Range(0, 8).Select(_ => QueueDriverTests.DrainAsync(new Worker(queue, new WorkerOptions())));
        await Task.WhenAll(workers).ConfigureAwait(true);
        Assert.Equal(60, harness.Journal.Entries.Count);
        Assert.Equal(60, harness.Journal.Entries.Distinct().Count());
        Assert.All(harness.Journal.Entries, entry => Assert.EndsWith(":1", entry, StringComparison.Ordinal));
    });

    [Fact]
    public Task RunsSyncJobsInlineAndDiscardsNullJobs() => Harness.RunAsync(Harness.Sync, async harness =>
    {
        var queue = harness.Manager();
        await queue.ChainAsync([new RecordJob { Name = "a" }, new RecordJob { Name = "b" }], new DispatchOptions(), null, Token).ConfigureAwait(true);
        Assert.Equal(["a:1", "b:1"], harness.Journal.Entries);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => queue.DispatchAsync(new FlakyJob { Name = "s" }, Token)).ConfigureAwait(true);
        Assert.Equal("s broke", failure.Message);
        Assert.Equal("failed:s:s broke", harness.Journal.Entries[^1]);
        var discarding = harness.Manager(new NullQueueDriver());
        Assert.True(await discarding.DispatchAsync(new RecordJob { Name = "gone" }, Token).ConfigureAwait(true));
        Assert.Equal(0, await discarding.SizeAsync(null, null, Token).ConfigureAwait(true));
        Assert.Equal(JobOutcome.None, await new Worker(discarding, new WorkerOptions()).RunNextAsync(Token).ConfigureAwait(true));
        Assert.Equal(4, harness.Journal.Entries.Count);
    });
}
