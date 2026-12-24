using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;
using System.Data.Common;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>SQLite migration dialect using file locks, a schema-free migrations table, and SQLite catalog wipes.</summary>
public sealed class SqliteMigrationDialect : IDatabaseMigrationDialect
{
    public bool SupportsWithoutForeignKeys => true;

    public Task EnsureDatabaseAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        if (connection.WriteSource is SqliteDataSource sqlite)
            sqlite.EnsureDatabaseFileExists();
        return Task.CompletedTask;
    }

    public Task<T> WithTransactionLockAsync<T>(
        IDatabaseConnection connection,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(work);
        return SqliteMigrationLock.RunWithLockAsync(connection.WriteSource, work, cancellationToken);
    }

    public async Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (SqliteMigrationLock.IsHeldByCurrentFlow(connection.WriteSource))
            return;
        var migrationLock = await SqliteMigrationLock.AcquireAsync(connection.WriteSource, cancellationToken).ConfigureAwait(false);
        if (DatabaseTransaction.Current is { } active && ReferenceEquals(active.DataSource, connection.WriteSource))
        {
            active.AfterCommit(_ =>
            {
                migrationLock.Dispose();
                return Task.CompletedTask;
            });
            active.AfterRollback(_ =>
            {
                migrationLock.Dispose();
                return Task.CompletedTask;
            });
            return;
        }
        migrationLock.Dispose();
    }

    public Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(work);
        return SqliteMigrationLock.RunWithLockAsync(connection.WriteSource, async ct =>
        {
            await work(ct).ConfigureAwait(false);
            return 0;
        }, cancellationToken);
    }

    public Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.WriteSource is SqliteDataSource sqlite && !sqlite.DatabaseFileExists)
            return Task.FromResult(false);
        return connection.OnWrite().ScalarAsync<bool>(
            SqlQuery.Raw(SqliteMigrationSql.Read("initialized")),
            cancellationToken);
    }

    public async Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteAsync(SqlQuery.Raw(SqliteMigrationSql.Read("bootstrap")), cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return DatabaseConnection.QueryObservedAsync(
            connection,
            SqliteMigrationSql.Read("applied"),
            [limit],
            static reader => new AppliedMigration(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
            cancellationToken);
    }

    public async Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(migration);
        await DatabaseConnection.ExecuteObservedAsync(
            connection,
            SqliteMigrationSql.Read("record"),
            [migration.Name, migration.Checksum, migration.Batch],
            cancellationToken).ConfigureAwait(false);
    }

    public Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.WithRawConnectionAsync(async (dbConnection, _, ct) =>
        {
            await WithoutForeignKeysConfigAsync(dbConnection, async () =>
            {
                await DropAllAsync(connection, "view", "VIEW", ct).ConfigureAwait(false);
                await DropAllAsync(connection, "table", "TABLE", ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
            return 0;
        }, useReadReplica: false, cancellationToken);
    }

    public Task<string> ExecuteWipeAsync(
        IDatabaseConnection connection,
        Func<Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> runTransactional,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(runTransactional);
        if (DatabaseTransaction.Current is { } active && ReferenceEquals(active.DataSource, connection.WriteSource))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "Cannot wipe a SQLite database inside an active transaction. Complete or roll back the transaction before calling WipeAsync."));
        }
        return runTransactional(async ct =>
        {
            await WipeAsync(connection, ct).ConfigureAwait(false);
            return "Wiped";
        }, cancellationToken);
    }

    public Task ExecuteTransactionalSqlAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        bool isSeed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        return SqliteMigrationAuthorizer.ExecuteTransactionalSqlAsync(connection, name, sql, isSeed, cancellationToken);
    }

    public Task ExecuteNoTransactionAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        return SqliteMigrationExecutor.ExecuteNoTransactionAsync(connection, name, sql, cancellationToken);
    }

    public Task ApplyWithoutForeignKeysAsync(
        IDatabaseConnection connection,
        MigrationFile file,
        int batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(file);
        return SqliteMigrationExecutor.ExecuteWithoutForeignKeysAsync(connection, file, batch, cancellationToken);
    }

    public Task RevertWithoutForeignKeysAsync(
        IDatabaseConnection connection,
        MigrationFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(file);
        return SqliteMigrationExecutor.ExecuteWithoutForeignKeysAsync(connection, file, batch: null, cancellationToken);
    }

    public Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return DatabaseConnection.ExecuteObservedAsync(connection, SqliteMigrationSql.Read("remove"), [name], cancellationToken);
    }

    public Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private static async Task WithoutForeignKeysConfigAsync(DbConnection dbConnection, Func<Task> work)
    {
        if (dbConnection is not SqliteConnection { Handle: { } handle })
        {
            await work().ConfigureAwait(false);
            return;
        }
        _ = SQLitePCL.raw.sqlite3_db_config(handle, SQLitePCL.raw.SQLITE_DBCONFIG_ENABLE_FKEY, -1, out var previous);
        if (previous != 0)
            _ = SQLitePCL.raw.sqlite3_db_config(handle, SQLitePCL.raw.SQLITE_DBCONFIG_ENABLE_FKEY, 0, out _);
        try
        {
            await work().ConfigureAwait(false);
        }
        finally
        {
            if (previous != 0)
                _ = SQLitePCL.raw.sqlite3_db_config(handle, SQLitePCL.raw.SQLITE_DBCONFIG_ENABLE_FKEY, previous, out _);
        }
    }

    private static async Task DropAllAsync(IDatabaseConnection connection, string masterType, string dropKeyword, CancellationToken cancellationToken)
    {
        var names = await DatabaseConnection.QueryObservedAsync(
            connection,
            SqliteMigrationSql.Read("list_objects"),
            [masterType],
            static reader => reader.GetString(0),
            cancellationToken).ConfigureAwait(false);
        foreach (var name in names)
        {
            var quoted = connection.Driver.QuoteIdentifier(name);
            await connection.ExecuteAsync(SqlQuery.Raw($"DROP {dropKeyword} IF EXISTS {quoted};"), cancellationToken).ConfigureAwait(false);
        }
    }
}
