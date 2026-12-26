using Npgsql;
using System.Diagnostics.CodeAnalysis;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Something comes into a cell between the check of <c>cell:retire</c> and its first change.</summary>
public sealed class CellRetireRaceTests
{
    /// <summary>The foreign key of a tenant or a move locks the row of the cell. A job has none, so its transaction locks the row itself.</summary>
    [DatabaseTheory]
    [InlineData("update framework.tenants set cell_id = (select id from framework.cells)")]
    [InlineData("""
        insert into framework.tenant_moves (id, tenant_id, source_cell_id, target_cell_id, operation_id, source_database, target_database, state, requested_by)
        select gen_random_uuid(), tenants.id, gone.id, cells.id, operations.id, 'a', 'b', 'copying', 'test'
        from framework.tenants, framework.cells, framework.cells as gone, framework.operations
        where cells.name = 'cell-a' and gone.name = 'cell-a' and operations.action = 'cell.create'
        """)]
    [InlineData("select 1 from framework.cells for update; insert into framework.jobs (queue, payload, attempts, available_at, created_at) values ('cell-a:mail', '{}', 0, now(), now())")]
    [InlineData("select 1 from framework.cells for update; insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at) values (gen_random_uuid(), 'database', 'cell-a:mail', '{}', 'error', now())")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "Only this test writes the SQL.")]
    public Task ACellThatIsNotEmptyAnyMoreStays(string change) => CellTool.RunAsync(["cell-a"], async tool =>
    {
        await tool.App.Workspace.CreateTenantsAsync("aa").ConfigureAwait(false);
        await tool.StartProcessesAsync().ConfigureAwait(false);
        await tool.SucceedAsync(tool.CreateArguments("cell-a")).ConfigureAwait(false);
        await tool.StopProcessesAsync().ConfigureAwait(false);

        // A move needs two cells, and only one of them matters here.
        await tool.App.ExecuteAsync("alter table framework.tenant_moves drop constraint tenant_moves_changes_the_cell").ConfigureAwait(false);
        var other = new NpgsqlConnection(tool.App.ServerOf(tool.CentralDatabase));
        await using var lifetime = other.ConfigureAwait(false);
        await other.OpenAsync(CellApp.Token).ConfigureAwait(false);
        using var command = new NpgsqlCommand($"begin; {change}", other);
        await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);

        var work = tool.FailAsync("cell:retire", "cell-a");
        await CellApp.WaitAsync(async () => work.IsCompleted || (await tool.App.ExecuteAsync(
            "select 1 from pg_stat_activity where datname = current_database() and application_name = 'larasharp-control' and wait_event_type = 'Lock'").ConfigureAwait(false)).Length == 1).ConfigureAwait(false);
        command.CommandText = "commit";
        await command.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);

        Assert.Contains("at the same moment", await work.ConfigureAwait(false), StringComparison.Ordinal);
        Assert.Equal("active", await tool.StatusAsync("cell-a").ConfigureAwait(false));
        Assert.Equal("failed", await tool.OperationStatusAsync().ConfigureAwait(false));
    });
}
