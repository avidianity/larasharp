using Larasharp.Framework.Database.Contracts;
using Microsoft.Data.Sqlite;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Larasharp.Framework.Database.Migrations;

/// <summary>Executes SQLite nontransactional, without-foreign-keys, and wipe migration operations safely.</summary>
internal static class SqliteMigrationExecutor
{
    internal static async Task ExecuteNoTransactionAsync(
        IDatabaseConnection connection,
        string name,
        string sql,
        CancellationToken cancellationToken)
    {
        var dbConnection = await connection.WriteSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (dbConnection.ConfigureAwait(false))
        {
            try
            {
                await ExecuteRawAsync(dbConnection, transaction: null, name, sql, cancellationToken).ConfigureAwait(false);
                if (SqliteDataSource.HasOpenTransaction(dbConnection))
                {
                    throw MigrationFailure.MarkSafe(new InvalidOperationException(
                        $"Migration '{name}' left an open transaction. Commit or roll back any explicit transaction before the migration finishes."));
                }
            }
            finally
            {
                await ResetConnectionAsync(connection.WriteSource, dbConnection).ConfigureAwait(false);
            }
        }
    }

    internal static async Task ExecuteWithoutForeignKeysAsync(
        IDatabaseConnection connection,
        MigrationFile file,
        int? batch,
        CancellationToken cancellationToken)
    {
        var sql = batch.HasValue ? file.UpSql : file.DownSql!;
        var dbConnection = await connection.WriteSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (dbConnection.ConfigureAwait(false))
        {
            await ExecutePragmaAsync(dbConnection, SqliteMigrationSql.Read("disable_foreign_keys"), cancellationToken).ConfigureAwait(false);
            try
            {
                var transaction = await dbConnection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    var beforeViolations = await ReadForeignKeyViolationsAsync(dbConnection, transaction, cancellationToken).ConfigureAwait(false);
                    await SqliteMigrationAuthorizer.RunAsync(
                        dbConnection,
                        file.Name,
                        () => ExecuteRawAsync(dbConnection, transaction, file.Name, sql, cancellationToken)).ConfigureAwait(false);
                    if (!SqliteDataSource.HasOpenTransaction(dbConnection))
                    {
                        throw MigrationFailure.MarkSafe(new InvalidOperationException(
                            $"Migration '{file.Name}' closed its transaction before completion."));
                    }
                    await VerifyForeignKeysAsync(dbConnection, transaction, file.Name, beforeViolations, cancellationToken).ConfigureAwait(false);
                    await UpdateHistoryAsync(dbConnection, transaction, connection.Driver, file, batch, cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                await ResetConnectionAsync(connection.WriteSource, dbConnection).ConfigureAwait(false);
            }
        }
    }

    internal static async Task<string> ExecuteWipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken)
    {
        if (DatabaseTransaction.Current is { } active && ReferenceEquals(active.DataSource, connection.WriteSource))
        {
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                "Cannot wipe a SQLite database inside an active transaction. Complete or roll back the transaction before calling WipeAsync."));
        }
        using var migrationLock = await SqliteMigrationLock.AcquireAsync(connection.WriteSource, cancellationToken).ConfigureAwait(false);
        var dbConnection = await connection.WriteSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using (dbConnection.ConfigureAwait(false))
        {
            await ExecutePragmaAsync(dbConnection, SqliteMigrationSql.Read("disable_foreign_keys"), cancellationToken).ConfigureAwait(false);
            try
            {
                var transaction = await dbConnection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await DropAllOnConnectionAsync(dbConnection, transaction, connection.Driver, "view", "VIEW", cancellationToken).ConfigureAwait(false);
                    await DropAllOnConnectionAsync(dbConnection, transaction, connection.Driver, "table", "TABLE", cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                await ResetConnectionAsync(connection.WriteSource, dbConnection).ConfigureAwait(false);
            }
        }
        return "Wiped";
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text comes from migration files executed by MigrationRunner.")]
    private static async Task ExecuteRawAsync(
        DbConnection connection,
        DbTransaction? transaction,
        string name,
        string sql,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = sql;
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbException error)
            {
                error.Data[MigrationRunner.FailedMigrationKey] = name;
                if (connection is SqliteConnection { DataSource: { Length: > 0 } dataSource })
                    error.Data[SqliteDataSource.DatabasePathKey] = dataSource;
                throw;
            }
        }
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is loaded from an embedded manifest resource.")]
    private static async Task UpdateHistoryAsync(
        DbConnection connection,
        DbTransaction transaction,
        IDatabaseDriver driver,
        MigrationFile file,
        int? batch,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            if (batch is { } batchNumber)
            {
                command.CommandText = SqliteMigrationSql.Read("record");
                AddParam(driver, command, 0, file.Name);
                AddParam(driver, command, 1, file.Checksum);
                AddParam(driver, command, 2, batchNumber);
            }
            else
            {
                command.CommandText = SqliteMigrationSql.Read("remove");
                AddParam(driver, command, 0, file.Name);
            }
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private readonly record struct ForeignKeyViolation(string Table, long? RowId, string Parent, int ConstraintId);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "SQL text is loaded from an embedded manifest resource.")]
    private static async Task<Dictionary<ForeignKeyViolation, int>> ReadForeignKeyViolationsAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        var counts = new Dictionary<ForeignKeyViolation, int>();
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.Transaction = transaction;
            command.CommandText = SqliteMigrationSql.Read("foreign_key_check");
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var rowId = await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false)
                        ? (long?)null
                        : reader.GetInt64(1);
                    var violation = new ForeignKeyViolation(
                        reader.GetString(0),
                        rowId,
                        reader.GetString(2),
                        reader.GetInt32(3));
                    counts[violation] = counts.GetValueOrDefault(violation) + 1;
                }
            }
        }
        return counts;
    }

    private static async Task VerifyForeignKeysAsync(
        DbConnection connection,
        DbTransaction transaction,
        string migrationName,
        Dictionary<ForeignKeyViolation, int> beforeViolations,
        CancellationToken cancellationToken)
    {
        var afterViolations = await ReadForeignKeyViolationsAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
        if (afterViolations.Count == 0)
            return;

        if (beforeViolations.Count == 0)
        {
            var afterByTable = AggregateByTable(afterViolations);
            var total = afterByTable.Values.Sum();
            throw MigrationFailure.MarkSafe(new InvalidOperationException(
                $"Migration '{migrationName}' failed PRAGMA foreign_key_check with {total.ToString(CultureInfo.InvariantCulture)} violation(s): {FormatViolations(afterByTable)}."));
        }

        var existing = new Dictionary<string, int>(StringComparer.Ordinal);
        var added = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (violation, afterCount) in afterViolations)
        {
            var prior = beforeViolations.GetValueOrDefault(violation);
            var existingCount = Math.Min(prior, afterCount);
            var newCount = afterCount - existingCount;
            if (existingCount > 0)
                existing[violation.Table] = existing.GetValueOrDefault(violation.Table) + existingCount;
            if (newCount > 0)
                added[violation.Table] = added.GetValueOrDefault(violation.Table) + newCount;
        }

        var totalAfter = afterViolations.Values.Sum();
        var totalExisting = existing.Values.Sum();
        var totalNew = added.Values.Sum();
        var details = new List<string>(2);
        if (existing.Count > 0)
            details.Add($"existing: {FormatViolations(existing)}");
        if (added.Count > 0)
            details.Add($"new: {FormatViolations(added)}");

        throw MigrationFailure.MarkSafe(new InvalidOperationException(
            $"Migration '{migrationName}' failed PRAGMA foreign_key_check with {totalAfter.ToString(CultureInfo.InvariantCulture)} violation(s) ({totalExisting.ToString(CultureInfo.InvariantCulture)} pre-existing, {totalNew.ToString(CultureInfo.InvariantCulture)} new): {string.Join("; ", details)}."));
    }

    private static Dictionary<string, int> AggregateByTable(Dictionary<ForeignKeyViolation, int> violations)
    {
        var byTable = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (violation, count) in violations)
            byTable[violation.Table] = byTable.GetValueOrDefault(violation.Table) + count;
        return byTable;
    }

    private static string FormatViolations(Dictionary<string, int> counts) =>
        string.Join(", ", counts.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key} ({pair.Value.ToString(CultureInfo.InvariantCulture)})"));

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Object names come from sqlite_master and are double-quote escaped via QuoteIdentifier.")]
    private static async Task DropAllOnConnectionAsync(
        DbConnection connection,
        DbTransaction transaction,
        IDatabaseDriver driver,
        string masterType,
        string dropKeyword,
        CancellationToken cancellationToken)
    {
        var names = new List<string>();
        var query = connection.CreateCommand();
        await using (query.ConfigureAwait(false))
        {
            query.Transaction = transaction;
            query.CommandText = SqliteMigrationSql.Read("list_objects");
            AddParam(driver, query, 0, masterType);
            var reader = await query.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    names.Add(reader.GetString(0));
            }
        }

        foreach (var name in names)
        {
            var drop = connection.CreateCommand();
            await using (drop.ConfigureAwait(false))
            {
                drop.Transaction = transaction;
                drop.CommandText = $"DROP {dropKeyword} IF EXISTS {driver.QuoteIdentifier(name)};";
                await drop.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void AddParam(IDatabaseDriver driver, DbCommand command, int index, object? value)
    {
        var parameter = command.CreateParameter();
        driver.BindParameter(parameter, index, value);
        command.Parameters.Add(parameter);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "PRAGMA statements are fixed literals.")]
    private static async Task ExecutePragmaAsync(DbConnection connection, string sql, CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        await using (command.ConfigureAwait(false))
        {
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task ResetConnectionAsync(DbDataSource dataSource, DbConnection connection)
    {
        if (dataSource is SqliteDataSource sqliteSource)
            await sqliteSource.ResetConnectionAsync(connection).ConfigureAwait(false);
    }
}
