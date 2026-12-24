using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using System.Collections.Frozen;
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
        var isSqlite = IsSqlite(connection);
        if (expectedColumns is not null)
            AssertColumnsMatch(columns, expectedColumns, isSqlite);
        else if (isSqlite)
            EnsureSqliteMetadataAvailable(columns);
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
        AssertRowMatches<TRow>(columns, IsSqlite(connection));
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
        var isSqlite = IsSqlite(connection);
        if (expectedColumns is not null)
            AssertColumnsMatch(columns, expectedColumns, isSqlite);
        else if (isSqlite)
            EnsureSqliteMetadataAvailable(columns);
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
        AssertRowMatches<TRow>(columns, IsSqlite(connection));
        return ToSchemas(columns);
    }

    private static Task<InspectedColumn[]> InspectQueryAsync(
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

    private static Task<InspectedColumn[]> InspectFileAsync(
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
    private static Task<InspectedColumn[]> InspectAsync(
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
                var schema = new InspectedColumn[metadata.Count];
                for (var i = 0; i < metadata.Count; i++)
                {
                    var column = metadata[i];
                    schema[i] = new InspectedColumn(
                        new SqlColumnSchema(
                            column.ColumnName,
                            column.DataType ?? typeof(object),
                            column.AllowDBNull ?? true),
                        column.DataTypeName,
                        !string.IsNullOrWhiteSpace(column.BaseTableName) && !string.IsNullOrWhiteSpace(column.DataTypeName));
                }
                return schema;
            }
        }, useReadReplica: true, cancellationToken);

    private static SqlColumnSchema[] ToSchemas(InspectedColumn[] columns) =>
        Array.ConvertAll(columns, static column => column.Schema);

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

    private static void AssertColumnsMatch(
        InspectedColumn[] actual,
        IReadOnlyList<(string Name, Type Type)> expected,
        bool isSqlite)
    {
        if (isSqlite)
            EnsureSqliteMetadataAvailable(actual);
        if (actual.Length != expected.Count)
            throw new InvalidOperationException($"Expected {expected.Count} columns, got {actual.Length}.");
        for (var i = 0; i < expected.Count; i++)
        {
            var column = actual[i].Schema;
            if (!string.Equals(column.Name, expected[i].Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Column {i} expected '{expected[i].Name}', got '{column.Name}'.");
            if (!CanRead(actual[i], expected[i].Type, isSqlite))
                throw new InvalidOperationException($"Column '{column.Name}' expected {expected[i].Type.Name}, got {column.DataType.Name}.");
        }
    }

    /// <summary>Accepts the reported CLR type and the alternative CLR types that drivers read from the same date or time column.</summary>
    private static bool CanRead(InspectedColumn column, Type expected, bool isSqlite)
    {
        var actual = column.Schema.DataType;
        if (actual == expected)
            return true;
        return isSqlite ? CanReadSqlite(actual, expected) : CanReadPostgres(column, actual, expected);
    }

    private static bool CanReadPostgres(InspectedColumn column, Type actual, Type expected)
    {
        if (IsPostgresUlidColumn(actual, expected))
            return true;
        var name = column.DataTypeName ?? "";
        if (IsPair(actual, expected, typeof(DateTime), typeof(DateTimeOffset)))
            return name.StartsWith("timestamp", StringComparison.OrdinalIgnoreCase)
                && (name.EndsWith("with time zone", StringComparison.OrdinalIgnoreCase) || name.StartsWith("timestamptz", StringComparison.OrdinalIgnoreCase));
        if (IsPair(actual, expected, typeof(DateTime), typeof(DateOnly)))
            return name.Equals("date", StringComparison.OrdinalIgnoreCase);
        return IsPair(actual, expected, typeof(TimeSpan), typeof(TimeOnly))
            && name.StartsWith("time", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsPostgresUlidColumn(Type actual, Type expected) =>
        (actual == typeof(string) && expected == typeof(Ulid))
        || (actual == typeof(string[]) && (expected == typeof(Ulid[]) || expected == typeof(Ulid?[])));

    private static readonly FrozenSet<Type> SqliteIntegerTypes =
        new[] { typeof(int), typeof(short), typeof(byte), typeof(sbyte), typeof(uint), typeof(ushort), typeof(bool) }.ToFrozenSet();

    private static readonly FrozenSet<Type> SqliteTextTypes =
        new[] { typeof(Guid), typeof(Ulid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeOnly), typeof(decimal), typeof(TimeSpan) }.ToFrozenSet();

    private static readonly FrozenSet<Type> SqliteRealTypes =
        new[] { typeof(float), typeof(decimal) }.ToFrozenSet();

    private static bool CanReadSqlite(Type actual, Type expected)
    {
        if (actual == typeof(long))
            return SqliteIntegerTypes.Contains(expected) || expected.IsEnum;
        if (actual == typeof(string))
            return SqliteTextTypes.Contains(expected);
        return actual == typeof(double) && SqliteRealTypes.Contains(expected);
    }

    private static bool IsSqlite(IDatabaseConnection connection) =>
        string.Equals(connection.Driver.Name, "sqlite", StringComparison.Ordinal);

    private static void EnsureSqliteMetadataAvailable(InspectedColumn[] columns)
    {
        foreach (var column in columns)
        {
            if (!column.HasDeclaredMetadata)
            {
                throw new NotSupportedException(
                    $"SQLite SchemaOnly metadata does not report a declared type or nullability for column '{column.Schema.Name}'.");
            }
        }
    }

    private static bool IsPair(Type actual, Type expected, Type first, Type second) =>
        (actual == first && expected == second) || (actual == second && expected == first);

    private static void AssertRowMatches<TRow>(InspectedColumn[] actual, bool isSqlite) where TRow : ISqlRow<TRow>
    {
        if (isSqlite)
            EnsureSqliteMetadataAvailable(actual);
        var byName = actual.ToDictionary(column => column.Schema.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var expected in TRow.Columns)
        {
            if (!byName.TryGetValue(expected.Name, out var found))
                throw new InvalidOperationException($"Column '{expected.Name}' required by {typeof(TRow).Name} was not returned.");
            if (!CanRead(found, expected.DataType, isSqlite))
                throw new InvalidOperationException($"Column '{expected.Name}' expected {expected.DataType.Name}, got {found.Schema.DataType.Name}.");
            if (found.Schema.AllowNull && !expected.AllowNull)
                throw new InvalidOperationException($"Column '{expected.Name}' is nullable in the database but non-nullable on {typeof(TRow).Name}.");
        }
    }

    private readonly record struct InspectedColumn(SqlColumnSchema Schema, string? DataTypeName, bool HasDeclaredMetadata);
}
