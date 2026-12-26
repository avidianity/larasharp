using System.Text.Json.Nodes;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Deploys;

[Trait("Category", "Integration")]
public sealed class CellCheckTests
{
    private const string Pending = "20991231000000_pending";

    [DatabaseFact]
    public Task SafeMigrationsMayRunAndDangerousOnesMayNot() => DeployTool.RunAsync(async tool =>
    {
        await tool.Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await tool.Cell.CreateCompleteAsync("beta").ConfigureAwait(false);
        var state = await ReadStateAsync(tool).ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);

        await tool.AddMigrationAsync("central", Pending, "create table public.reports (id bigint primary key);").ConfigureAwait(false);
        await tool.AddMigrationAsync("tenant", Pending, "alter table items add column note text;").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        Assert.Contains("Version 1.0.1 may go to cell 'cell-a'. The check found no problem.", await tool.CheckAsync(0).ConfigureAwait(false), StringComparison.Ordinal);

        // The command reports all problems of all databases, and each kind only once.
        await tool.AddMigrationAsync("central", Pending, "drop table framework.jobs;").ConfigureAwait(false);
        await tool.AddMigrationAsync("tenant", Pending, "alter table items drop column name;").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion, static json => json["keys"]!["APP_KEY"] = new JsonArray("other")).ConfigureAwait(false);
        var output = await tool.CheckAsync(1).ConfigureAwait(false);
        Assert.Contains($"Migration '{Pending}.sql' must not run in the central database:", output, StringComparison.Ordinal);
        Assert.Contains($"Migration '{Pending}.sql' must not run in tenant 'acme', tenant 'beta':", output, StringComparison.Ordinal);
        Assert.Contains("does not know the key with which the running version 1.0.0 writes for APP_KEY", output, StringComparison.Ordinal);
        Assert.Contains("Version 1.0.1 must not go to cell 'cell-a'. The check found ", output, StringComparison.Ordinal);
        Assert.Equal(state, await ReadStateAsync(tool).ConfigureAwait(false));
    });

    /// <summary>A database that nobody can read could have a table that a migration breaks, so it is a problem and never left out.</summary>
    [DatabaseFact]
    public Task ADatabaseThatCannotBeReadIsAProblem() => DeployTool.RunAsync(async tool =>
    {
        await tool.Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        await tool.Cell.CreateCompleteAsync("beta").ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        var acme = await tool.Cell.DatabaseOfAsync("acme").ConfigureAwait(false);
        var beta = await tool.Cell.DatabaseOfAsync("beta").ConfigureAwait(false);

        await tool.App.ExecuteAsync($"alter database \"{acme}\" allow_connections false").ConfigureAwait(false);
        await tool.App.ExecuteAsync($"alter role {tool.Cell.Login.Name} in database \"{beta}\" set search_path = other").ConfigureAwait(false);
        await tool.AddMigrationAsync("tenant", Pending, "create table notes (id bigint primary key);").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        var output = await tool.CheckAsync(1).ConfigureAwait(false);
        Assert.Contains($"not complete for tenant 'acme': The database '{acme}' is closed", output, StringComparison.Ordinal);
        Assert.Contains($"not complete for tenant 'beta': The login '{tool.Cell.Login.Name}' or the database '{beta}' has a 'search_path' of its own", output, StringComparison.Ordinal);

        await tool.App.ExecuteAsync($"drop database \"{acme}\"").ConfigureAwait(false);
        Assert.Contains($"The database '{acme}' does not exist.", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);

        await tool.App.ExecuteAsync("update framework.cells set database_server = '127.0.0.1:1'").ConfigureAwait(false);
        tool.App.Set("CONTROL_SERVER_TENANTS", "postgresql://nobody:hidden@127.0.0.1:1");
        output = await tool.CheckAsync(1).ConfigureAwait(false);
        Assert.Contains("all other databases on server '127.0.0.1:1': The server did not answer.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", output, StringComparison.Ordinal);
    });

    /// <summary>The login of the cell owns the database, so it can put anything in the place of the table.</summary>
    [DatabaseFact]
    public Task NothingOfTheCellRuns() => DeployTool.RunAsync(async tool =>
    {
        await tool.Cell.CreateCompleteAsync("acme").ConfigureAwait(false);
        var database = tool.App.ServerOf(await tool.Cell.DatabaseOfAsync("acme").ConfigureAwait(false), tool.Cell.Login.Name, tool.Cell.Login.Password);
        await CellApp.QueryAsync("""
            create sequence public.ran;
            alter table public.migrations rename to real_migrations;
            create function public.run_me() returns text language sql volatile as 'select nextval(''public.ran'')::text';
            create view public.migrations as select 'a'::text as name, public.run_me() as checksum, 1 as batch
            """, database).ConfigureAwait(false);

        var output = await tool.CheckAsync(1).ConfigureAwait(false);

        Assert.Contains("is not an ordinary table, so the control tool does not read it.", output, StringComparison.Ordinal);
        Assert.Equal(["False"], await CellApp.QueryAsync("select is_called from public.ran", database).ConfigureAwait(false));
    });

    /// <summary>The database of a new tenant is empty or does not exist yet, so its first migrations need no check.</summary>
    [DatabaseFact]
    public Task ANewTenantStopsNothing() => DeployTool.RunAsync(async tool =>
    {
        Assert.Equal(0, (await tool.Cell.CreateAsync("acme").ConfigureAwait(false)).Code);
        await tool.CheckAsync(0).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"drop database \"{await tool.Cell.DatabaseOfAsync("acme").ConfigureAwait(false)}\" with (force)").ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
    });

    /// <summary>A deploy that goes back finds newer databases, and that is right as long as the old version knows all earlier migrations.</summary>
    [DatabaseFact]
    public Task ALowerVersionMayReturn() => DeployTool.RunAsync(async tool =>
    {
        var old = await tool.DescribeAsync(DeployTool.OldVersion).ConfigureAwait(false);
        await tool.AddMigrationAsync("central", Pending, "create table public.reports (id bigint primary key);").ConfigureAwait(false);
        await tool.App.Workspace.RunAsync("cell:migrate").ConfigureAwait(false);
        await tool.StoreAsync(await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false)).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set version = '1.0.1'").ConfigureAwait(false);
        await File.WriteAllTextAsync(tool.App.Workspace.PathOf("cell.json"), old, CellApp.Token).ConfigureAwait(false);

        Assert.Contains("Version 1.0.0 may go to cell 'cell-a'.", await tool.CheckAsync(0).ConfigureAwait(false), StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task TheLineAndTheCellMustFit() => DeployTool.RunAsync(async tool =>
    {
        await tool.AddMigrationAsync("central", Pending, "create table public.reports (id bigint primary key);").ConfigureAwait(false);
        await tool.DescribeAsync("1.1.0").ConfigureAwait(false);
        Assert.Contains("belongs to the line 1.1", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);

        // A cell of a newer line exists, so the older line gets no new migration.
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        await tool.App.AddCellAsync("cell-b").ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set version_line = '1.1', version = '1.1.0' where name = 'cell-b'").ConfigureAwait(false);
        await tool.StoreAsync(await tool.DescribeAsync("1.1.0").ConfigureAwait(false), "cell-b").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        Assert.Contains("The version line 1.0 gets no new migrations", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);

        await tool.App.ExecuteAsync("update framework.cells set status = 'retired' where name = 'cell-b'").ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set status = 'retired'").ConfigureAwait(false);
        Assert.Contains("Cell 'cell-a' is retired, so it gets no new version.", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);
    });

    /// <summary>Without the migrations of the running version, a table that it uses would look new.</summary>
    [DatabaseFact]
    public Task AnUnknownRunningVersionStopsAPendingMigration() => DeployTool.RunAsync(async tool =>
    {
        await tool.AddMigrationAsync("central", Pending, "create table public.reports (id bigint primary key);").ConfigureAwait(false);
        await tool.DescribeAsync(DeployTool.NewVersion).ConfigureAwait(false);
        await tool.CheckAsync(0).ConfigureAwait(false);
        await tool.App.ExecuteAsync("update framework.cells set description = null").ConfigureAwait(false);
        Assert.Contains("must not go to cell 'cell-a'", await tool.CheckAsync(1).ConfigureAwait(false), StringComparison.Ordinal);
    });

    private static async Task<string> ReadStateAsync(DeployTool tool) => string.Join('\n', await tool.App.ExecuteAsync("""
        select cells::text from framework.cells union all select tenants::text from framework.tenants
        union all select cell_routing::text from framework.cell_routing union all select operations::text from framework.operations
        """).ConfigureAwait(false));
}
