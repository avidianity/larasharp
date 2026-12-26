using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases.Moves;
using Larasharp.Framework.Tenancy.Descriptions;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Framework.Tenancy.Servers;
using System.Data.Common;

namespace Larasharp.Framework.Tenancy.Moves;

/// <summary>Finds the databases of a move on their servers.</summary>
internal sealed class MoveDatabases(ControlDatabase central, IDatabaseManager manager, ControlSettings settings)
{
    /// <summary>Gets the databases of a move as the steps of a copy need them.</summary>
    internal async Task<TenantDatabaseMove> OfAsync(MoveRow move, CancellationToken cancellationToken)
    {
        var cells = await CellRow.ListAsync(central.Sql, cancellationToken).ConfigureAwait(false);
        return new TenantDatabaseMove(
            move.Id,
            Open(move.SourceServer, move.SourceDatabase, move.SourceCell),
            Open(move.TargetServer, move.TargetDatabase, move.TargetCell));

        // A retired cell has no login any more, and then only its database matters.
        TenantDatabase Open(string? server, string name, Guid id) =>
            new(settings.Servers.Open(server, name), cells.Find(cell => cell.Id == id)?.DatabaseLogin ?? "");
    }

    internal async Task<bool> ExistsAsync(string? server, string name, CancellationToken cancellationToken) =>
        (await AskAsync(server, "find_new_database", cancellationToken, ("name", name)).ConfigureAwait(false)).Count > 0;

    /// <summary>Returns whether the login of a cell still works in a database.</summary>
    internal async Task<bool> HasSessionsAsync(TenantDatabaseMove move, string? server, CancellationToken cancellationToken) =>
        (await AskAsync(server, "has_login_sessions", cancellationToken, ("database", move.Target.Name), ("login", move.Target.Login)).ConfigureAwait(false)).Contains(true);

    /// <summary>Reads the migrations that ran in a tenant database. A cell can change everything in it, so only an ordinary table is read.</summary>
    /// <exception cref="TenancyException">There is no table that is safe to read.</exception>
    internal async Task<List<DescribedMigration>> ReadMigrationsAsync(TenantDatabase tenant, CancellationToken cancellationToken)
    {
        var database = SafeDatabaseReader.Open(manager, tenant.Server);
        await using var lifetime = database.ConfigureAwait(false);
        return await database.TransactionAsync(async _ =>
        {
            var sql = ControlSql.On(database);
            if (await sql.ListAsync("find_history", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false) is not [true])
                throw new TenancyException($"Database '{tenant.Name}' has no table 'public.migrations' that the control tool can read safely.");

            // This is the last statement of the session, so whatever it runs cannot change a later one.
            return await sql.ListAsync(
                "read_history", static reader => new DescribedMigration(reader.GetString(0), reader.GetString(1)), cancellationToken).ConfigureAwait(false);
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<bool>> AskAsync(
        string? server, string query, CancellationToken cancellationToken, params (string Name, object? Value)[] parameters)
    {
        var connection = manager.CreateConnection(settings.Servers.Open(server, "postgres") with { MaxPoolSize = 1 });
        await using var lifetime = connection.ConfigureAwait(false);
        return await ControlSql.On(connection).ListAsync(query, static (DbDataReader reader) => reader.GetBoolean(0), cancellationToken, parameters).ConfigureAwait(false);
    }
}
