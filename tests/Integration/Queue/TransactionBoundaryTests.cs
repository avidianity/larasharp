using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Tests.Support.Queue;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Queue;

public sealed class TransactionBoundaryTests
{
    private static CancellationToken Token => Harness.Token;

    [Fact]
    public Task ValidatesTheStoredTimeoutAgainstReservation() => Harness.RunAsync(Harness.Memory, async harness =>
    {
        var queue = harness.Manager(retryAfter: TimeSpan.FromSeconds(5));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            queue.DispatchAsync(new SlowJob { Limit = TimeSpan.FromMilliseconds(4001) }, Token)).ConfigureAwait(true);
        Assert.True(await queue.DispatchAsync(new SlowJob { Limit = TimeSpan.FromSeconds(4) }, Token).ConfigureAwait(true));
    });

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallbackCanBorrowTheOnlyConnection(bool commit)
    {
        var settings = new NpgsqlConnectionStringBuilder(Harness.Setting("TEST_DATABASE_URL"))
        {
            Pooling = true, MaxPoolSize = 1, Timeout = 2,
        };
        var source = NpgsqlDataSource.Create(settings);
        await using var lifetime = source.ConfigureAwait(true);
        var ran = false;
        async Task BorrowAsync(CancellationToken token)
        {
            var connection = await source.OpenConnectionAsync(token).ConfigureAwait(true);
            await using var lease = connection.ConfigureAwait(true);
            ran = true;
        }
        async Task RunAsync() => await DatabaseTransaction.RunAsync(source, transaction =>
        {
            if (commit)
            {
                transaction.AfterCommit(BorrowAsync);
                return Task.CompletedTask;
            }
            transaction.AfterRollback(BorrowAsync);
            throw new InvalidOperationException("roll back");
        }, Token).ConfigureAwait(true);
        if (commit)
            await RunAsync().ConfigureAwait(true);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(RunAsync).ConfigureAwait(true);
        Assert.True(ran);
    }

    [Trait("Category", "Integration")]
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task OtherDataSourceWaitsForCommit(bool commit) => Harness.QueueAsync(Harness.Database, async (_, queue) =>
    {
        var source = NpgsqlDataSource.Create(Harness.Setting("TEST_DATABASE_URL"));
        await using var lifetime = source.ConfigureAwait(true);
        async Task RunAsync() => await DatabaseTransaction.RunAsync(source, async _ =>
        {
            await queue.DispatchAsync(new UniqueJob { Key = "first" }, Token).ConfigureAwait(true);
            await queue.BatchAsync(new BatchDispatch("other", [new RecordJob { Name = "second" }]),
                new DispatchOptions(), Token).ConfigureAwait(true);
            Assert.Equal(0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
            if (!commit)
                throw new InvalidOperationException("roll back");
        }, Token).ConfigureAwait(true);
        if (commit)
            await RunAsync().ConfigureAwait(true);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(RunAsync).ConfigureAwait(true);
        Assert.Equal(commit ? 2 : 0, await queue.SizeAsync(null, null, Token).ConfigureAwait(true));
    });
}
