using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>PostgreSQL migration dialect using advisory locks, migrations table, and optional history trigger checks.</summary>
public sealed class PostgresMigrationDialect : IDatabaseMigrationDialect
{
    private const string AcquireSessionLockSql = "select pg_advisory_lock(792640031);";
    private const string ReleaseSessionLockSql = "select pg_advisory_unlock(792640031);";

    public bool SupportsNestedBlockComments => true;

    public async Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteFileAsync("lock", cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(work);
        var lockConnection = await connection.WriteSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (lockConnection.ConfigureAwait(false))
        {
            using (var acquire = lockConnection.CreateCommand())
            {
                acquire.CommandText = AcquireSessionLockSql;
                await acquire.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            Exception? failure = null;
            try
            {
                await work(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                failure = exception;
                throw;
            }
            finally
            {
                try
                {
                    using var release = lockConnection.CreateCommand();
                    release.CommandText = ReleaseSessionLockSql;
                    await release.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (failure is not null && exception is not OutOfMemoryException)
                {
                    // Preserve the original work failure when the lock connection is broken.
                }
            }
        }
    }

    public async Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var exists = await connection.QueryFileAsync("initialized", static r => r.GetBoolean(0), cancellationToken: cancellationToken).ConfigureAwait(false);
        return exists.Single();
    }

    public async Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteFileAsync("bootstrap", cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.QueryFileAsync(
            "applied",
            static r => new AppliedMigration(r.GetString(0), r.GetString(1), r.GetInt32(2)),
            [("count", limit)],
            cancellationToken);
    }

    public async Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(migration);
        await connection.ExecuteFileAsync(
            "record",
            [("name", migration.Name), ("checksum", migration.Checksum), ("batch", migration.Batch)],
            cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await connection.ExecuteAsync($"delete from public.migrations where name = {name}", cancellationToken).ConfigureAwait(false);
    }

    public async Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteFileAsync("fresh", cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task ExecuteTransactionalSqlAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        if (connection.WriteSource is not NpgsqlDataSource)
        {
            await connection.ExecuteAsync(SqlQuery.Raw(sql), cancellationToken).ConfigureAwait(false);
            return;
        }
        await connection.ExecuteAsync(SqlQuery.Raw("set local standard_conforming_strings = on;"), cancellationToken).ConfigureAwait(false);
        var tag = ChooseDollarTag(sql);
        var escaped = sql.Replace("'", "''", StringComparison.Ordinal);
        var wrapped = $"do {tag} begin execute '{escaped}'; end {tag};";
        try
        {
            await connection.ExecuteAsync(SqlQuery.Raw(wrapped), cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (IsTransactionControlError(error))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration '{name}' failed: transaction statements and savepoints are not allowed in a transactional migration; use '-- +migrate NoTransaction'.",
                error));
        }
    }

    private static string ChooseDollarTag(string text)
    {
        var suffix = 0;
        while (true)
        {
            var tag = $"$larasharp_{suffix.ToString(CultureInfo.InvariantCulture)}$";
            if (!text.Contains(tag, StringComparison.Ordinal))
                return tag;
            suffix++;
        }
    }

    private static bool IsTransactionControlError(PostgresException error) =>
        error.SqlState == PostgresErrorCodes.InvalidTransactionTermination
        || (error.SqlState == PostgresErrorCodes.FeatureNotSupported
            && string.Equals(error.Routine, "exec_stmt_dynexecute", StringComparison.Ordinal));

    public async Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!requireHistoryTriggers)
            return;
        var uncovered = await connection.QueryFileAsync("uncovered", static r => r.GetString(0), cancellationToken: cancellationToken).ConfigureAwait(false);
        if (uncovered.Count > 0)
            throw MigrationFailure.MarkSafe(new InvalidOperationException("Missing history triggers: " + string.Join(", ", uncovered)));
    }
}
