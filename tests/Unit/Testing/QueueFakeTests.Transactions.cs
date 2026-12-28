using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Testing;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed partial class QueueFakeTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedBatchChangesBelongToTheirSavepoint(bool rollbackOuter)
    {
        var driver = new SqliteDatabaseDriver();
        var options = new SqliteConnectionOptions("default", ":memory:");
        using var db = new DatabaseConnection("default", driver, driver.CreateDataSource(options));
        var fake = new QueueFake(new JobRegistry());
        IBatchStore store = fake;
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();

        async Task Work(DatabaseTransaction transaction)
        {
            await store.CreateAsync(outer, "outer", 1, new BatchOptions(), Token).ConfigureAwait(true);
            async Task Nested(DatabaseTransaction nested)
            {
                await store.CreateAsync(inner, "inner", 1, new BatchOptions(), Token).ConfigureAwait(true);
                await store.AddAsync(outer, 1, Token).ConfigureAwait(true);
                Assert.NotNull(await store.FindAsync(inner, Token).ConfigureAwait(true));
                if (!rollbackOuter)
                    throw new InvalidOperationException("rollback inner");
            }

            if (rollbackOuter)
            {
                await db.TransactionAsync(Nested, cancellationToken: Token).ConfigureAwait(true);
                Assert.NotNull(await store.FindAsync(inner, Token).ConfigureAwait(true));
                throw new InvalidOperationException("rollback outer");
            }
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.TransactionAsync(Nested, cancellationToken: Token)).ConfigureAwait(true);
            Assert.Equal(outer, Assert.Single(fake.Batches).Id);
            Assert.Null(await store.FindAsync(inner, Token).ConfigureAwait(true));
            Assert.Equal(1, (await store.FindAsync(outer, Token).ConfigureAwait(true))!.TotalJobs);
        }

        if (rollbackOuter)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => db.TransactionAsync(Work, cancellationToken: Token));
            Assert.Equal("rollback outer", error.Message);
            fake.AssertNothingBatched();
        }
        else
        {
            await db.TransactionAsync(Work, cancellationToken: Token);
            Assert.Equal(outer, Assert.Single(fake.Batches).Id);
        }
    }

    [Fact]
    public async Task OverlappingTransactionsApplyChangesToTheLatestBatch()
    {
        IBatchStore store = new QueueFake(new JobRegistry());
        var id = Guid.NewGuid();
        await store.CreateAsync(id, "shared", 1, new BatchOptions(), Token);
        var first = new DeferredTransaction();
        var second = new DeferredTransaction();
        using (AmbientTransaction.Enter(first))
            await store.AddAsync(id, 2, Token);
        using (AmbientTransaction.Enter(second))
            Assert.Equal(4, (await store.AddAsync(id, 3, Token))!.TotalJobs);
        await first.CommitAsync(Token);
        using (AmbientTransaction.Enter(second))
            Assert.Equal(6, (await store.FindAsync(id, Token))!.TotalJobs);
        await second.CommitAsync(Token);
        Assert.Equal(6, (await store.FindAsync(id, Token))!.PendingJobs);
    }
}
