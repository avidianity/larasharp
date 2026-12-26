using Larasharp.Tests.Integration.Tenancy.Cells.Router;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Requests without a tenant go to one active cell, so a cell ends only when a real router chose another one.</summary>
public sealed class CellRouterTests
{
    private static readonly string[] CellNames = ["cell-a", "cell-b"];

    [DatabaseTheory]
    [InlineData("cell:drain")]
    [InlineData("cell:retire")]
    public Task TheRouterUsesTheChangeBeforeTheCommandEnds(string command) => CellTool.RunAsync(CellNames, async tool =>
    {
        var router = await StartAsync(tool).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        var (used, other) = Order(router);

        await tool.SucceedAsync(command, used).ConfigureAwait(false);
        Assert.Equal($"http://{other}:8080", router.Table.Last!.DefaultAddress);

        // Another transaction holds the row of the router, so it cannot confirm the next change.
        var holder = await HoldAsync(tool).ConfigureAwait(false);
        Task<string> work;
        await using (holder.ConfigureAwait(false))
        {
            work = tool.SucceedAsync(command, other);
            await WaitForStepAsync(tool).ConfigureAwait(false);
            await CellApp.WaitAsync(() => Task.FromResult(router.Table.Last!.DefaultAddress is null)).ConfigureAwait(false);
            Assert.False(work.IsCompleted);
        }

        await work.ConfigureAwait(false);
    });

    [DatabaseFact]
    public async Task ARouterThatDoesNotFollowIsNamedAndBlocksNobody()
    {
        var time = new ManualTimeModule();
        await CellTool.RunAsync(CellNames, async tool =>
        {
            var router = await StartAsync(tool).ConfigureAwait(false);
            await using var lifetime = router.ConfigureAwait(false);
            var (used, _) = Order(router);
            var holder = await HoldAsync(tool).ConfigureAwait(false);
            await using (holder.ConfigureAwait(false))
            {
                var work = tool.FailAsync("cell:drain", used);
                await WaitForStepAsync(tool).ConfigureAwait(false);
                await AdvanceUntilAsync(work, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                Assert.Contains("(router on ", await work.ConfigureAwait(false), StringComparison.Ordinal);
                Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
                Assert.Equal("draining", await tool.StatusAsync(used).ConfigureAwait(false));
            }

            var repeat = tool.SucceedAsync("cell:drain", used);

            // The clock runs about as fast as the real one, so the router has time to follow.
            await AdvanceUntilAsync(repeat, TimeSpan.FromMilliseconds(20)).ConfigureAwait(false);
            await repeat.ConfigureAwait(false);
        }, time).ConfigureAwait(false);

        // Every wait of the tool sleeps on this clock.
        Task AdvanceUntilAsync(Task work, TimeSpan step) => CellApp.WaitAsync(() =>
        {
            time.Clock.Advance(step);
            return Task.FromResult(work.IsCompleted);
        });
    }

    private static async Task<RouterApp> StartAsync(CellTool tool)
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        foreach (var cell in CellNames)
            await tool.SucceedAsync(tool.CreateArguments(cell)).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(tool.App, null).ConfigureAwait(false);
        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        await CellApp.WaitAsync(async () => (await tool.App.ExecuteAsync("select 1 from framework.cell_instances where seen_revision is not null").ConfigureAwait(false)).Length == 1).ConfigureAwait(false);
        return router;
    }

    /// <summary>Finds the cell that gets the requests without a tenant, and the other one.</summary>
    private static (string Used, string Other) Order(RouterApp router) =>
        router.Table.Last!.DefaultAddress == $"http://{CellNames[0]}:8080" ? (CellNames[0], CellNames[1]) : (CellNames[1], CellNames[0]);

    private static async Task<NpgsqlConnection> HoldAsync(CellTool tool)
    {
        var holder = new NpgsqlConnection(tool.App.ServerOf(tool.CentralDatabase));
        await holder.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var hold = new NpgsqlCommand("begin; select id from framework.cell_instances for update", holder);
        await hold.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        return holder;
    }

    private static Task WaitForStepAsync(CellTool tool) => CellApp.WaitAsync(async () =>
        (await tool.App.ExecuteAsync("select 1 from framework.operations where status = 'running' and step like 'wait for the routers%'").ConfigureAwait(false)).Length == 1);
}
