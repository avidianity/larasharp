namespace Larasharp.Framework.Database.Contracts;

/// <summary>Database-specific DDL and locking hooks used by <see cref="Migrations.MigrationRunner"/>.</summary>
public interface IDatabaseMigrationDialect
{
    Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default);
    Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default);
    Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default);
    Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default);
    Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default);
    Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default);
}
