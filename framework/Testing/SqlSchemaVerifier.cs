using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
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
        var columns = await InspectQueryAsync(connection, query, cancellationToken).ConfigureAwait(false);
        EnsureDescribed(connection.Driver, columns);
        if (expectedColumns is not null)
            AssertColumnsMatch(connection.Driver, columns, expectedColumns);
        return ToSchemas(columns);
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
        var columns = await InspectQueryAsync(connection, query, cancellationToken).ConfigureAwait(false);
        EnsureDescribed(connection.Driver, columns);
        AssertRowMatches<TRow>(connection.Driver, columns);
        return ToSchemas(columns);
    }

    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyFileAsync(
        IDatabaseConnection connection,
        string name,
        IReadOnlyList<(string Name, object? Value)>? parameters = null,
        IReadOnlyList<(string Name, Type Type)>? expectedColumns = null,
        string? directory = null,
        CancellationToken cancellationToken = default)
    {
        var columns = await InspectFileAsync(connection, name, parameters, directory, cancellationToken).ConfigureAwait(false);
        EnsureDescribed(connection.Driver, columns);
        if (expectedColumns is not null)
            AssertColumnsMatch(connection.Driver, columns, expectedColumns);
        return ToSchemas(columns);
    }

    public static async Task<IReadOnlyList<SqlColumnSchema>> VerifyFileAsync<TRow>(
        IDatabaseConnection connection,
        string name,
        IReadOnlyList<(string Name, object? Value)>? parameters = null,
        string? directory = null,
        CancellationToken cancellationToken = default) where TRow : ISqlRow<TRow>
    {
        var columns = await InspectFileAsync(connection, name, parameters, directory, cancellationToken).ConfigureAwait(false);
        EnsureDescribed(connection.Driver, columns);
        AssertRowMatches<TRow>(connection.Driver, columns);
        return ToSchemas(columns);
    }

    private static Task<DbColumn[]> InspectQueryAsync(
        IDatabaseConnection connection,
        SqlQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(query);
        var (sql, parameters) = query.Render(connection.Driver);
        if (string.IsNullOrWhiteSpace(sql))
            throw new ArgumentException("SQL query cannot be empty.", nameof(query));
        return InspectAsync(connection, sql, command => BindPositional(connection.Driver, command, parameters), cancellationToken);
    }

    private static Task<DbColumn[]> InspectFileAsync(
        IDatabaseConnection connection,
        string name,
        IReadOnlyList<(string Name, object? Value)>? parameters,
        string? directory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var queriesDirectory = Path.Combine(directory ?? Path.Combine(AppContext.BaseDirectory, "database"), "queries");
        var sql = SqlFileCatalog.Read(queriesDirectory, connection.Driver.Name, name);
        var values = parameters ?? [];
        return InspectAsync(connection, sql, command => BindNamed(command, values), cancellationToken);
    }

    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "Test verifier inspects rendered parameterized SqlQuery statements and trusted SQL files.")]
    private static Task<DbColumn[]> InspectAsync(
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
                return metadata.ToArray();
            }
        }, useReadReplica: true, cancellationToken);

    private static SqlColumnSchema[] ToSchemas(DbColumn[] columns) => Array.ConvertAll(
        columns, static column => new SqlColumnSchema(column.ColumnName, column.DataType ?? typeof(object), AllowsNull(column)));

    private static bool AllowsNull(DbColumn column) => column.AllowDBNull ?? true;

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
            parameter.Value = value is Ulid ulid ? ulid.ToString() : value ?? DBNull.Value;
            command.Parameters.Add(parameter);
        }
    }

    private static void EnsureDescribed(IDatabaseDriver driver, DbColumn[] columns)
    {
        if (columns.Select(column => driver.ColumnProblem(column, expected: null)).FirstOrDefault(static problem => problem is not null) is { } problem)
            throw new NotSupportedException(problem);
    }

    private static void AssertColumnsMatch(IDatabaseDriver driver, DbColumn[] actual, IReadOnlyList<(string Name, Type Type)> expected)
    {
        if (actual.Length != expected.Count)
            throw new InvalidOperationException($"Expected {expected.Count} columns, got {actual.Length}.");
        for (var i = 0; i < expected.Count; i++)
        {
            if (!string.Equals(actual[i].ColumnName, expected[i].Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Column {i} expected '{expected[i].Name}', got '{actual[i].ColumnName}'.");
            if (driver.ColumnProblem(actual[i], expected[i].Type) is { } problem)
                throw new InvalidOperationException(problem);
        }
    }

    private static void AssertRowMatches<TRow>(IDatabaseDriver driver, DbColumn[] actual) where TRow : ISqlRow<TRow>
    {
        var byName = actual.ToDictionary(static column => column.ColumnName, StringComparer.OrdinalIgnoreCase);
        foreach (var expected in TRow.Columns)
        {
            if (!byName.TryGetValue(expected.Name, out var found))
                throw new InvalidOperationException($"Column '{expected.Name}' required by {typeof(TRow).Name} was not returned.");
            if (driver.ColumnProblem(found, expected.DataType) is { } problem)
                throw new InvalidOperationException(problem);
            if (AllowsNull(found) && !expected.AllowNull)
                throw new InvalidOperationException($"Column '{expected.Name}' is nullable in the database but non-nullable on {typeof(TRow).Name}.");
        }
    }
}
