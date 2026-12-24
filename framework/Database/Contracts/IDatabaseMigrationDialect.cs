namespace Larasharp.Framework.Database.Contracts;

/// <summary>Database-specific DDL and locking hooks used by <see cref="Migrations.MigrationRunner"/>.</summary>
public interface IDatabaseMigrationDialect
{
    bool SupportsWithoutForeignKeys => false;
    bool SupportsNestedBlockComments => false;
    Task EnsureDatabaseAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
    Task<T> WithTransactionLockAsync<T>(IDatabaseConnection connection, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return work(cancellationToken);
    }
    Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);
    Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default);
    Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default);
    Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default);
    Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task<string> ExecuteWipeAsync(
        IDatabaseConnection connection,
        Func<Func<CancellationToken, Task<string>>, CancellationToken, Task<string>> runTransactional,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(runTransactional);
        return runTransactional(async ct =>
        {
            await WipeAsync(connection, ct).ConfigureAwait(false);
            return "Wiped";
        }, cancellationToken);
    }
    void ValidateMigrationSql(string name, string sql, bool noTransaction) { }
    Task ExecuteTransactionalSqlAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        return connection.ExecuteAsync(SqlQuery.Raw(sql), cancellationToken);
    }
    Task ExecuteNoTransactionAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        ValidateMigrationSql(name, sql, noTransaction: true);
        return connection.ExecuteAsync(SqlQuery.Raw(sql), cancellationToken);
    }
    Task ApplyWithoutForeignKeysAsync(
        IDatabaseConnection connection,
        Migrations.MigrationFile file,
        int batch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(file);
        throw MigrationFailure.MarkSafe(new NotSupportedException(
            $"Migration '{file.Name}' uses '-- +migrate WithoutForeignKeys', which is not supported by the '{connection.Driver.Name}' database driver."));
    }
    Task RevertWithoutForeignKeysAsync(
        IDatabaseConnection connection,
        Migrations.MigrationFile file,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(file);
        throw MigrationFailure.MarkSafe(new NotSupportedException(
            $"Migration '{file.Name}' uses '-- +migrate WithoutForeignKeys', which is not supported by the '{connection.Driver.Name}' database driver."));
    }
    Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default);
}
