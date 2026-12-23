using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Validation.Contracts;
using Npgsql;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Bootstrap;

/// <summary>Raw SQL implementation of <see cref="IDatabaseRuleChecker"/> backed by <see cref="IDatabaseConnection"/>.</summary>
public sealed class DatabaseRuleChecker(IDatabaseConnection connection, IDatabaseManager? manager = null) : IDatabaseRuleChecker
{
    private static readonly Regex TableNamePattern = new(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)?\z", RegexOptions.Compiled);
    private static readonly Regex ColumnNamePattern = new(@"^[a-zA-Z_][a-zA-Z0-9_]*\z", RegexOptions.Compiled);

    private readonly IDatabaseConnection connection = connection ?? throw new ArgumentNullException(nameof(connection));

    public async ValueTask<bool> ExistsAsync(DatabaseRuleQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (ContainsDisallowedText(query))
        {
            return false;
        }

        var sql = BuildQuery(query);
        if (UsesAmbientConnection(query.ConnectionName))
        {
            return await ExecuteExistsAsync(connection.OnWrite(), query, sql, cancellationToken).ConfigureAwait(false);
        }

        if (manager is null)
        {
            throw new InvalidOperationException($"Cannot resolve named database connection '{query.ConnectionName}' without an '{nameof(IDatabaseManager)}'.");
        }

        var target = manager.Connection(query.ConnectionName);
        if (target is DatabaseConnection concrete)
        {
            var scoped = concrete.CreateScope();
            await using var lifetime = scoped.ConfigureAwait(false);
            return await ExecuteExistsAsync(scoped.OnWrite(), query, sql, cancellationToken).ConfigureAwait(false);
        }

        return await ExecuteExistsAsync(target.OnWrite(), query, sql, cancellationToken).ConfigureAwait(false);
    }

    internal static SqlQuery BuildQuery(DatabaseRuleQuery query)
    {
        var table = ValidateTable(query.Table);
        var column = ValidateColumn(query.Column);
        var tableRef = SqlQuery.Qualified(table.Split('.'));
        var conditions = new List<SqlQuery>
        {
            SqlQuery.From($"{SqlQuery.Identifier(column)} = {BindUnknown(query.Value)}"),
        };

        if (query.IgnoreValue is not null)
        {
            var ignoreColumn = ValidateColumn(query.IgnoreColumn ?? "id");
            conditions.Add(SqlQuery.From($"{SqlQuery.Identifier(ignoreColumn)} <> {BindUnknown(query.IgnoreValue)}"));
        }

        if (query.Clauses is not null)
        {
            foreach (var clause in query.Clauses)
            {
                conditions.Add(BuildClause(clause));
            }
        }

        var where = SqlQuery.WhereAnd(conditions);
        return SqlQuery.From($"SELECT EXISTS (SELECT 1 FROM {tableRef} WHERE {where})");
    }

    private bool UsesAmbientConnection(string? connectionName) =>
        string.IsNullOrWhiteSpace(connectionName)
        || string.Equals(connectionName, connection.Name, StringComparison.Ordinal);

    private static async ValueTask<bool> ExecuteExistsAsync(
        IDatabaseConnection target,
        DatabaseRuleQuery query,
        SqlQuery sql,
        CancellationToken cancellationToken)
    {
        try
        {
            return await RunScalarAsync(target, sql, cancellationToken).ConfigureAwait(false);
        }
        catch (PostgresException ex) when (IsDirectCastError(ex) || ex.SqlState == PostgresErrorCodes.InvalidParameterValue)
        {
            if (IsDirectCastError(ex) && !HasExtraFilters(query))
            {
                return false;
            }

            if (await ProbeValueCastFailsAsync(target, query, cancellationToken).ConfigureAwait(false))
            {
                return false;
            }

            throw;
        }
    }

    private static async ValueTask<bool> ProbeValueCastFailsAsync(
        IDatabaseConnection target,
        DatabaseRuleQuery query,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await RunScalarAsync(target, BuildValueProbeQuery(query), cancellationToken).ConfigureAwait(false);
            return false;
        }
        catch (PostgresException ex) when (IsDirectCastError(ex) || ex.SqlState == PostgresErrorCodes.InvalidParameterValue)
        {
            return true;
        }
    }

    private static Task<bool> RunScalarAsync(
        IDatabaseConnection target,
        SqlQuery sql,
        CancellationToken cancellationToken)
    {
        var hasAmbientTx = DatabaseTransaction.Current is { } active
            && ReferenceEquals(active.DataSource, target.WriteSource);
        return hasAmbientTx
            ? target.TransactionAsync(_ => target.ScalarAsync<bool>(sql, cancellationToken), cancellationToken: cancellationToken)
            : target.ScalarAsync<bool>(sql, cancellationToken);
    }

    private static SqlQuery BuildValueProbeQuery(DatabaseRuleQuery query)
    {
        var tableRef = SqlQuery.Qualified(ValidateTable(query.Table).Split('.'));
        var column = SqlQuery.Identifier(ValidateColumn(query.Column));
        return SqlQuery.From($"SELECT EXISTS (SELECT 1 FROM {tableRef} WHERE {column} = {BindUnknown(query.Value)})");
    }

    private static bool HasExtraFilters(DatabaseRuleQuery query) =>
        query.IgnoreValue is not null || query.Clauses is { Count: > 0 };

    private static bool IsDirectCastError(PostgresException ex) =>
        ex.SqlState is PostgresErrorCodes.InvalidTextRepresentation
            or PostgresErrorCodes.NumericValueOutOfRange
            or PostgresErrorCodes.InvalidDatetimeFormat
            or PostgresErrorCodes.DatetimeFieldOverflow
            or PostgresErrorCodes.InvalidTimeZoneDisplacementValue;

    private static SqlQuery BuildClause(DatabaseRuleClause clause)
    {
        ArgumentNullException.ThrowIfNull(clause);
        var col = SqlQuery.Identifier(ValidateColumn(clause.Column));
        return clause.Kind switch
        {
            DatabaseRuleClauseKind.Equals when clause.Value is null => SqlQuery.From($"{col} IS NULL"),
            DatabaseRuleClauseKind.Equals => SqlQuery.From($"{col} = {BindUnknown(clause.Value)}"),
            DatabaseRuleClauseKind.NotEquals when clause.Value is null => SqlQuery.From($"{col} IS NOT NULL"),
            DatabaseRuleClauseKind.NotEquals => SqlQuery.From($"{col} <> {BindUnknown(clause.Value)}"),
            DatabaseRuleClauseKind.IsNull => SqlQuery.From($"{col} IS NULL"),
            DatabaseRuleClauseKind.IsNotNull => SqlQuery.From($"{col} IS NOT NULL"),
            _ => throw new ArgumentOutOfRangeException(nameof(clause), clause.Kind, "Unsupported database rule clause kind."),
        };
    }

    private static SqlQuery BindUnknown(object? value) =>
        SqlQuery.Parameter(FormatValue(value), dbType: null, dataTypeName: "unknown");

    private static string? FormatValue(object? value) =>
        value switch
        {
            null => null,
            string text => text,
            bool flag => flag ? "true" : "false",
            Guid guid => guid.ToString("D"),
            Enum enumValue => FormatEnum(enumValue),
            IFormattable formattable => FormatFormattable(formattable),
            _ => value.ToString(),
        };

    private static string? FormatEnum(Enum value) =>
        Convert.ToString(
            Convert.ChangeType(value, Enum.GetUnderlyingType(value.GetType()), CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);

    private static string FormatFormattable(IFormattable value) =>
        value is DateTime or DateTimeOffset or DateOnly or TimeOnly
            ? value.ToString("O", CultureInfo.InvariantCulture)
            : value.ToString(null, CultureInfo.InvariantCulture);

    private static bool ContainsDisallowedText(DatabaseRuleQuery query) =>
        HasNul(query.Value)
        || HasNul(query.IgnoreValue)
        || (query.Clauses is not null && query.Clauses.Any(static c => HasNul(c.Value)));

    private static bool HasNul(object? value) =>
        (value is string text && text.Contains('\0', StringComparison.Ordinal))
        || value is '\0';

    private static string ValidateTable(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!TableNamePattern.IsMatch(value))
            throw new ArgumentException($"Invalid SQL table identifier '{value}'.", nameof(value));
        return value;
    }

    private static string ValidateColumn(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!ColumnNamePattern.IsMatch(value))
            throw new ArgumentException($"Invalid SQL column identifier '{value}'.", nameof(value));
        return value;
    }
}
