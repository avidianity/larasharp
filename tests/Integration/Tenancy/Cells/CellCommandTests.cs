using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using System.Text.Json;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Runs the commands of an application inside a cell.</summary>
[Trait("Category", "Integration")]
public sealed class CellCommandTests
{
    /// <summary>Each command is a new process, so it must know the tenants before its first use of one.</summary>
    [DatabaseFact]
    public Task CommandsWorkOnlyForTheTenantsOfTheCell() => CellApp.RunInCellAsync(async app =>
    {
        var output = await app.Workspace.RunAsync("tenant:migrate").ConfigureAwait(true);
        Assert.Contains("Done: aa", output, StringComparison.Ordinal);
        Assert.DoesNotContain("bb", output, StringComparison.Ordinal);

        var (exitCode, refusal) = await app.Workspace.TryRunAsync("tenant:run", "bb", "about").ConfigureAwait(true);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("Another installation works for tenant 'bb'.", refusal, StringComparison.Ordinal);
    });

    /// <summary>The control tools assign a new tenant to a cell first, and then the cell creates its database.</summary>
    [DatabaseFact]
    public Task TenantIsCreatedOnlyAfterItHasACell() => CellApp.RunInCellAsync(async app =>
    {
        string[] create = ["tenant:create", "dd", "--hostname=dd.example.com"];
        var (exitCode, refusal) = await app.Workspace.TryRunAsync(create).ConfigureAwait(true);
        Assert.NotEqual(0, exitCode);
        Assert.Contains("Tenant 'dd' is not assigned to this installation.", refusal, StringComparison.Ordinal);

        await app.ChangeRoutingAsync($"""
            insert into framework.tenants (id, code, name, time_zone, status, database_name, created_at, updated_at, cell_id)
            select gen_random_uuid(), 'dd', 'dd', 'UTC', 'provisioning', '{app.Workspace.DatabaseName("dd")}', now(), now(), id from framework.cells where name = 'cell-a'
            """).ConfigureAwait(true);
        await app.Workspace.RunAsync(create).ConfigureAwait(true);

        Assert.Equal(["active"], await app.ExecuteAsync("select status from framework.tenants where code = 'dd'").ConfigureAwait(true));
        Assert.Contains("Done: aa, dd", await app.Workspace.RunAsync("tenant:migrate").ConfigureAwait(true), StringComparison.Ordinal);
    });

    [DatabaseFact]
    public Task DescriptionNamesTheVersionButNoSecret() => CellApp.RunInCellAsync(async app =>
    {
        var output = await app.Workspace.RunAsync("cell:describe").ConfigureAwait(true);

        using var description = JsonDocument.Parse(output);
        var root = description.RootElement;
        Assert.NotEmpty(root.GetProperty("version").GetString()!);
        Assert.Equal(["APP_KEY", "JWT_SECRET", "FILESYSTEM_KEY", "BROADCAST_WEBSOCKET_SECRET"], root.GetProperty("keys").EnumerateObject().Select(static key => key.Name));
        Assert.Contains("AddItemJob", root.GetProperty("jobs").ToString(), StringComparison.Ordinal);
        Assert.Contains(Names("central"), static name => name.EndsWith("_create_cell_tables.sql", StringComparison.Ordinal));
        Assert.Contains("20260201000000_items.sql", Names("tenant"));
        Assert.All(root.GetProperty("migrations").GetProperty("tenant").EnumerateArray(), static migration =>
            Assert.True(migration.GetProperty("checksum").GetString()!.Length > 0 && migration.GetProperty("sql").GetString()!.Length > 0));
        var noTransaction = root.GetProperty("migrations").GetProperty("central").EnumerateArray()
            .Where(static migration => migration.GetProperty("no_transaction").GetBoolean())
            .Select(static migration => migration.GetProperty("name").GetString());
        Assert.Contains("20261222000000_jobs_ready_index.sql", noTransaction);
        foreach (var secret in (string[])[new string('k', 48), new string('f', 64), "base64:"])
            Assert.DoesNotContain(secret, output, StringComparison.Ordinal);

        IEnumerable<string> Names(string kind) => root.GetProperty("migrations").GetProperty(kind).EnumerateArray().Select(static migration => migration.GetProperty("name").GetString()!);
    });

    /// <summary>An empty description would let the deployment tool believe that the version has no migrations.</summary>
    [DatabaseFact]
    public Task DescriptionWithoutMigrationsIsRefused() => CellApp.RunInCellAsync(async app =>
    {
        Directory.Delete(app.Workspace.PathOf("database"), recursive: true);

        var (exitCode, refusal) = await app.Workspace.TryRunAsync("cell:describe").ConfigureAwait(true);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("has no migrations. Run cell:describe in the folder of the application", refusal, StringComparison.Ordinal);
    });

    /// <summary>After a deploy went back, the older version must start on the newer database.</summary>
    [DatabaseFact]
    public Task MigrationOfAnOlderVersionChangesNothing() => CellApp.RunInCellAsync(async app =>
    {
        var file = app.Workspace.PathOf("database", "migrations", "pgsql", "20991231000000_newer.sql");
        await File.WriteAllTextAsync(file, "create table newer (id bigint primary key);", CellApp.Token).ConfigureAwait(true);
        await app.Workspace.RunAsync("cell:migrate").ConfigureAwait(true);
        Assert.Equal(["True"], await app.ExecuteAsync("select to_regclass('newer') is not null").ConfigureAwait(true));
        File.Delete(file);

        Assert.NotEqual(0, (await app.Workspace.TryRunAsync("migrate").ConfigureAwait(true)).ExitCode);
        await app.Workspace.RunAsync("cell:migrate").ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task PreparationRefusesEveryMoveThatIsNotReadyForThisCell() => CellApp.RunInCellAsync(async app =>
    {
        await RefusedAsync("other", "There is no move 'other'.").ConfigureAwait(true);
        var unknown = Guid.NewGuid().ToString();
        await RefusedAsync(unknown, $"There is no move '{unknown}'.").ConfigureAwait(true);
        var away = await app.HoldAsync("aa", "cell-b", "copying").ConfigureAwait(true);
        await RefusedAsync(away.ToString(), $"Move '{away}' goes to cell 'cell-b'. Run this command there.").ConfigureAwait(true);
        var early = await app.HoldAsync("bb", "cell-a").ConfigureAwait(true);
        await RefusedAsync(early.ToString(), $"Move '{early}' is in state 'closing'. A database is prepared only in state 'copying'.").ConfigureAwait(true);
        app.Set("APP_INSTANCE", "");
        await app.ExecuteAsync("update framework.cells set status = 'retired'").ConfigureAwait(true);
        await RefusedAsync(early.ToString(), "This command runs in a cell. Set APP_INSTANCE to the name of the cell.").ConfigureAwait(true);

        async Task RefusedAsync(string move, string message)
        {
            var (exitCode, output) = await app.Workspace.TryRunAsync("cell:prepare", move).ConfigureAwait(false);
            Assert.NotEqual(0, exitCode);
            Assert.Contains(message, output, StringComparison.Ordinal);
        }
    });

    /// <summary>The copy gets the migrations of the target, while the source stays as it was and the tenant stays held.</summary>
    [DatabaseFact]
    public Task PreparationMigratesOnlyTheCopyAndNeedsItsOwner() => CellApp.RunInCellAsync(async app =>
    {
        var (source, copy) = (app.Workspace.DatabaseName("bb"), app.Workspace.DatabaseName("bb-copy"));
        var login = await CellLogin.CreateAsync(app).ConfigureAwait(false);
        await using var lifetime = login.ConfigureAwait(false);
        await app.ExecuteAsync($"create database \"{copy}\" template \"{source}\" owner {login.Name}").ConfigureAwait(false);
        var move = await app.HoldAsync("bb", "cell-a", "copying", copy).ConfigureAwait(false);
        app.Workspace.AddMigration("20991231000000_extra", "create table extra (id bigint primary key);");
        app.Set("TENANCY_DB_USERNAME", login.Name);
        app.Set("TENANCY_DB_PASSWORD", login.Password);

        var (exitCode, output) = await app.Workspace.TryRunAsync("cell:prepare", move.ToString()).ConfigureAwait(false);
        Assert.NotEqual(0, exitCode);
        Assert.Contains($"Database '{copy}' has objects of another login. ", output, StringComparison.Ordinal);
        Assert.Contains($"alter table public.items owner to {login.Name};", output, StringComparison.Ordinal);
        Assert.Contains($"alter table framework.revoked_tokens owner to {login.Name};", output, StringComparison.Ordinal);

        await login.OwnAsync(copy).ConfigureAwait(false);
        Assert.Contains(
            $"Database '{copy}' of tenant 'bb' is ready for cell 'cell-a'.",
            await app.Workspace.RunAsync("cell:prepare", move.ToString()).ConfigureAwait(false),
            StringComparison.Ordinal);

        const string Extra = "select to_regclass('extra') is not null";
        Assert.Equal(["True"], await CellApp.QueryAsync(Extra, app.ServerOf(copy)).ConfigureAwait(false));
        Assert.Equal(["False"], await CellApp.QueryAsync(Extra, app.ServerOf(source)).ConfigureAwait(false));
        await app.UseCellAsync("cell-a", async (services, _) => await Assert.ThrowsAsync<TenantUnavailableException>(() =>
            TenancyWorkspace.InTenantAsync(services, "bb", static _ => Task.CompletedTask)).ConfigureAwait(false)).ConfigureAwait(false);
    });

    /// <summary>A process with the settings of another cell could migrate a database that this cell does not own.</summary>
    [DatabaseTheory]
    [InlineData("update framework.cells set database_server = 'other:5432' where name = 'cell-a'", "", "Cell 'cell-a' keeps its tenant databases on server 'other:5432'.")]
    [InlineData("update framework.cells set status = 'retired' where name = 'cell-a'", "", "Cell 'cell-a' is retired, and its name is not used again.")]
    [InlineData("select 1", "sync", "Cells keep their jobs in the central database. Set QUEUE_CONNECTION=database.")]
    public Task PreparationIsRefusedAfterAFailedStart(string change, string queue, string message) => CellApp.RunInCellAsync(async app =>
    {
        var copy = app.Workspace.DatabaseName("bb-copy");
        await app.ExecuteAsync($"create database \"{copy}\" template \"{app.Workspace.DatabaseName("bb")}\"").ConfigureAwait(false);
        var move = await app.HoldAsync("bb", "cell-a", "copying", copy).ConfigureAwait(false);
        app.Workspace.AddMigration("20991231000000_extra", "create table extra (id bigint primary key);");
        await app.ExecuteAsync(change).ConfigureAwait(false);
        if (queue.Length > 0)
            app.Set("QUEUE_CONNECTION", queue);

        var (exitCode, output) = await app.Workspace.TryRunAsync("cell:prepare", move.ToString()).ConfigureAwait(false);

        Assert.NotEqual(0, exitCode);
        Assert.Contains(message, output, StringComparison.Ordinal);
        Assert.Equal(["False"], await CellApp.QueryAsync("select to_regclass('extra') is not null", app.ServerOf(copy)).ConfigureAwait(false));
    });
}
