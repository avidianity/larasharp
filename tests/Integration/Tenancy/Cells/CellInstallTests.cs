using Larasharp.Framework.OAuth;
using Larasharp.Framework.OAuth.Tokens;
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
    public Task InstallAddsItsMigrationsOnceAndAfterTheOthers() => CellApp.RunInstalledAsync(async app =>
    {
        var central = Files(app, "database");
        Assert.EndsWith("_create_cell_tables.sql", central[^1], StringComparison.Ordinal);
        Assert.Contains(central[..^1], static file => file.EndsWith("_create_tenancy_tables.sql", StringComparison.Ordinal));
        Assert.EndsWith("_create_revoked_tokens.sql", Assert.Single(Files(app, "database", "tenant"), static file => file.Contains("revoked", StringComparison.Ordinal)), StringComparison.Ordinal);

        Assert.Contains("already exists", await app.Workspace.RunAsync("cell:install").ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Equal(central, Files(app, "database"));
    });

    /// <summary>One command adds the tables of every package, in an order in which they can be created.</summary>
    [DatabaseFact]
    public Task PublishAddsTheMigrationsOfEveryPackage() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        File.Delete(Assert.Single(Directory.GetFiles(app.PathOf("database", "tenant", "migrations", "pgsql"), "*_history.sql")));
        var output = await app.RunAsync("migrations:publish").ConfigureAwait(true);
        Assert.EndsWith(
            "Next, run 'migrate'.\nFor the tenant migrations, run 'tenant:install' and then 'tenant:migrate'.", output.ReplaceLineEndings("\n").TrimEnd(), StringComparison.Ordinal);
        Assert.Matches("The migration already exists: [0-9]{14}_create_tenancy_tables.sql", output);
        foreach (var file in (string[])["database/migrations/pgsql/[0-9]{14}_create_cell_tables.sql", "database/tenant/migrations/pgsql/[0-9]{14}_create_revoked_tokens.sql",
            "database/tenant/migrations/pgsql/[0-9]{14}_create_oauth_tables.sql"])
            Assert.Matches("Created " + file, output);

        // The tables of OAuth need the history functions, which only this command copies.
        await app.RunAsync("migrate").ConfigureAwait(true);
        await app.RunAsync("tenant:install").ConfigureAwait(true);
        await app.RunAsync("tenant:migrate").ConfigureAwait(true);
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        Assert.Contains("already exists", await app.RunAsync("cell:install").ConfigureAwait(true), StringComparison.Ordinal);
        Assert.Contains("There is nothing to publish.", await app.RunAsync("migrations:publish").ConfigureAwait(true), StringComparison.Ordinal);
    }, CellApp.Environment + "\nOAUTH_CONSENT_URL=https://app.example.com/consent\nOAUTH_PRIVATE_KEY=" + SigningKeys.Generate(),
        new OAuthServiceProvider(), new CellsTenancyServiceProvider());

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
    [InlineData("update framework.cells set database_login = null", "cells_serving_is_complete")]
    [InlineData(Cell + "(gen_random_uuid(), 'cell-a', '1.0', 'creating')", "cells_name_key")]
    [InlineData("insert into framework.operations (id, action, input, requested_by) values (gen_random_uuid(), 'other', '{}', 'test')", "operations_action_check")]
    [InlineData("insert into framework.cell_routing (id) values (false)", "cell_routing_id_check")]
    [InlineData("insert into framework.cell_routing default values", "cell_routing_pkey")]
    [InlineData("insert into framework.cell_instances (id, role, host, version, state) values (gen_random_uuid(), 'serve', 'c', '1', 'running')", "cell_instances_only_routers_have_no_cell")]
    [InlineData("update framework.tenant_moves set target_cell_id = source_cell_id", "tenant_moves_changes_the_cell")]
    [InlineData("update framework.tenant_moves set target_database = source_database", "tenant_moves_changes_the_database")]
    [InlineData("update framework.tenant_moves set target_database = source_database, source_server = 'DB:5432', target_server = 'db:5432'", "tenant_moves_changes_the_database")]
    [InlineData("update framework.tenant_moves set state = 'switched'", "tenant_moves_switch_has_a_time")]
    [InlineData("insert into framework.operations (id, action, input, requested_by) values ('00000000-0000-0000-0000-000000000001', 'tenant.move', '{}', 'test'); insert into framework.tenant_moves select (jsonb_populate_record(moves, '{\"id\": \"00000000-0000-0000-0000-000000000001\", \"operation_id\": \"00000000-0000-0000-0000-000000000001\"}')).* from framework.tenant_moves as moves", "tenant_moves_one_open")]
    public Task TablesRefuseWrongRows(string sql, string rule) => CellApp.RunInCellAsync(async app =>
    {
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(true);

        var error = await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync(sql)).ConfigureAwait(true);

        Assert.Equal(rule, error.ConstraintName);
    });

    /// <summary>The control tools write these rows, and <c>cell:switch</c> gets only a version and an address.</summary>
    [DatabaseFact]
    public Task TablesAcceptThePlannedActions() => CellApp.RunInCellAsync(async app =>
    {
        await app.ExecuteAsync(Cell + "(gen_random_uuid(), 'cell-new', '1.0', 'creating')").ConfigureAwait(true);
        await app.ExecuteAsync("update framework.cells set database_login = 'cell_new' where name = 'cell-new'").ConfigureAwait(true);
        await app.ExecuteAsync("update framework.cells set version = '1.0.1', api_url = 'http://cell-new', status = 'active' where name = 'cell-new'").ConfigureAwait(true);
        foreach (var action in (string[])["cell.create", "cell.switch", "cell.drain", "cell.retire", "tenant.create", "tenant.move", "tenant.drop-copy"])
            await app.ExecuteAsync($"insert into framework.operations (id, action, input, requested_by) values (gen_random_uuid(), '{action}', '{"{}"}', 'test')").ConfigureAwait(true);

        await app.HoldAsync("aa", "cell-b").ConfigureAwait(true);
        await app.ExecuteAsync("update framework.tenant_moves set target_database = source_database, target_server = 'db-2:5432'").ConfigureAwait(true);
        await app.ExecuteAsync("update framework.tenant_moves set source_server = 'db-1:5432'").ConfigureAwait(true);
    });

    /// <summary>A move that is tried again keeps its operation, but it needs a new database and so a new row.</summary>
    [DatabaseFact]
    public Task OneOperationHasOneMoveThatWasNotUndone() => CellApp.RunInCellAsync(async app =>
    {
        const string Again = """
            insert into framework.tenant_moves
            select (jsonb_populate_record(moves, jsonb_build_object('id', gen_random_uuid(), 'state', 'closing'))).*
            from framework.tenant_moves as moves limit 1
            """;
        await app.HoldAsync("aa", "cell-b").ConfigureAwait(true);
        await app.ExecuteAsync("update framework.tenant_moves set state = 'reverted'").ConfigureAwait(true);
        await app.ExecuteAsync(Again).ConfigureAwait(true);

        await app.ExecuteAsync("update framework.tenant_moves set state = 'done', switched_at = now() where state = 'closing'").ConfigureAwait(true);
        var error = await Assert.ThrowsAsync<PostgresException>(() => app.ExecuteAsync(Again)).ConfigureAwait(true);

        Assert.Equal("tenant_moves_one_of_an_operation", error.ConstraintName);
    });

    /// <summary>The columns of the tenants must go too, or the old migration of the tenants could not be undone.</summary>
    [DatabaseFact]
    public Task MigrationsCanBeUndoneAndAppliedAgain() => CellApp.RunInstalledAsync(async app =>
    {
        const string Central = """
            select table_name from information_schema.tables where table_schema = 'framework' and table_name ~ '^(cell|operation|tenant_m|revoked)'
            union all
            select column_name from information_schema.columns where table_name = 'tenants' and column_name in ('cell_id', 'move_id')
            """;
        const string Tenant = "select 1 from pg_tables where tablename = 'revoked_tokens'";
        await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(true);
        var server = app.ServerOf(app.Workspace.DatabaseName("aa"));
        var before = await app.ExecuteAsync(Central).ConfigureAwait(true);
        Assert.Equal(9, before.Length);

        await app.Workspace.RunAsync("tenant:migrate:rollback", "--step=1").ConfigureAwait(true);
        await app.Workspace.RunAsync("migrate:rollback", "--step=1").ConfigureAwait(true);
        Assert.Empty(await app.ExecuteAsync(Central).ConfigureAwait(true));
        Assert.Empty(await CellApp.QueryAsync(Tenant, server).ConfigureAwait(true));
        Assert.Contains("aa.example.com", await app.Workspace.RunAsync("tenant:list").ConfigureAwait(true), StringComparison.Ordinal);

        await app.Workspace.RunAsync("migrate").ConfigureAwait(true);
        await app.Workspace.RunAsync("tenant:migrate").ConfigureAwait(true);
        Assert.Equal(before.Order(), (await app.ExecuteAsync(Central).ConfigureAwait(true)).Order());
        Assert.Single(await CellApp.QueryAsync(Tenant, server).ConfigureAwait(true));
    });

    private static string[] Files(CellApp app, params string[] folder) =>
        [.. Directory.GetFiles(app.Workspace.PathOf([.. folder, "migrations", "pgsql"])).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];
}
