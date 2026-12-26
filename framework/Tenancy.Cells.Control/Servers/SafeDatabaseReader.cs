using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy.Central;
using Larasharp.Framework.Tenancy.Databases;
using Npgsql;

namespace Larasharp.Framework.Tenancy.Servers;

/// <summary>
/// Reads databases in which a cell can replace every object. A view or an operator of the cell would run with the rights of the control login,
/// and could leave any role. So everything comes from the catalog of PostgreSQL, except the mark, which must be an ordinary table.
/// </summary>
internal static class SafeDatabaseReader
{
    /// <summary>
    /// Nothing writes, and no name finds an object of the cell. The cell can still replace the mark after its check,
    /// so PostgreSQL itself also refuses views, foreign tables and policies. It ends a statement before the driver gives the server up.
    /// </summary>
    private const string Session =
        "-c default_transaction_read_only=on -c search_path=pg_catalog -c row_security=off -c restrict_nonsystem_relation_kind=view,foreign-table"
        + " -c constraint_exclusion=off -c lock_timeout=2000 -c statement_timeout=8000";

    /// <summary>Opens a connection for the catalog. Each transaction gets a session of its own, and gives up soon when the server does not answer.</summary>
    internal static DatabaseConnection Open(IDatabaseManager manager, DatabaseConnectionOptions options)
    {
        var address = new NpgsqlConnectionStringBuilder(PostgresDatabaseDriver.BuildConnectionString(options, readOnly: false))
        {
            Pooling = false,
            Timeout = 5,
            CommandTimeout = 10,
            Options = Session,
        };
        return manager.CreateConnection(DatabaseConnectionOptions.FromConnectionString(options.Name, options.Driver, address.ConnectionString));
    }

    /// <summary>Finds out whether a database belongs to a tenant.</summary>
    internal static async Task<TenantMark> FindMarkAsync(
        IDatabaseManager manager, DatabaseConnectionOptions options, Guid tenant, CancellationToken cancellationToken)
    {
        var database = Open(manager, options);
        await using var lifetime = database.ConfigureAwait(false);
        return await database.TransactionAsync(async _ =>
        {
            var sql = ControlSql.On(database);
            if (await sql.ListAsync("find_mark", static reader => reader.GetBoolean(0), cancellationToken).ConfigureAwait(false) is not [var isPlain])
                return await TenantSql.On(database).IsTrueAsync("is_empty", cancellationToken).ConfigureAwait(false) ? TenantMark.None : TenantMark.Foreign;

            // This is the last statement of the session, so whatever it runs cannot change a later one.
            return isPlain
                && await sql.ListAsync("read_mark", static reader => reader.Get<Guid>(0), cancellationToken).ConfigureAwait(false) is [var owner]
                && owner == tenant
                ? TenantMark.Own
                : TenantMark.Foreign;
        }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
