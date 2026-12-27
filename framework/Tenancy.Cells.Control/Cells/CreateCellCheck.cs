using Larasharp.Framework.Database;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Exceptions;

namespace Larasharp.Framework.Tenancy.Cells;

/// <summary>Finds what stops the creation of a cell, and changes nothing.</summary>
internal sealed class CreateCellCheck(ControlDatabase central, CellServers servers)
{
    /// <exception cref="TenancyException">Something is wrong. The message has all problems of the servers.</exception>
    internal async Task RunAsync(Guid id, CreateCellInput input, IReadOnlyList<CellRow> cells, CancellationToken cancellationToken)
    {
        if (cells.All(static cell => cell.Status == CellStatus.Retired))
        {
            await RefuseTenantsWithoutCellAsync(cancellationToken).ConfigureAwait(false);
            if (!input.UnnamedStopped)
                await RefuseUnnamedAsync(cancellationToken).ConfigureAwait(false);
        }

        var problems = await ReadAsync(central.Sql, "find_central_problems", cancellationToken).ConfigureAwait(false);
        if (CellAddress.FindOwner(cells, id, input.Url) is { } owner)
            problems.Add(owner);
        problems.AddRange(CellKeys.FindProblems(
            [.. cells.Where(cell => cell.Id != id), new CellRow(id, input.Name, CellStatus.Active, "", null, input.Url, null, null, input.Description)], input.Name));
        await servers.ForEachAsync(central.Sql, input.Server, async (sql, server) =>
        {
            var databases = await ListDatabasesAsync(central.Sql, server, cancellationToken).ConfigureAwait(false);
            var found = await ReadAsync(sql, "find_server_problems", cancellationToken, ("databases", databases)).ConfigureAwait(false);
            problems.AddRange(server is null ? found : found.Select(problem => $"Server '{server}': {problem}"));
        }).ConfigureAwait(false);
        if (problems.Count > 0)
            throw new TenancyException(string.Join(Environment.NewLine, problems));
    }

    /// <summary>Lists the tenant databases that a server should have.</summary>
    internal static async Task<string[]> ListDatabasesAsync(EmbeddedSql sql, string? server, CancellationToken cancellationToken) =>
        [.. await ReadAsync(sql, "list_tenant_databases", cancellationToken, ("database_server", server)).ConfigureAwait(false)];

    /// <summary>Only processes without a cell serve these tenants, and the first cell ends them all. A closed tenant loses nothing, because nobody serves it.</summary>
    private async Task RefuseTenantsWithoutCellAsync(CancellationToken cancellationToken)
    {
        var count = (await central.Sql.ListAsync("count_tenants_without_cell", static reader => reader.GetInt64(0), cancellationToken).ConfigureAwait(false))[0];
        if (count > 0)
        {
            throw new TenancyException(
                $"Tenants without a cell: {count}. This would be the first cell. After it, no process without a cell starts, and no command brings an existing tenant into a cell, so these tenants would only get the answer 503. Nothing was changed. Use cells in a new deployment with its own central database, and leave this one without cells.");
        }
    }

    /// <summary>A process without a cell serves all tenants. PostgreSQL cannot tell which connections belong to one, so the operator must.</summary>
    private async Task RefuseUnnamedAsync(CancellationToken cancellationToken)
    {
        var sessions = await central.Sql.ListAsync(
            "list_unnamed_sessions",
            static reader => $"'{reader.GetString(0)}' ({reader.GetString(1)}) from {reader.GetString(2)}",
            cancellationToken).ConfigureAwait(false);
        if (sessions.Count > 0)
        {
            throw new TenancyException(
                $"This would be the first cell, and a process without APP_INSTANCE would serve all tenants beside it. These logins are connected to the central database: {string.Join(", ", sessions)}. Stop all processes without APP_INSTANCE. When none of these connections belongs to one, repeat the command with --unnamed-stopped.");
        }
    }

    private static Task<List<string>> ReadAsync(
        EmbeddedSql sql, string name, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters) =>
        sql.ListAsync(name, static reader => reader.GetString(0), cancellationToken, parameters);
}
