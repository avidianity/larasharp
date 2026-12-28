using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data.Common;

namespace Larasharp.Framework.Testing.DriverChecks;

internal static class DatabaseDriverContract
{
    public static async Task VerifyAsync(Func<IDatabaseConnection> createConnection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(createConnection);
        var connection = createConnection() ?? throw new InvalidOperationException("Database connection factory returned null.");
        var driver = connection.Driver;

        ContractAssert.That(!string.IsNullOrWhiteSpace(driver.Name), "database.driver.name", "Driver Name must not be blank.");
        ContractAssert.That(!string.IsNullOrWhiteSpace(driver.FormatParameter(0)), "database.driver.parameter", "FormatParameter(0) must return a placeholder.");
        ContractAssert.That(!string.IsNullOrWhiteSpace(driver.QuoteIdentifier("items")), "database.driver.quote", "QuoteIdentifier must return a quoted identifier.");

        var table = "contract_items_" + Guid.NewGuid().ToString("N")[..8];
        var quoted = driver.QuoteIdentifier(table);

        await connection.ExecuteAsync(
            SqlQuery.Raw($"create table {quoted} (id integer primary key, note text, sent_at text)"),
            cancellationToken).ConfigureAwait(false);

        try
        {
            var commitRan = false;
            await connection.TransactionAsync(async _ =>
            {
                DatabaseTransaction.Current?.AfterCommit(_ =>
                {
                    commitRan = true;
                    return Task.CompletedTask;
                });
                await connection.ExecuteAsync(
                    SqlQuery.Raw($"insert into {quoted} (id, note, sent_at) values (1, 'first', null), (2, null, '2026-01-01')"),
                    cancellationToken).ConfigureAwait(false);
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
            ContractAssert.That(commitRan, "database.transaction.after_commit", "AfterCommit callback must run when a transaction commits.");

            var rollbackRan = false;
            _ = await ContractAssert.ThrowsAsync<InvalidOperationException>(() => connection.TransactionAsync(async _ =>
            {
                DatabaseTransaction.Current?.AfterRollback(_ =>
                {
                    rollbackRan = true;
                    return Task.CompletedTask;
                });
                await connection.ExecuteAsync(
                    SqlQuery.Raw($"insert into {quoted} (id, note, sent_at) values (3, 'rolled-back', null)"),
                    cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException("rollback");
            }, cancellationToken: cancellationToken), "database.transaction.rollback").ConfigureAwait(false);
            ContractAssert.That(rollbackRan, "database.transaction.after_rollback", "AfterRollback callback must run when a transaction rolls back.");

            var count = await connection.ScalarAsync<long>(SqlQuery.Raw($"select count(*) from {quoted}"), cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(2L, count, "database.transaction.rollback");

            ContractAssert.That(
                await driver.ExistsAsync(connection, new DatabaseLookup(table, "id", 1, []), cancellationToken).ConfigureAwait(false),
                "database.exists.match", "ExistsAsync must return true for an existing row.");
            ContractAssert.That(
                !await driver.ExistsAsync(connection, new DatabaseLookup(table, "id", 999, []), cancellationToken).ConfigureAwait(false),
                "database.exists.missing", "ExistsAsync must return false for a missing row.");
            ContractAssert.That(
                await driver.ExistsAsync(connection, new DatabaseLookup(table, "id", 1, [new DatabaseLookupFilter("sent_at", null)]), cancellationToken).ConfigureAwait(false),
                "database.exists.null_filter", "ExistsAsync must match a null filter.");
            ContractAssert.That(
                !await driver.ExistsAsync(connection, new DatabaseLookup(table, "id", 2, [new DatabaseLookupFilter("sent_at", null)]), cancellationToken).ConfigureAwait(false),
                "database.exists.null_filter", "ExistsAsync must exclude rows where a null-filtered column is non-null.");
            ContractAssert.That(
                !await driver.ExistsAsync(connection, new DatabaseLookup(table, "id", 1, [new DatabaseLookupFilter("note", "first", Negate: true)]), cancellationToken).ConfigureAwait(false),
                "database.exists.negated_filter", "ExistsAsync must honor negated filters.");

            var tables = await connection.QueryAsync(driver.ListTables, static row => (Schema: row.GetString(0), Table: row.GetString(1)), cancellationToken).ConfigureAwait(false);
            var match = tables.FirstOrDefault(item => string.Equals(item.Table, table, StringComparison.OrdinalIgnoreCase));
            ContractAssert.That(!string.IsNullOrEmpty(match.Table), "database.list_tables", $"ListTables must include created table '{table}'.");

            var rows = await connection.QueryAsync(driver.ReadAsText(match.Schema, match.Table), static row => row.GetValue(0)?.ToString() ?? "", cancellationToken).ConfigureAwait(false);
            ContractAssert.Equal(2, rows.Count, "database.read_as_text");

            var missing = await ContractAssert.ThrowsAsync<DbException>(
                () => connection.ExecuteAsync(SqlQuery.Raw($"select 1 from {driver.QuoteIdentifier("missing_" + table)}"), cancellationToken),
                "database.missing_table").ConfigureAwait(false);
            ContractAssert.That(driver.IsMissingTable(missing), "database.missing_table", "IsMissingTable must recognize a missing-table DbException.");
        }
        finally
        {
            using var cleanup = ContractAssert.CleanupTokenSource();
            await connection.ExecuteAsync(SqlQuery.Raw($"drop table if exists {quoted}"), cleanup.Token).ConfigureAwait(false);
        }
    }
}
