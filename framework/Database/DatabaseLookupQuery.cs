using Larasharp.Framework.Database.Contracts;
using System.Text.RegularExpressions;

namespace Larasharp.Framework.Database;

/// <summary>The parts of <see cref="IDatabaseDriver.ExistsAsync"/> that most databases have in common. A driver does not have to use them.</summary>
public static partial class DatabaseLookupQuery
{
    /// <summary>Builds the query of a lookup. It refuses a name of a table or column that is more than a plain name.</summary>
    /// <remarks>
    /// The query has the form <c>SELECT EXISTS (...)</c>. A driver for a database that refuses this form, such as SQL Server, writes its own query.
    /// </remarks>
    /// <param name="lookup">The lookup.</param>
    /// <param name="matchValue">Compares the column of the lookup with its value.</param>
    /// <param name="matchFilter">Compares the column of a filter with its value, which is never null.</param>
    public static SqlQuery Build(
        DatabaseLookup lookup, Func<SqlQuery, SqlQuery> matchValue, Func<SqlQuery, DatabaseLookupFilter, SqlQuery> matchFilter)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(matchValue);
        ArgumentNullException.ThrowIfNull(matchFilter);
        var table = TableOf(lookup.Table);
        List<SqlQuery> conditions = [matchValue(ColumnOf(lookup.Column))];
        foreach (var filter in lookup.Filters)
        {
            var column = ColumnOf(filter.Column);
            conditions.Add(filter switch
            {
                { Value: null, Negate: true } => SqlQuery.From($"{column} IS NOT NULL"),
                { Value: null } => SqlQuery.From($"{column} IS NULL"),
                _ => matchFilter(column, filter),
            });
        }

        return SqlQuery.From($"SELECT EXISTS (SELECT 1 FROM {table} WHERE {SqlQuery.WhereAnd(conditions)})");
    }

    /// <summary>Tells whether a value contains the character NUL. No client can store it in a text column, so no row can have it.</summary>
    public static bool HasNul(DatabaseLookup lookup)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        return HasNul(lookup.Value) || lookup.Filters.Any(static filter => HasNul(filter.Value));
    }

    /// <summary>
    /// Runs the query, so that a failure does not end the transaction of the caller. It uses a savepoint only for a driver with
    /// <see cref="IDatabaseDriver.FailedStatementAbortsTransaction"/>. Every other database keeps the transaction, and may not have savepoints.
    /// </summary>
    public static Task<bool> RunAsync(IDatabaseConnection connection, SqlQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return connection.Driver.FailedStatementAbortsTransaction
            && DatabaseTransaction.Current is { } active && ReferenceEquals(active.DataSource, connection.WriteSource)
            ? connection.TransactionAsync(_ => connection.ScalarAsync<bool>(query, cancellationToken), cancellationToken: cancellationToken)
            : connection.ScalarAsync<bool>(query, cancellationToken);
    }

    private static bool HasNul(object? value) =>
        value is '\0' || (value is string text && text.Contains('\0', StringComparison.Ordinal));

    private static SqlQuery TableOf(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return TablePattern().IsMatch(value)
            ? SqlQuery.Qualified(value.Split('.'))
            : throw new ArgumentException($"Invalid SQL table identifier '{value}'.", nameof(value));
    }

    private static SqlQuery ColumnOf(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return ColumnPattern().IsMatch(value)
            ? SqlQuery.Identifier(value)
            : throw new ArgumentException($"Invalid SQL column identifier '{value}'.", nameof(value));
    }

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex TablePattern();

    [GeneratedRegex(@"^[a-zA-Z_][a-zA-Z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ColumnPattern();
}
