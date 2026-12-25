using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells;

/// <summary>Starts processes with wrong settings, and checks that each message says what to do.</summary>
[Trait("Category", "Integration")]
public sealed class CellStartupTests
{
    private const string UnnamedInstallation = "The central database has cells. Set APP_INSTANCE to the name of the cell that this installation runs.";

    [DatabaseTheory]
    [InlineData("QUEUE_CONNECTION", "sync", "Cells keep their jobs in the central database. Set QUEUE_CONNECTION=database.")]
    [InlineData("APP_MULTI_SERVER", "false", "The processes of a cell can run on several machines. Set APP_MULTI_SERVER=true, so the start checks that they share their state.")]
    [InlineData("TENANCY_DB_PORT", "1", "Cell 'cell-a' keeps its tenant databases on the server of the central database. Remove TENANCY_DB_HOST and TENANCY_DB_PORT.")]
    [InlineData("APP_INSTANCE", "cell-x", "There is no cell 'cell-x'. Correct APP_INSTANCE, or create the cell first.")]
    [InlineData("APP_INSTANCE", "cell-old", "Cell 'cell-old' is retired, and its name is not used again. Set APP_INSTANCE to another cell.")]
    public Task WrongSettingStopsAWorkerAndTheTenantsOfACommand(string setting, string value, string message) => CellApp.RunInCellAsync(async app =>
    {
        await app.AddCellAsync("cell-old", "retired").ConfigureAwait(true);
        app.Set(setting, value);

        await AssertRefusedAsync(app, message).ConfigureAwait(true);
    });

    /// <summary>The table names the server without a login, and each process gets the login from its own environment.</summary>
    [DatabaseFact]
    public Task CellCanKeepItsTenantDatabasesOnAnotherServer() => CellApp.RunInCellAsync(async app =>
    {
        var central = new NpgsqlConnectionStringBuilder(app.Workspace.Postgres);
        await app.ExecuteAsync($"update framework.cells set database_server = '{central.Host}:{central.Port}' where name = 'cell-a'").ConfigureAwait(true);
        await AssertRefusedAsync(
            app, $"Cell 'cell-a' keeps its tenant databases on server '{central.Host}:{central.Port}'. Set TENANCY_DB_HOST and TENANCY_DB_PORT to that server.").ConfigureAwait(true);

        app.Set("TENANCY_DB_HOST", central.Host!.ToUpperInvariant());

        await app.Workspace.RunAsync("tenant:migrate").ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task CellNeedsPostgres() => CellApp.RunInCellAsync(async app =>
    {
        app.Set("DB_CONNECTION", "sqlite");
        app.Set("DB_DATABASE", app.Workspace.PathOf("other.sqlite"));
        app.Set("QUEUE_CONNECTION", "sync");
        app.Set("CACHE_STORE", "array");
        app.Set("APP_MULTI_SERVER", "false");

        await AssertRefusedAsync(app, "Cells need PostgreSQL. Set DB_CONNECTION=pgsql.", usesTenant: false).ConfigureAwait(true);
    });

    /// <summary>A new deployment has the name before it has the tables, and only the migrations can create them.</summary>
    [DatabaseFact]
    public Task MissingTablesAreNamedAndCanBeCreated() => TenancyDrivers.RunAsync("pgsql", async workspace =>
    {
        var app = new CellApp(workspace);
        await workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        app.Set("APP_INSTANCE", "cell-a");
        await AssertRefusedAsync(app, "The tables of the cells do not exist. Run 'cell:install' and then 'migrate'.").ConfigureAwait(true);

        await workspace.RunAsync("cell:install").ConfigureAwait(true);
        await workspace.RunAsync("migrate").ConfigureAwait(true);

        await AssertRefusedAsync(app, "There is no cell 'cell-a'. Correct APP_INSTANCE, or create the cell first.").ConfigureAwait(true);
    }, CellApp.Environment, new CellsTenancyServiceProvider());

    /// <summary>An installation without a name would take the jobs and see the tenants of every cell.</summary>
    [DatabaseFact]
    public Task InstallationWithoutANameIsRefusedAsSoonAsThereIsACell() => CellApp.RunAsync(async app =>
    {
        await app.AddCellAsync("cell-old", "retired").ConfigureAwait(true);
        await app.Workspace.CreateTenantsAsync("aa").ConfigureAwait(true);
        Assert.Contains("aa.example.com", await app.Workspace.RunAsync("tenant:list").ConfigureAwait(true), StringComparison.Ordinal);

        await app.AddCellAsync("cell-a").ConfigureAwait(true);

        foreach (var command in (string[][])[["tenant:list"], ["queue:work", "--stop-when-empty"]])
        {
            var (exitCode, output) = await app.Workspace.TryRunAsync(command).ConfigureAwait(true);
            Assert.NotEqual(0, exitCode);
            Assert.Contains(UnnamedInstallation, output, StringComparison.Ordinal);
        }

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => TenancyWebApp.StartAsync(app.Workspace)).ConfigureAwait(true);
        Assert.Equal(UnnamedInstallation, error.Message);
        await app.Workspace.RunAsync("cell:migrate").ConfigureAwait(true);
    });

    /// <summary>The message must not contain the connection details, and must not hide that the server is the problem.</summary>
    [DatabaseTheory]
    [InlineData("cell-a", "Cell 'cell-a' could not read its tenants. Check that the central database runs and that the DB settings are correct.")]
    [InlineData("", "The application could not look for cells. Check that the central database runs and that the DB settings are correct.")]
    public Task LostDatabaseIsNamedAtTheStart(string cell, string message) => CellApp.RunInCellAsync(async app =>
    {
        app.Set("APP_INSTANCE", cell);
        app.Set("CACHE_STORE", "redis");
        app.Set("REDIS_CONNECTION", Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        app.Set("DB_PORT", "1");

        await AssertRefusedAsync(app, message, usesTenant: false).ConfigureAwait(true);
        Assert.Contains("cell:install", await app.Workspace.RunAsync("list").ConfigureAwait(true), StringComparison.Ordinal);
    });

    /// <summary>The row of a process that never served a tenant would keep every later move waiting.</summary>
    [DatabaseFact]
    public Task ProcessThatCannotStartLeavesNoRow() => CellApp.RunInCellAsync(async app =>
    {
        // The first heartbeat still works, and only reading the tenants after it fails.
        await app.ExecuteAsync("alter table framework.tenants rename to hidden").ConfigureAwait(true);
        app.Set("APP_INSTANCE", "cell-a");

        await Assert.ThrowsAsync<InvalidDataException>(() => TenancyWebApp.StartAsync(app.Workspace)).ConfigureAwait(true);
        Assert.Empty(await app.ExecuteAsync("select role from framework.cell_instances").ConfigureAwait(true));

        await app.Workspace.UseAsync(async _ =>
            Assert.Empty(await app.ExecuteAsync("select role from framework.cell_instances").ConfigureAwait(false))).ConfigureAwait(true);
    });

    private static async Task AssertRefusedAsync(CellApp app, string message, bool usesTenant = true)
    {
        foreach (var command in (string[][])[["queue:work", "--stop-when-empty"], ["schedule:work"]])
        {
            // A worker that is not refused would run until the test session ends.
            var (exitCode, output) = await app.Workspace.TryRunAsync(command).WaitAsync(TimeSpan.FromMinutes(1), TenancyWorkspace.Token).ConfigureAwait(false);
            Assert.NotEqual(0, exitCode);
            Assert.Contains(message, output, StringComparison.Ordinal);
        }

        Assert.Equal(message, (await Assert.ThrowsAsync<InvalidDataException>(() => TenancyWebApp.StartAsync(app.Workspace)).ConfigureAwait(false)).Message);
        if (!usesTenant)
            return;
        await app.Workspace.UseAsync(async services =>
        {
            var error = await Assert.ThrowsAsync<TenancyException>(() =>
                TenancyWorkspace.InTenantAsync(services, "aa", static _ => Task.CompletedTask)).ConfigureAwait(false);
            Assert.Equal(message, error.Message);
        }).ConfigureAwait(false);
    }
}
