using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;
using System.Data.Common;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Uses SQLite's authorizer callback to refuse explicit transaction control and foreign_keys changes inside transactional migrations.</summary>
internal static class SqliteMigrationAuthorizer
{
    internal static Task ExecuteTransactionalSqlAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken) =>
        connection.WithRawConnectionAsync(async (dbConnection, _, ct) =>
        {
            await RunAsync(dbConnection, name, () => connection.ExecuteAsync(SqlQuery.Raw(sql), ct)).ConfigureAwait(false);
            return 0;
        }, useReadReplica: false, cancellationToken);

    internal static async Task RunAsync(DbConnection dbConnection, string name, Func<Task> execute)
    {
        if (dbConnection is not SqliteConnection { Handle: { } handle })
        {
            await execute().ConfigureAwait(false);
            return;
        }

        var state = new AuthorizerState();
        SQLitePCL.strdelegate_authorizer authorizer = (userData, actionCode, param0, param1, _, _) =>
            Authorize((AuthorizerState)userData, name, actionCode, param0, param1);

        var setResult = SQLitePCL.raw.sqlite3_set_authorizer(handle, authorizer, state);
        if (setResult != SQLitePCL.raw.SQLITE_OK)
            throw new InvalidOperationException($"Failed to configure SQLite migration authorizer (error {setResult}).");
        try
        {
            await execute().ConfigureAwait(false);
        }
        catch (SqliteException error) when (error.SqliteErrorCode == SQLitePCL.raw.SQLITE_AUTH && state.DeniedReason is not null)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(state.DeniedReason, error));
        }
        finally
        {
            _ = SQLitePCL.raw.sqlite3_set_authorizer(handle, (SQLitePCL.strdelegate_authorizer?)null, null);
            GC.KeepAlive(authorizer);
        }
    }

    private static int Authorize(AuthorizerState state, string name, int actionCode, string? param0, string? param1)
    {
        if (actionCode == SQLitePCL.raw.SQLITE_TRANSACTION)
        {
            var verb = string.IsNullOrWhiteSpace(param0) ? "TRANSACTION" : param0.ToUpperInvariant();
            state.DeniedReason =
                $"Migration '{name}' attempted a '{verb}' transaction statement inside a transactional migration. Remove explicit transaction control or add '-- +migrate NoTransaction'.";
            return SQLitePCL.raw.SQLITE_DENY;
        }
        if (actionCode == SQLitePCL.raw.SQLITE_PRAGMA
            && string.Equals(param0, "foreign_keys", StringComparison.OrdinalIgnoreCase)
            && param1 is not null)
        {
            state.DeniedReason =
                $"Migration '{name}' sets PRAGMA foreign_keys inside a transaction, where SQLite ignores it. Remove the PRAGMA statements and add '-- +migrate WithoutForeignKeys' to the migration file.";
            return SQLitePCL.raw.SQLITE_DENY;
        }
        return SQLitePCL.raw.SQLITE_OK;
    }

    private sealed class AuthorizerState
    {
        public string? DeniedReason { get; set; }
    }
}
