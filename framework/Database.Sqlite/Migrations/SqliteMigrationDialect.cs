using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>SQLite migration dialect using file locks, a schema-free migrations table, and SQLite catalog wipes.</summary>
public sealed class SqliteMigrationDialect : IDatabaseMigrationDialect
{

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
        return QueryEmbeddedAsync(
            connection,
            "applied",
            [limit],
            static reader => new AppliedMigration(reader.GetString(0), reader.GetString(1), reader.GetInt32(2)),
            cancellationToken);
    }

    public async Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(migration);
        await ExecuteEmbeddedAsync(
            connection,
            "record",
            [migration.Name, migration.Checksum, migration.Batch],
            cancellationToken).ConfigureAwait(false);
    }

    public async Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteAsync(SqlQuery.Raw(SqliteMigrationSql.Read("defer_foreign_keys")), cancellationToken).ConfigureAwait(false);
        await DropAllAsync(connection, "view", "VIEW", cancellationToken).ConfigureAwait(false);
        await DropAllAsync(connection, "table", "TABLE", cancellationToken).ConfigureAwait(false);
    }

    public Task<string> ExecuteWipeAsync(
        IDatabaseConnection connection,
        Func<Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> runTransactional,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(runTransactional);
        return SqliteMigrationExecutor.ExecuteWipeAsync(connection, cancellationToken);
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
        return ExecuteEmbeddedAsync(connection, "remove", [name], cancellationToken);
    }

    public void ValidateMigrationSql(string name, string sql, bool noTransaction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        if (noTransaction)
            return;
        if (SqlitePragmaGuard.SetsForeignKeys(sql))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration '{name}' sets PRAGMA foreign_keys inside a transaction, where SQLite ignores it. Remove the PRAGMA statements and add '-- +migrate WithoutForeignKeys' to the migration file."));
        }
        if (SqlitePragmaGuard.FindTopLevelTransactionStatement(sql) is { } keyword)
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration '{name}' contains a top-level '{keyword}' transaction statement inside a transactional migration. Remove explicit transaction control or add '-- +migrate NoTransaction'."));
        }
    }

    public Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    private static async Task DropAllAsync(IDatabaseConnection connection, string masterType, string dropKeyword, CancellationToken cancellationToken)
    {
        var names = await QueryEmbeddedAsync(
            connection,
            "list_objects",
            [masterType],
            static reader => reader.GetString(0),
            cancellationToken).ConfigureAwait(false);
        foreach (var name in names)
        {
            var quoted = connection.Driver.QuoteIdentifier(name);
            await connection.ExecuteAsync(SqlQuery.Raw($"DROP {dropKeyword} IF EXISTS {quoted};"), cancellationToken).ConfigureAwait(false);
        }
    }

    private static Task<int> ExecuteEmbeddedAsync(
        IDatabaseConnection connection,
        string name,
        object?[] parameters,
        CancellationToken cancellationToken) =>
        connection.WithRawConnectionAsync(async (dbConnection, transaction, ct) =>
        {
            var command = SqlCommandExecutor.CreateCommand(
                dbConnection,
                transaction,
                SqliteMigrationSql.Read(name),
                cmd => SqlCommandExecutor.BindPositional(connection.Driver, cmd, parameters));
            await using (command.ConfigureAwait(false))
                return await SqlCommandExecutor.ExecuteNonQueryAsync(command, ct).ConfigureAwait(false);
        }, useReadReplica: false, cancellationToken);

    private static Task<IReadOnlyList<T>> QueryEmbeddedAsync<T>(
        IDatabaseConnection connection,
        string name,
        object?[] parameters,
        Func<DbDataReader, T> map,
        CancellationToken cancellationToken) =>
        connection.WithRawConnectionAsync(async (dbConnection, transaction, ct) =>
        {
            var command = SqlCommandExecutor.CreateCommand(
                dbConnection,
                transaction,
                SqliteMigrationSql.Read(name),
                cmd => SqlCommandExecutor.BindPositional(connection.Driver, cmd, parameters));
            await using (command.ConfigureAwait(false))
            {
                return await SqlCommandExecutor.ExecuteReaderAsync(
                    command,
                    reader => SqlCommandExecutor.ReadRowsAsync(reader, map, ct),
                    ct).ConfigureAwait(false);
            }
        }, useReadReplica: false, cancellationToken);
}
