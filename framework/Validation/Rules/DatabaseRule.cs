using System.Text.RegularExpressions;

namespace Larasharp.Framework.Validation.Rules;

/// <summary>Shared fluent SQL query filter builder for <see cref="ExistsRule"/> and <see cref="UniqueRule"/>.</summary>
public abstract class DatabaseRule<TSelf> : RuleDescriptor
    where TSelf : DatabaseRule<TSelf>
{
    private static readonly Regex TableNamePattern = new(@"^[a-zA-Z_][a-zA-Z0-9_]*(\.[a-zA-Z_][a-zA-Z0-9_]*)?\z", RegexOptions.Compiled);
    private static readonly Regex ColumnNamePattern = new(@"^[a-zA-Z_][a-zA-Z0-9_]*\z", RegexOptions.Compiled);
    private readonly List<QueryClause> clauses = [];

    protected DatabaseRule(string name, string table, string? column)
        : base(name)
    {
        Table = ValidateTableName(table, nameof(table));
        Column = column is null ? null : ValidateColumnName(column, nameof(column));
    }

    /// <summary>Target database table name.</summary>
    public string Table { get; }

    /// <summary>Optional target column name (defaults to the validated field name).</summary>
    public string? Column { get; }

    /// <summary>Optional database connection name.</summary>
    public string? ConnectionName { get; private set; }

    /// <summary>Ordered SQL filter clauses applied to the lookup query.</summary>
    public IReadOnlyList<QueryClause> Clauses => clauses;

    /// <summary>Requires <paramref name="column"/> to equal <paramref name="value"/> (or be SQL NULL when <paramref name="value"/> is null).</summary>
    public TSelf Where(string column, object? value) =>
        value is null ? WhereNull(column) : AddClause("=", column, value);

    /// <summary>Requires <paramref name="column"/> to not equal <paramref name="value"/> (or be SQL NOT NULL when <paramref name="value"/> is null).</summary>
    public TSelf WhereNot(string column, object? value) =>
        value is null ? WhereNotNull(column) : AddClause("!=", column, value);

    /// <summary>Requires <paramref name="column"/> to be SQL NULL.</summary>
    public TSelf WhereNull(string column) => AddClause("IS NULL", column, null);

    /// <summary>Requires <paramref name="column"/> to be SQL NOT NULL.</summary>
    public TSelf WhereNotNull(string column) => AddClause("IS NOT NULL", column, null);

    /// <summary>Excludes soft-deleted rows where <paramref name="deletedAtColumn"/> is not NULL.</summary>
    public TSelf WithoutTrashed(string deletedAtColumn = "deleted_at") => WhereNull(deletedAtColumn);

    /// <summary>Targets a named database connection.</summary>
    public TSelf Connection(string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection);
        ConnectionName = connection;
        return (TSelf)this;
    }

    internal static string ValidateColumnName(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (!ColumnNamePattern.IsMatch(value))
        {
            throw new ArgumentException($"Invalid SQL column identifier '{value}'.", paramName);
        }

        return value;
    }

    internal static string ValidateTableName(string value, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        if (!TableNamePattern.IsMatch(value))
        {
            throw new ArgumentException($"Invalid SQL table identifier '{value}'.", paramName);
        }

        return value;
    }

    private TSelf AddClause(string op, string column, object? value)
    {
        var validColumn = ValidateColumnName(column, nameof(column));
        clauses.Add(new QueryClause(op, validColumn, value));
        return (TSelf)this;
    }
}
