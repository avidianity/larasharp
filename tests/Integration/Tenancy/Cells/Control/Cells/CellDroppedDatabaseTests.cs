using Larasharp.Framework.Console;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy.Cells.Control.Cells;

/// <summary>Somebody drops a database after a command listed it and before the command came to it. The command fails then, and must be able to finish later.</summary>
public sealed class CellDroppedDatabaseTests
{
    [DatabaseFact]
    public Task ACreationFinishesAfterATenantDatabaseIsGone() => CellTool.RunWithControlLoginAsync(["cell-1"], async (tool, control) =>
    {
        await tool.StartProcessesAsync().ConfigureAwait(false);
        var names = await tool.App.ExecuteAsync("select database_name from framework.tenants order by database_name").ConfigureAwait(false);
        foreach (var name in names)
            await tool.App.ExecuteAsync($"alter database {name} owner to {control.Name}; grant connect on database {name} to public").ConfigureAwait(false);

        var (code, output) = await DropMeanwhileAsync(tool, tool.CentralDatabase, $"grant temporary on database {names[0]} to pg_monitor", names[1], () => tool.CreateAsync("cell-1")).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Failure, output);
        Assert.Contains($"PostgreSQL refused with 3D000: database \"{names[1]}\" does not exist. ", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Check the settings", output, StringComparison.Ordinal);
        await tool.SucceedAsync("operation:retry", await tool.OperationAsync().ConfigureAwait(false)).ConfigureAwait(false);
        Assert.Equal("active", await tool.StatusAsync("cell-1").ConfigureAwait(false));
        Assert.Equal("False", await tool.OneAsync($"select has_database_privilege('public', '{names[0]}', 'connect')").ConfigureAwait(false));
    }, "north", "south");

    [DatabaseFact]
    public Task ARemovalFinishesAfterADatabaseIsGone() => CellTool.RunWithControlLoginAsync(["cell-1"], async (tool, control) =>
    {
        var names = await tool.App.ExecuteAsync("select database_name from framework.tenants order by database_name").ConfigureAwait(false);
        foreach (var name in names)
            await tool.App.ExecuteAsync($"alter database {name} owner to {control.Name}").ConfigureAwait(false);
        await tool.StartProcessesAsync().ConfigureAwait(false);
        Assert.True(await tool.StopAtAsync(5, tool.CreateArguments("cell-1")).ConfigureAwait(false));
        await tool.StopProcessesAsync().ConfigureAwait(false);
        var id = await tool.OperationAsync().ConfigureAwait(false);
        var login = Assert.Single(await tool.ListLoginsAsync().ConfigureAwait(false));
        foreach (var name in names)
            await CellApp.QueryAsync($"create schema own authorization {login}; create table own.items (id integer); alter table own.items owner to {login}", tool.App.ServerOf(name)).ConfigureAwait(false);

        var (code, output) = await DropMeanwhileAsync(
            tool, names[0], "lock table own.items in access share mode", names[1], () => tool.Control.RunAsync("operation:cancel", id)).ConfigureAwait(false);

        Assert.True(code == CommandExitCodes.Failure, output);
        Assert.Contains($"\"{names[1]}\" does not exist. ", output, StringComparison.Ordinal);
        Assert.Contains($"Continue the cancellation with 'operation:cancel {id}'. The command 'operation:retry {id}' instead runs it forward to its end.", output, StringComparison.Ordinal);
        await tool.SucceedAsync("operation:cancel", id).ConfigureAwait(false);
        Assert.Empty(await tool.ListLoginsAsync().ConfigureAwait(false));
        Assert.Equal([CellTool.OldCell], await tool.App.ExecuteAsync("select name from framework.cells").ConfigureAwait(false));
    }, "north", "south");

    /// <summary>Holds a command with an open transaction, and drops the database that comes next.</summary>
    private static async Task<(int Code, string Output)> DropMeanwhileAsync(CellTool tool, string database, string statement, string dropped, Func<Task<(int Code, string Output)>> command)
    {
        var connection = new NpgsqlConnection(tool.App.ServerOf(database));
        await using var lifetime = connection.ConfigureAwait(false);
        await connection.OpenAsync(CellApp.Token).ConfigureAwait(false);
        var transaction = await connection.BeginTransactionAsync(CellApp.Token).ConfigureAwait(false);
        await using var transactionLifetime = transaction.ConfigureAwait(false);
#pragma warning disable CA2100 // The statement is written in this file.
        using var hold = new NpgsqlCommand(statement, connection, transaction);
#pragma warning restore CA2100
        await hold.ExecuteNonQueryAsync(CellApp.Token).ConfigureAwait(false);
        var work = command();
        await CellApp.WaitAsync(async () => work.IsCompleted || (await tool.App.ExecuteAsync(
            $"select 1 from pg_stat_activity where {connection.ProcessID} = any(pg_blocking_pids(pid))").ConfigureAwait(false)).Length > 0).ConfigureAwait(false);
        await tool.App.ExecuteAsync($"drop database {dropped} with (force)").ConfigureAwait(false);
        await transaction.RollbackAsync(CellApp.Token).ConfigureAwait(false);
        return await work.ConfigureAwait(false);
    }
}
