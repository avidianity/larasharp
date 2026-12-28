using Larasharp.Framework.Database.Contracts;
using Npgsql;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>PostgreSQL migration dialect using advisory locks, migrations table, and optional history trigger checks.</summary>
public sealed class PostgresMigrationDialect : IDatabaseMigrationDialect
{
    private static readonly MigrationSql Sql = new(new PackageSql("Larasharp.Database", "pgsql", typeof(PostgresMigrationDialect).Assembly, "Larasharp.Framework.Database.Sql"));
    private const string AcquireSessionLockSql = "select pg_advisory_lock(792640031);";
    private const string ReleaseSessionLockSql = "select pg_advisory_unlock(792640031);";

    public bool SupportsNestedBlockComments => true;

    public async Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteAsync(Sql.Read("lock"), cancellationToken).ConfigureAwait(false);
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
        return await connection.OnWrite().ScalarAsync<bool>(
            Sql.Read("initialized"),
            cancellationToken).ConfigureAwait(false);
    }

    public Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
        Sql.BootstrapAsync(connection, cancellationToken);

    public async Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await connection.ExecuteAsync($"delete from public.migrations where name = {name}", cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default) =>
        Sql.ReadAppliedAsync(connection, limit, cancellationToken);

    public Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default) =>
        Sql.RecordAsync(connection, migration, cancellationToken);

    public async Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await connection.ExecuteAsync(Sql.Read("fresh"), cancellationToken).ConfigureAwait(false);
    }

    private const string PrepareExecutionSql = """
        with saved as materialized (select current_setting('statement_timeout') as prev)
        select saved.prev
        from saved,
             lateral (select set_config('standard_conforming_strings', 'on', true), set_config('statement_timeout', '0', true)) as applied;
        """;

    public async Task ExecuteTransactionalSqlAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        bool isSeed = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(sql);
        var previousTimeout = await connection.OnWrite().ScalarAsync<string>(SqlQuery.Raw(PrepareExecutionSql), cancellationToken).ConfigureAwait(false);
        var body = sql + "\n;select 1";
        var tag = ChooseDollarTag(body);
        var escaped = body.Replace("'", "''", StringComparison.Ordinal);
        var wrapped = $"do {tag} begin execute '{escaped}'; end {tag};";
        try
        {
            await connection.ExecuteAsync(SqlQuery.Raw(wrapped), cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException error) when (IsTransactionControlError(error))
        {
            var message = isSeed
                ? $"Seed '{name}' failed: {error.MessageText}. Transaction control statements, savepoints, and other commands unsupported inside a transactional seed cannot run here."
                : $"Migration '{name}' failed: {error.MessageText}. Transaction control statements, savepoints, and other commands unsupported in a transactional migration cannot run here; use '-- +migrate NoTransaction'.";
            throw MigrationFailure.MarkSafe(new InvalidOperationException(message, error));
        }
        if (!string.IsNullOrEmpty(previousTimeout) && previousTimeout != "0")
        {
            await connection.ExecuteAsync(
                $"select case when current_setting('statement_timeout') = '0' then set_config('statement_timeout', {previousTimeout}, true) end",
                cancellationToken).ConfigureAwait(false);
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
        (error.SqlState == PostgresErrorCodes.InvalidTransactionTermination
            && !string.Equals(error.Routine, "exec_stmt_raise", StringComparison.Ordinal))
        || (error.SqlState == PostgresErrorCodes.FeatureNotSupported
            && string.Equals(error.Routine, "exec_stmt_dynexecute", StringComparison.Ordinal));

    public async Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!requireHistoryTriggers)
            return;
        var uncovered = await connection.OnWrite().QueryAsync(
            Sql.Read("uncovered"),
            static r => r.GetString(0),
            cancellationToken).ConfigureAwait(false);
        if (uncovered.Count > 0)
            throw MigrationFailure.MarkSafe(new InvalidOperationException("Missing history triggers: " + string.Join(", ", uncovered)));
    }
}
