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
    public Task RouterThatControlOverlookedReadsTheRoutesAgainBeforeItServes() =>
        CellApp.RunInCellAsync(static app => MoveDuringFirstReportAsync(app, "framework.cell_instances"));

    /// <summary>
    /// The first report returns the revision that its insert saw at the start, so the old routes look current when a move commits during the insert.
    /// A trigger holds the insert there. A lock on the table itself holds the insert before it looks at the revision.
    /// </summary>
    [DatabaseFact]
    public Task RouterReadsTheRoutesAgainWhenItsFirstReportMissedAMove() => CellApp.RunInCellAsync(static async app =>
    {
        await app.ExecuteAsync("""
            create table public.gate ();
            create function public.wait_at_gate() returns trigger language plpgsql as
            'begin lock table public.gate in row exclusive mode; return new; end';
            create trigger wait_at_gate before insert on framework.cell_instances for each row execute function public.wait_at_gate()
            """).ConfigureAwait(false);
        await MoveDuringFirstReportAsync(app, "public.gate").ConfigureAwait(false);
    });

    /// <summary>The clock stands still, so the router has only one heartbeat to become ready.</summary>
    [DatabaseFact]
    public Task RouterBecomesReadyWhileTheRoutesChangeAllTheTime() => CellApp.RunInCellAsync(async app =>
    {
        using var stop = new CancellationTokenSource();
        const string revision = "select revision from framework.cell_routing";
        var before = (await app.ExecuteAsync(revision).ConfigureAwait(false)).Single();
        var changes = ChangeUntilAsync(app, stop.Token);
        await CellApp.WaitAsync(async () => (await app.ExecuteAsync(revision).ConfigureAwait(false)).Single() != before).ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, new ManualTime()).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);

        await RoutedCells.WaitUntilReadyAsync(router).ConfigureAwait(false);
        Assert.False(changes.IsCompleted);
        await stop.CancelAsync().ConfigureAwait(false);
        await changes.ConfigureAwait(false);
    });

    /// <summary>Moves a tenant while the first report of a router waits for a table. Control does not see this router, so it does not wait for it.</summary>
    private static async Task MoveDuringFirstReportAsync(CellApp app, string table)
    {
        var holder = await app.LockAsync($"{table} in share mode").ConfigureAwait(false);
        await using var holderLifetime = holder.ConfigureAwait(false);
        var router = await RoutedCells.StartRouterAsync(app, null).ConfigureAwait(false);
        await using var lifetime = router.ConfigureAwait(false);
        await CellApp.WaitAsync(async () =>
            (await app.ExecuteAsync($"select 1 from pg_locks where relation = '{table}'::regclass and not granted").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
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
    }

    private static async Task ChangeUntilAsync(CellApp app, CancellationToken stop)
    {
        var connection = new NpgsqlConnection(app.Workspace.Postgres);
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand("set synchronous_commit = off; update framework.cell_routing set revision = gen_random_uuid()", connection);
        while (!stop.IsCancellationRequested)
            await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
    }
}
