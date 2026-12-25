using Larasharp.Framework.Console.IO;
using Larasharp.Framework.Tenancy.Operations;
using Larasharp.Framework.Tenancy.Processes;
using Larasharp.Tests.Integration.Tenancy.Cells.Control;
using Larasharp.Tests.Support.Http;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Router;

/// <summary>Changes the routes while a router starts.</summary>
[Trait("Category", "Integration")]
public sealed class RouterReadinessTests
{
    /// <summary>Control does not wait for a router that has no row yet, so such a router must not serve what it read before.</summary>
    [DatabaseFact]
    public Task RouterThatControlOverlookedReadsTheRoutesAgainBeforeItServes() => CellApp.RunInCellAsync(async app =>
    {
        var holder = await app.LockAsync("framework.cell_instances in share mode").ConfigureAwait(false);
        await using var holderLifetime = holder.ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, null).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await CellApp.WaitAsync(() => Task.FromResult(router.Table.Last is not null)).ConfigureAwait(false);
        Assert.Equal("http://cell-a", router.Table.Last!.FindByCode("aa")?.Address);

        await app.AssignAsync("aa", "cell-b").ConfigureAwait(false);
        var revision = Guid.Parse((await app.ExecuteAsync("select revision from framework.cell_routing").ConfigureAwait(false)).Single());
        await new ControlApp(app).LockAsync(async session =>
        {
            using var output = new StringWriter();
            var run = new OperationRun(Guid.CreateVersion7(), session, new ConsoleOutput(output));
            Assert.Empty(await ProcessWait.ForRevisionAsync(run, cell: null, revision, TimeSpan.Zero, TimeProvider.System, CellApp.Token).ConfigureAwait(false));
        }).ConfigureAwait(false);
        Assert.False(router.Table.IsReady);
        await holder.CloseAsync().ConfigureAwait(false);

        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        Assert.Equal("http://cell-b", router.Table.Current?.FindByCode("aa")?.Address);
    });

    /// <summary>The clock stands still, so the router has only one heartbeat to become ready.</summary>
    [DatabaseFact]
    public Task RouterBecomesReadyWhileTheRoutesChangeAllTheTime() => CellApp.RunInCellAsync(async app =>
    {
        using var stop = new CancellationTokenSource();
        var changes = ChangeUntilAsync(app, stop.Token);
        var router = await RoutedCells.StartRouterAsync(app, new ManualTime()).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);

        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        Assert.True(await changes.ConfigureAwait(false) > 10);
    });

    private static async Task<int> ChangeUntilAsync(CellApp app, CancellationToken stop)
    {
        var connection = new NpgsqlConnection(app.Workspace.Postgres);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand("set synchronous_commit = off; update framework.cell_routing set revision = gen_random_uuid()", connection);
        var count = 0;
        for (; !stop.IsCancellationRequested; count++)
            await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        return count;
    }
}
