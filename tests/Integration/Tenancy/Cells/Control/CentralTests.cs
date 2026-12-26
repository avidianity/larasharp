using Larasharp.Framework.Tenancy.Cells;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Processes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control;

public sealed class CentralTests
{
    private const string Revision = "select revision from framework.cell_routing";

    [DatabaseFact]
    public Task ACellIsReadWithItsDescription() => CellApp.RunAsync(async app =>
    {
        var description = new ApplicationDescription(
            "1.0.0", new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal), ["mail"], new MigrationLists([], []));
        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.ExecuteAsync("insert into framework.cells (id, name, version_line, status) values (gen_random_uuid(), 'cell-b', '1.1', 'creating')").ConfigureAwait(false);
        await app.ExecuteAsync($"update framework.cells set database_server = 'east:5432', database_login = 'cell_a', description = '{description.WriteWithoutSql()}' where name = 'cell-a'").ConfigureAwait(false);

        await new ControlApp(app).LockAsync(async session =>
        {
            var cell = await CellRow.GetAsync(session.Sql, "cell-a", CellApp.Token).ConfigureAwait(false);
            Assert.Equal(("active", "1.0", "1.0.0", "http://cell-a", "east:5432", "cell_a"), (cell.Status, cell.VersionLine, cell.Version, cell.ApiUrl, cell.DatabaseServer, cell.DatabaseLogin));
            Assert.Equal(["mail"], cell.ReadDescription()!.Jobs);
            var cells = await CellRow.ListAsync(session.Sql, CellApp.Token).ConfigureAwait(false);
            Assert.Equal(["cell-a", "cell-b"], cells.Select(static found => found.Name));
            Assert.Equal((null, null, null), (cells[1].Version, cells[1].DatabaseLogin, cells[1].ReadDescription()));
            await Assert.ThrowsAsync<TenancyException>(() => CellRow.GetAsync(session.Sql, "cell-c", CellApp.Token)).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    /// <summary>
    /// A pooler answers with a process ID of its own. Here the server lies instead, because the tests have no pooler.
    /// The control tool searches only the schema of the system, so the lie must be there. Each database has its own functions.
    /// </summary>
    [DatabaseFact]
    public Task AConnectionPoolerIsRefused() => CellApp.RunAsync(async app =>
    {
        await app.ExecuteAsync("""
            create or replace function pg_catalog.pg_backend_pid() returns integer language sql stable parallel restricted strict as 'select 1'
            """).ConfigureAwait(false);

        var error = await Assert.ThrowsAsync<TenancyException>(() => new ControlApp(app).LockAsync(static _ => Task.CompletedTask)).ConfigureAwait(false);

        Assert.Contains("connection pooler", error.Message, StringComparison.Ordinal);
        Assert.Empty(await app.ExecuteAsync("select 1 from pg_locks where locktype = 'advisory' and objid = 792640035 and database = (select oid from pg_database where datname = current_database())").ConfigureAwait(false));
    });

    /// <summary>Cells run different versions side by side, and one of them can be newer than the control tool.</summary>
    [DatabaseFact]
    public Task ADescriptionOfAnotherVersionStopsNoOtherCell() => CellApp.RunAsync(async app =>
    {
        await app.AddCellAsync("cell-a").ConfigureAwait(false);
        await app.AddCellAsync("cell-b").ConfigureAwait(false);
        await app.ExecuteAsync("""update framework.cells set description = case name when 'cell-a' then '{"version":"2.0.0","more":{"a":1}}'::jsonb else '{"jobs":7}' end""").ConfigureAwait(false);

        await new ControlApp(app).LockAsync(async session =>
        {
            var cells = await CellRow.ListAsync(session.Sql, CellApp.Token).ConfigureAwait(false);
            Assert.Equal("2.0.0", cells[0].ReadDescription()!.Version);
            Assert.Contains("'cell-b'", Assert.Throws<TenancyException>(cells[1].ReadDescription).Message, StringComparison.Ordinal);
        }).ConfigureAwait(false);
    });

    [DatabaseFact]
    public Task TheRevisionRisesOnlyWithItsTransaction() => CellApp.RunAsync(app => new ControlApp(app).LockAsync(async session =>
    {
        var before = await app.ExecuteAsync(Revision).ConfigureAwait(false);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CellRouting.RaiseAsync(session, CellApp.Token)).ConfigureAwait(false);
        await Assert.ThrowsAsync<TenancyException>(() => session.TransactionAsync<Guid>(async () =>
        {
            await CellRouting.RaiseAsync(session, CellApp.Token).ConfigureAwait(false);
            throw new TenancyException("Undo it.");
        }, CellApp.Token)).ConfigureAwait(false);
        Assert.Equal(before, await app.ExecuteAsync(Revision).ConfigureAwait(false));

        var after = await session.TransactionAsync(() => CellRouting.RaiseAsync(session, CellApp.Token), CellApp.Token).ConfigureAwait(false);
        Assert.NotEqual(before, [after.ToString()]);
        Assert.Equal([after.ToString()], await app.ExecuteAsync(Revision).ConfigureAwait(false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.TransactionAsync(
            () => session.TransactionAsync(() => Task.FromResult(1), CellApp.Token), CellApp.Token)).ConfigureAwait(false);

        await app.ExecuteAsync("delete from framework.cell_routing").ConfigureAwait(false);
        await Assert.ThrowsAsync<TenancyException>(() => session.TransactionAsync(
            () => CellRouting.RaiseAsync(session, CellApp.Token), CellApp.Token)).ConfigureAwait(false);
    }));

    /// <summary>The operator can only repair a lost row by hand, and no process may confirm the next change because of an old value.</summary>
    [DatabaseFact]
    public Task AfterTheRepairNobodyConfirmsAChangeThatItDoesNotKnow() => CellApp.RunInCellAsync(app => app.UseCellAsync("cell-a", async (_, _) =>
    {
        await app.ExecuteAsync("delete from framework.cell_routing").ConfigureAwait(false);
        await new ControlApp(app).LockAsync(async session =>
        {
            var lost = await Assert.ThrowsAsync<TenancyException>(() => session.TransactionAsync(
                () => CellRouting.RaiseAsync(session, CellApp.Token), CellApp.Token)).ConfigureAwait(false);
            await app.ExecuteAsync(lost.Message.Split(": ")[^1]).ConfigureAwait(false);

            var revision = await session.TransactionAsync(() => CellRouting.RaiseAsync(session, CellApp.Token), CellApp.Token).ConfigureAwait(false);
            var cell = await CellRow.GetAsync(session.Sql, "cell-a", CellApp.Token).ConfigureAwait(false);
            var process = Assert.Single(await ProcessRow.ListAsync(session.Sql, cell.Id, CellApp.Token).ConfigureAwait(false));
            Assert.NotNull(process.SeenRevision);
            Assert.Equal(ProcessStanding.Waiting, process.StandingAt(revision));
        }).ConfigureAwait(false);
    }));

    /// <summary>The server of the tests does not wait for its log by default.</summary>
    [DatabaseFact]
    public Task TheSessionWaitsForTheLogOfTheServer() => CellApp.RunAsync(app => new ControlApp(app).LockAsync(static async session => Assert.Equal(
        ["on"], await session.Sql.ListAsync("prepare_session", static reader => reader.GetString(4), CellApp.Token).ConfigureAwait(false))));

    [DatabaseFact]
    public Task ARouterWritesItsRowWithoutACell() => CellApp.RunInCellAsync(async app =>
    {
        var seen = Guid.NewGuid();
        var router = new CellProcess("", CellProcess.Router);
        await app.UseCellAsync("cell-a", async (services, _) =>
        {
            var directory = services.GetRequiredService<CellDirectory>();
            await app.ExecuteAsync("insert into framework.cell_instances (id, role, host, version, state, heartbeat_at) values (gen_random_uuid(), 'router', 'lost', '1', 'running', now() - interval '25 hours')").ConfigureAwait(false);
            var tenant = Guid.CreateVersion7();
            Assert.Single(await app.ExecuteAsync("select 1 from framework.cell_instances where role = 'router'").ConfigureAwait(false));
            var revision = await directory.BeatAsync(null, router, new CellState(seen, [tenant], IsStopping: true), CellApp.Token).ConfigureAwait(false);
            await directory.RemoveLostAsync(null, CellApp.Token).ConfigureAwait(false);
            Assert.Equal([$"{revision}"], await app.ExecuteAsync(Revision).ConfigureAwait(false));

            await new ControlApp(app).LockAsync(async session =>
            {
                var row = Assert.Single(await ProcessRow.ListAsync(session.Sql, cell: null, CellApp.Token).ConfigureAwait(false));
                Assert.Equal((router.Id, "router", router.Host, (Guid?)seen, true), (row.Id, row.Role, row.Host, row.SeenRevision, row.IsStopping));
                Assert.Equal(tenant, Assert.Single(row.Busy));
                Assert.InRange(row.Silence, TimeSpan.Zero, TimeSpan.FromMinutes(1));
                var cell = await CellRow.GetAsync(session.Sql, "cell-a", CellApp.Token).ConfigureAwait(false);
                Assert.Equal("command", Assert.Single(await ProcessRow.ListAsync(session.Sql, cell.Id, CellApp.Token).ConfigureAwait(false)).Role);
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });
}
