using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Exceptions;
using System.Data;

namespace Larasharp.Framework.Tenancy.Databases;

/// <summary>
/// Brings everything that the new database revoked or used to the old one. Without it, a sign-out after the move would be forgotten.
/// It never makes anything valid. What the old database revoked stays revoked, and rows that give access stay where they are.
/// </summary>
internal static class RevocationCopy
{
    internal static async Task RunAsync(MoveServers servers, TenantDatabaseMove finished, CancellationToken cancellationToken)
    {
        await DatabaseFence.RequireAsync(servers.Source, finished.Source, finished.Id, cancellationToken).ConfigureAwait(false);
        await DatabaseFence.RequireAsync(servers.Target, finished.Target, servers.Move.Id, cancellationToken).ConfigureAwait(false);
        var found = await DatabaseWindow.UseAsync(
            servers.Target, finished.Target, servers.Move.Id, inside => ReadAsync(inside, finished.Target, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (found.Count > 0)
            await DatabaseWindow.UseAsync(servers.Source, finished.Source, servers.Move.Id, inside => WriteAsync(inside, finished, found, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Looks at the tables and reads them at one point in time, in a transaction that can change nothing. A missing table has no list of rows.</summary>
    private static async Task<List<(AccessTable Table, List<(string Id, DateTime Time)>? Rows)>> ReadAsync(
        ServerSession inside, TenantDatabase database, CancellationToken cancellationToken)
    {
        List<(AccessTable, List<(string, DateTime)>?)> found = [];
        await inside.TransactionAsync(async () =>
        {
            await inside.ExecuteAsync("set transaction read only", cancellationToken).ConfigureAwait(false);
            foreach (var table in AccessTable.All)
            {
                if (!await HasTableAsync(inside, database, table, cancellationToken).ConfigureAwait(false))
                {
                    found.Add((table, null));
                    continue;
                }

                var rows = await inside.Sql.ListAsync(
                    $"copy_read_{table.Files}", static reader => (reader.GetString(0), reader.GetDateTime(1)), cancellationToken).ConfigureAwait(false);
                if (rows.Count > 0 || table.KeepsOnlyRead)
                    found.Add((table, rows));
            }
        }, IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        return found;
    }

    private static async Task<bool> WriteAsync(
        ServerSession inside, TenantDatabaseMove finished, List<(AccessTable Table, List<(string Id, DateTime Time)>? Rows)> found, CancellationToken cancellationToken)
    {
        foreach (var (table, rows) in found)
        {
            if (await HasTableAsync(inside, finished.Source, table, cancellationToken).ConfigureAwait(false))
            {
                if (rows is null)
                    throw new TenancyException(
                        $"Database '{finished.Target.Name}' has no table {table.Name} any more, so nobody knows what was revoked there. " +
                        "Bring the table back. An empty one is enough when you accept that its revocations are lost.");
                await inside.Sql.ExecuteAsync(
                    $"copy_write_{table.Files}",
                    cancellationToken,
                    ("ids", rows.Select(static row => row.Id).ToArray()),
                    ("times", rows.Select(static row => row.Time).ToArray())).ConfigureAwait(false);
            }
            else if (table.NeedsTable && rows is not null)
            {
                throw new TenancyException(
                    $"Database '{finished.Source.Name}' has no table {table.Name}, but {rows.Count} of its rows in database '{finished.Target.Name}' revoke access. " +
                    "The way back would forget them.");
            }
        }

        return true;
    }

    /// <summary>The cell owns these tables, so it can add code that runs with the rights of the control login. The tables of the framework have none.</summary>
    private static async Task<bool> HasTableAsync(ServerSession inside, TenantDatabase database, AccessTable table, CancellationToken cancellationToken)
    {
        if (!(await inside.Sql.ListAsync("copy_has_access_table", static reader => reader.GetBoolean(0), cancellationToken, ("table", table.Name)).ConfigureAwait(false)).Single())
            return false;
        List<string> reasons = [];
        foreach (var part in (string[])["table", "code", "constraints", "columns"])
        {
            reasons.AddRange(await inside.ListAsync(
                $"copy_refused_access_{part}", cancellationToken, ("table", table.Name), ("has_foreign_keys", table.HasForeignKeys)).ConfigureAwait(false));
        }

        reasons.AddRange(await inside.ListAsync("copy_missing_access_columns", cancellationToken, ("table", table.Name), ("columns", table.Columns)).ConfigureAwait(false));
        if (reasons.Count > 0)
            throw new TenancyException(
                $"The table {table.Name} of database '{database.Name}' {string.Join(" and ", reasons.Select(static reason => CellText.Clean(reason)))}. " +
                "The control tool does not use it, because that could run code of the tenant or lose a revocation. Bring the table back to the form that the framework gave it.");
        return true;
    }
}
