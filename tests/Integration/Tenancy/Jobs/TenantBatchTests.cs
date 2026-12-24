using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Batches;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Jobs;

/// <summary>Mixes tenants in one batch, and breaks chains that run at once.</summary>
[Trait("Category", "Integration")]
public sealed class TenantBatchTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory]
    [InlineData("database")]
    [InlineData("redis")]
    public Task JobOfAnotherTenantInABatchKeepsItsOwnTenant(string connection) => TenantQueue.RunAsync("pgsql", connection, async app =>
    {
        var batch = Guid.Empty;
        await app.InTenantAsync("aa", async queue => batch = await queue.BatchAsync(
            new BatchDispatch("mixed", [new TenantJob { Name = "one" }])
            {
                Then = new TenantJob { Name = "then" },
                Finally = new TenantJob { Name = "finally" },
            }, new DispatchOptions(), Token).ConfigureAwait(true)).ConfigureAwait(true);
        await app.InTenantAsync("bb", queue => queue.AddToBatchAsync(batch, [new TenantJob { Name = "two" }], Token)).ConfigureAwait(true);
        await app.Queue.AddToBatchAsync(batch, [new TenantJob { Name = "three" }], Token).ConfigureAwait(true);

        await app.DrainAsync().ConfigureAwait(true);

        Assert.Equal(["finally:1", "one:1", "processed TenantJob", "processed TenantJob", "processed TenantJob", "then:1"], app.EntriesOf("aa"));
        Assert.Equal(["processed TenantJob", "two:1"], app.EntriesOf("bb"));
        Assert.Equal(["processed TenantJob", "three:1"], app.EntriesOf("central"));
        Assert.Equal(["finally", "one", "then"], await app.ItemsOfAsync("aa").ConfigureAwait(true));
        Assert.Equal(["two"], await app.ItemsOfAsync("bb").ConfigureAwait(true));
    });

    [DatabaseTheory]
    [InlineData("database")]
    [InlineData("redis")]
    public Task BatchesOfTwoTenantsInOneCentralTransactionStayInTheirTenants(string connection) => TenantQueue.RunAsync("pgsql", connection, async app =>
    {
        await app.Services.GetRequiredService<ITenancy>().RunCentralAsync(central => central.GetRequiredService<ICentralDatabase>().Connection.TransactionAsync(async _ =>
        {
            foreach (var code in Codes)
                await app.InTenantAsync(code, queue => queue.BatchAsync(
                    new BatchDispatch("same", [new TenantJob { Name = "bad", Failures = 1 }]) { Catch = new TenantJob { Name = "catch" } }, new DispatchOptions(), Token)).ConfigureAwait(true);
        }, cancellationToken: Token)).ConfigureAwait(true);

        await app.DrainAsync().ConfigureAwait(true);

        foreach (var code in Codes)
            Assert.Equal(["bad", "catch"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        Assert.Empty(app.EntriesOf("central"));
        Assert.Empty(app.EntriesOf("logs differ"));
    });

    [DatabaseTheory, EveryDatabase]
    public Task FailingSuccessorOfASyncChainIsReportedAndCaughtInItsTenant(string database) => TenantQueue.RunAsync(database, "sync", async app =>
    {
        foreach (var code in Codes)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => app.InTenantAsync(code, queue => ChainAsync(queue, new TenantJob { Name = "second", Failures = 1 }))).ConfigureAwait(true);
            Assert.Equal(
                ["caught:1", "failed second", "first:1", "processed TenantJob", "processed TenantJob", "reported second broke", "second:1"], app.EntriesOf(code));
            Assert.Equal(["caught", "first", "second"], await app.ItemsOfAsync(code).ConfigureAwait(true));
        }

        Assert.Empty(app.EntriesOf("central"));
    });

    [DatabaseTheory]
    [InlineData("pgsql")]
    public Task RefusedSuccessorAfterACommitIsReportedInItsTenant(string database) => TenantQueue.RunAsync(database, "sync", async app =>
    {
        await app.InTenantAsync("aa", queue => queue.DispatchAsync(new TenantJob { Name = "holder", Unique = "1" }, new DispatchOptions { Connection = "database" }, Token)).ConfigureAwait(true);
        await Assert.ThrowsAnyAsync<Exception>(() => TenancyWorkspace.InTenantAsync(app.Services, "aa", services =>
            services.GetRequiredService<IDatabaseConnection>().TransactionAsync(
                async _ =>
                {
                    await services.GetRequiredService<QueueManager>().ChainAsync(
                        [new TenantJob { Name = "first" }, new TenantJob { Name = "refused", Unique = "1" }],
                        new DispatchOptions { AfterCommit = true }, new TenantJob { Name = "caught" }, Token).ConfigureAwait(true);
                    Assert.DoesNotContain("first:1", app.EntriesOf("aa"));
                },
                cancellationToken: Token))).ConfigureAwait(true);

        Assert.Empty(app.EntriesOf("central"));
        Assert.Empty(app.EntriesOf("logs differ"));
        Assert.Contains("caught:1", app.EntriesOf("aa"));
        Assert.DoesNotContain("refused:1", app.EntriesOf("aa"));
        Assert.Equal(["caught", "first"], await app.ItemsOfAsync("aa").ConfigureAwait(true));
    });

    private static Task<bool> ChainAsync(QueueManager queue, TenantJob successor) =>
        queue.ChainAsync([new TenantJob { Name = "first" }, successor], new DispatchOptions(), new TenantJob { Name = "caught" }, Token);
}
