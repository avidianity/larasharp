using Larasharp.Framework.Database.Contracts;
using System.Data;
using System.Text;

namespace Larasharp.Framework.Database;

/// <summary>
/// Driver-agnostic, immutable SQL statement with bound parameters and safe identifier placeholders.
/// Build queries with <see cref="From(SqlQueryBuilder)"/> so every interpolated value becomes a parameter.
/// </summary>
public sealed class SqlQuery
{
    public static SqlQuery Empty { get; } = new([]);

    private readonly Part[] parts;

    private SqlQuery(Part[] parts) => this.parts = parts;

    internal ReadOnlySpan<Part> Parts => parts;

    public bool IsEmpty => parts.Length == 0;

    public static SqlQuery From(SqlQueryBuilder builder) => builder.Build();

    public static SqlQuery Raw(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);
        return sql.Length == 0 ? Empty : new([Part.Raw(sql)]);
    }

    public static string QuoteDoubleQuotedIdentifier(string identifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identifier);
        if (identifier.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("Identifiers cannot contain NUL characters.", nameof(identifier));
        return $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }

    public static SqlQuery Identifier(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return new([Part.Identifier(name)]);
    }

    public static SqlQuery Qualified(params string[] identifiers)
    {
        ArgumentNullException.ThrowIfNull(identifiers);
        if (identifiers.Length == 0)
            throw new ArgumentException("At least one identifier is required.", nameof(identifiers));
        return Join(".", identifiers.Select(Identifier));
    }

    public static SqlQuery Parameter(object? value) => new([Part.Parameter(value)]);

    public static SqlQuery Parameter(object? value, DbType? dbType, string? dataTypeName = null) =>
        new([Part.Parameter(new SqlParameter(value, dbType, dataTypeName))]);

    public static SqlQuery Jsonb(string? json) =>
        Parameter(json, dbType: null, dataTypeName: "jsonb");

    public static SqlQuery In<T>(IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var items = values.Select(value => Parameter(value)).ToArray();
        if (items.Length == 0)
            throw new ArgumentException("IN list cannot be empty. Use WhereIn for optional lists.", nameof(values));
        return Raw("(").Append(Join(", ", items)).AppendRaw(")");
    }

    public static SqlQuery WhereIn<T>(SqlQuery expression, IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(values);
        if (expression.IsEmpty)
            throw new ArgumentException("Expression cannot be empty.", nameof(expression));
        var items = values.Select(value => Parameter(value)).ToArray();
        return items.Length == 0
            ? Raw("1 = 0")
            : expression.AppendRaw(" in (").Append(Join(", ", items)).AppendRaw(")");
    }

    public static SqlQuery WhereAnd(IEnumerable<SqlQuery> conditions) => Join(" and ", conditions);

    public static SqlQuery Set(IEnumerable<SqlQuery> assignments) => Join(", ", assignments);

    public static SqlQuery Join(string separator, IEnumerable<SqlQuery> fragments)
    {
        ArgumentNullException.ThrowIfNull(separator);
        ArgumentNullException.ThrowIfNull(fragments);
        var combined = new List<Part>();
        var first = true;
        foreach (var fragment in fragments)
        {
            ArgumentNullException.ThrowIfNull(fragment);
            if (fragment.IsEmpty)
                continue;
            if (!first && separator.Length > 0)
                combined.Add(Part.Raw(separator));
            combined.AddRange(fragment.parts);
            first = false;
        }
        return combined.Count == 0 ? Empty : new([.. combined]);
    }

    public SqlQuery Append(SqlQueryBuilder builder) => Append(builder.Build());

    public SqlQuery Append(SqlQuery other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.IsEmpty)
            return this;
        if (IsEmpty)
            return other;
        var combined = new Part[parts.Length + other.parts.Length];
        parts.CopyTo(combined, 0);
        other.parts.CopyTo(combined, parts.Length);
        return new(combined);
    }

    public SqlQuery AppendRaw(string sql) => Append(Raw(sql));

    public SqlQuery AppendIdentifier(string name) => Append(Identifier(name));

    public (string Sql, IReadOnlyList<object?> Parameters) Render(IDatabaseDriver driver)
    {
        ArgumentNullException.ThrowIfNull(driver);
        var sql = new StringBuilder();
        var parameters = new List<object?>();
        foreach (var part in parts)
        {
            switch (part.Kind)
            {
                case PartKind.Raw:
                    sql.Append((string)part.Value!);
                    break;
                case PartKind.Identifier:
                    sql.Append(driver.QuoteIdentifier((string)part.Value!));
                    break;
                case PartKind.Parameter:
                    sql.Append(driver.FormatParameter(parameters.Count));
                    parameters.Add(part.Value);
                    break;
            }
        }
        return (sql.ToString(), parameters);
    }

    internal static SqlQuery Create(List<Part> parts) =>
        parts.Count == 0 ? Empty : new([.. parts]);

    internal enum PartKind : byte
    {
        Raw,
        Identifier,
        Parameter,
    }

    internal readonly record struct Part(PartKind Kind, object? Value)
    {
        public static Part Raw(string text) => new(PartKind.Raw, text);
        public static Part Identifier(string name) => new(PartKind.Identifier, name);
        public static Part Parameter(object? value) => new(PartKind.Parameter, value);
    }
}
