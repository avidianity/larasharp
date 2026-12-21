using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;

namespace Larasharp.Framework.Testing;

/// <summary>
/// Validates raw <see cref="SqlQuery"/> and named SQL files against a live database schema using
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

        var columns = await InspectAsync(
            connection,
            sql,
            command => BindPositional(connection.Driver, command, parameters),
            cancellationToken).ConfigureAwait(false);
        if (expectedColumns is not null)
            AssertColumnsMatch(columns, expectedColumns);
        return columns;
    }

    public static Task<IReadOnlyList<SqlColumnSchema>> VerifyAsync<TRow>(
        IDatabaseConnection connection,
        SqlQueryBuilder query,
        CancellationToken cancellationToken = default) where TRow : ISqlRow<TRow> =>
        VerifyAsync<TRow>(connection, query.Build(), cancellationToken);

    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyAsync<TRow>(
        IDatabaseConnection connection,
        SqlQuery query,
        CancellationToken cancellationToken = default) where TRow : ISqlRow<TRow>
    {
        var columns = await VerifyAsync(connection, query, expectedColumns: null, cancellationToken).ConfigureAwait(false);
        AssertRowMatches<TRow>(columns);
        return columns;
    }

    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyFileAsync(
        IDatabaseConnection connection,
        string name,
        IReadOnlyList<(string Name, object? Value)>? parameters = null,
        IReadOnlyList<(string Name, Type Type)>? expectedColumns = null,
        string? directory = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var queriesDirectory = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "database"), "queries");
        var sql = SqlFileCatalog.Read(queriesDirectory, name);
        var values = parameters ?? [];
        var columns = await InspectAsync(connection, sql, command => BindNamed(command, values), cancellationToken).ConfigureAwait(false);
        if (expectedColumns is not null)
            AssertColumnsMatch(columns, expectedColumns);
        return columns;
    }

    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyFileAsync<TRow>(
        IDatabaseConnection connection,
        string name,
        IReadOnlyList<(string Name, object? Value)>? parameters = null,
        string? directory = null,
        CancellationToken cancellationToken = default) where TRow : ISqlRow<TRow>
    {
        var columns = await VerifyFileAsync(connection, name, parameters, expectedColumns: null, directory, cancellationToken).ConfigureAwait(false);
        AssertRowMatches<TRow>(columns);
        return columns;
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test verifier inspects rendered parameterized SqlQuery statements and trusted SQL files.")]
    private static Task<IReadOnlyList<SqlColumnSchema>> InspectAsync(
        IDatabaseConnection connection,
        string sql,
        Action<DbCommand> bind,
        CancellationToken cancellationToken) =>
        connection.WithRawConnectionAsync(async (rawConnection, transaction, ct) =>
        {
            using var command = rawConnection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = sql;
            bind(command);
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
        }, useReadReplica: true, cancellationToken);

    private static void BindPositional(IDatabaseDriver driver, DbCommand command, IReadOnlyList<object?> parameters)
    {
        for (var i = 0; i < parameters.Count; i++)
        {
            var parameter = command.CreateParameter();
            driver.BindParameter(parameter, i, parameters[i]);
            command.Parameters.Add(parameter);
        }
    }

    private static void BindNamed(DbCommand command, IReadOnlyList<(string Name, object? Value)> parameters)
    {
        foreach (var (paramName, value) in parameters)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = paramName;
            parameter.Value = value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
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

    private static void AssertRowMatches<TRow>(IReadOnlyList<SqlColumnSchema> actual) where TRow : ISqlRow<TRow>
    {
        var byName = actual.ToDictionary(column => column.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var expected in TRow.Columns)
        {
            if (!byName.TryGetValue(expected.Name, out var found))
                throw new InvalidOperationException($"Column '{expected.Name}' required by {typeof(TRow).Name} was not returned.");
            if (found.DataType != expected.DataType)
                throw new InvalidOperationException($"Column '{expected.Name}' expected {expected.DataType.Name}, got {found.DataType.Name}.");
            if (found.AllowNull && !expected.AllowNull)
                throw new InvalidOperationException($"Column '{expected.Name}' is nullable in the database but non-nullable on {typeof(TRow).Name}.");
        }
    }
}
