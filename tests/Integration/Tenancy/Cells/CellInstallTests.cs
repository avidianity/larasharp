using Larasharp.Framework.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Installs the package, and checks the rules of its tables.</summary>
[Trait("Category", "Integration")]
public sealed class CellInstallTests
{
    private const string Cell = "insert into framework.cells (id, name, version_line, status) values ";

    [DatabaseFact]
    public Task InstallAddsItsMigrationsOnceAndAfterTheOthers() => CellApp.RunAsync(async app =>
    {
        var central = Files(app, "database");
        Assert.EndsWith("_create_cell_tables.sql", central[^1], StringComparison.Ordinal);
        Assert.Contains(central[..^1], static file => file.EndsWith("_create_tenancy_tables.sql", StringComparison.Ordinal));
        Assert.EndsWith("_create_revoked_tokens.sql", Assert.Single(Files(app, "database", "tenant"), static file => file.Contains("revoked", StringComparison.Ordinal)), StringComparison.Ordinal);

        Assert.Contains("already exists", await app.Workspace.RunAsync("cell:install").ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Equal(central, Files(app, "database"));
    });

    [Fact]
    public Task InstallNeedsPostgres() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        foreach (var command in (string[])["cell:install", "cell:migrate", "cell:describe"])
        {
            var (exitCode, output) = await app.TryRunAsync(command).ConfigureAwait(true);
            Assert.NotEqual(0, exitCode);
            Assert.Contains("Cells need PostgreSQL. Set DB_CONNECTION=pgsql.", output, StringComparison.Ordinal);
        }
    }, modules: new CellsTenancyServiceProvider());

    [DatabaseFact]
    public Task InstallNeedsTheTablesOfTheTenants() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        File.Delete(Directory.GetFiles(app.PathOf("database", "migrations", "pgsql"), "*_create_tenancy_tables.sql").Single());
        var (exitCode, output) = await app.TryRunAsync("cell:install").ConfigureAwait(true);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("The migration of the tenants is missing. Run 'tenant:install' first.", output, StringComparison.Ordinal);
    }, CellApp.Environment, new CellsTenancyServiceProvider());

    /// <summary>The last insert of each sample breaks the named rule.</summary>
    [DatabaseTheory]
    [InlineData(Cell + "(gen_random_uuid(), 'Bad name', '1.0', 'creating')", "cells_name_check")]
    [InlineData(Cell + "(gen_random_uuid(), 'cell-z', '1', 'creating')", "cells_version_line_check")]
    [InlineData(Cell + "(gen_random_uuid(), 'cell-z', '1.0', 'gone')", "cells_status_check")]
    [InlineData(Cell + "(gen_random_uuid(), 'cell-z', '1.0', 'active')", "cells_serving_is_complete")]
    [InlineData(Cell + "(gen_random_uuid(), 'cell-a', '1.0', 'creating')", "cells_name_key")]
    [InlineData("insert into framework.operations (id, action, input, requested_by) values (gen_random_uuid(), 'other', '{}', 'test')", "operations_action_check")]
    [InlineData("insert into framework.cell_routing (id, revision) values (false, 2)", "cell_routing_id_check")]
    [InlineData("insert into framework.cell_routing (revision) values (2)", "cell_routing_pkey")]
    [InlineData("insert into framework.cell_instances (id, role, host, version, state) values (gen_random_uuid(), 'serve', 'c', '1', 'running')", "cell_instances_only_routers_have_no_cell")]
    [InlineData("update framework.tenant_moves set target_cell_id = source_cell_id", "tenant_moves_changes_the_cell")]
    [InlineData("update framework.tenant_moves set state = 'switched'", "tenant_moves_switch_has_a_time")]
    [InlineData("insert into framework.operations (id, action, input, requested_by) values ('00000000-0000-0000-0000-000000000001', 'tenant.move', '{}', 'test'); insert into framework.tenant_moves select (jsonb_populate_record(moves, '{\"id\": \"00000000-0000-0000-0000-000000000001\", \"operation_id\": \"00000000-0000-0000-0000-000000000001\"}')).* from framework.tenant_moves as moves", "tenant_moves_one_open")]
    public Task TablesRefuseWrongRows(string sql, string rule) => CellApp.RunInCellAsync(async app =>
    {
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(true);

        var error = await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync(sql)).ConfigureAwait(true);

        Assert.Equal(rule, error.ConstraintName);
    });

    private static string[] Files(CellApp app, params string[] folder) =>
        [.. Directory.GetFiles(app.Workspace.PathOf([.. folder, "migrations", "pgsql"])).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
}
