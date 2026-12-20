using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Testing;

/// <summary>
/// Validates raw <see cref="SqlQuery"/> statements against a live database schema using
/// <see cref="CommandBehavior.SchemaOnly"/> without executing rows.
/// </summary>
public static class SqlSchemaVerifier
{
    public static Task<IReadOnlyList<SqlColumnSchema>> VerifyAsync(
        IDatabaseConnection connection,
        SqlQueryBuilder query,
        IReadOnlyList<(string Name, Type Type)>? expectedColumns = null,
        CancellationToken cancellationToken = default) =>
        VerifyAsync(connection, query.Build(), expectedColumns, cancellationToken);

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test verifier inspects rendered parameterized SqlQuery statements.")]
    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyAsync(
        IDatabaseConnection connection,
        SqlQuery query,
        IReadOnlyList<(string Name, Type Type)>? expectedColumns = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(query);
        var (sql, parameters) = query.Render(connection.Driver);
        if (string.IsNullOrWhiteSpace(sql))
            throw new ArgumentException("SQL query cannot be empty.", nameof(query));

        var columns = await connection.WithRawConnectionAsync(async (rawConnection, transaction, ct) =>
        {
            using var command = rawConnection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            for (var i = 0; i < parameters.Count; i++)
            {
                var parameter = command.CreateParameter();
                connection.Driver.BindParameter(parameter, i, parameters[i]);
                command.Parameters.Add(parameter);
            }
            var reader = await command.ExecuteReaderAsync(CommandBehavior.SchemaOnly | CommandBehavior.KeyInfo, ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                var metadata = await reader.GetColumnSchemaAsync(ct).ConfigureAwait(false);
                var schema = new SqlColumnSchema[metadata.Count];
                for (var i = 0; i < metadata.Count; i++)
                {
                    var column = metadata[i];
                    schema[i] = new SqlColumnSchema(
                        column.ColumnName,
                        column.DataType ?? typeof(object),
                        column.AllowDBNull ?? true);
                }
                return (IReadOnlyList<SqlColumnSchema>)schema;
            }
        }, useReadReplica: true, cancellationToken).ConfigureAwait(false);

        if (expectedColumns is not null)
            AssertColumnsMatch(columns, expectedColumns);
        return columns;
    }

    private static void AssertColumnsMatch(
        IReadOnlyList<SqlColumnSchema> actual,
        IReadOnlyList<(string Name, Type Type)> expected)
    {
        if (actual.Count != expected.Count)
            throw new InvalidOperationException($"Expected {expected.Count} columns, got {actual.Count}.");
        for (var i = 0; i < expected.Count; i++)
        {
            if (!string.Equals(actual[i].Name, expected[i].Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Column {i} expected '{expected[i].Name}', got '{actual[i].Name}'.");
            if (actual[i].DataType != expected[i].Type)
                throw new InvalidOperationException($"Column '{actual[i].Name}' expected {expected[i].Type.Name}, got {actual[i].DataType.Name}.");
        }
    }
}
