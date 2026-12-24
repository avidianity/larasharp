using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// A piece of SQL that knows its column references and the facts about its evaluation. An interpolated string with fragments inside becomes a
/// fragment that keeps both. Convert to text only with <see cref="Text"/>, because plain text has no facts.
/// </summary>
[InterpolatedStringHandler]
internal sealed class SqlFragment
{
    private readonly List<(string? Text, SqlFragment? Child)> parts;
    private string? text;

    public SqlFragment(int literalLength, int formattedCount) => parts = new(literalLength > 0 ? formattedCount * 2 + 1 : formattedCount);

    /// <summary>Gets a fragment without SQL.</summary>
    internal static SqlFragment Empty { get; } = string.Empty;

    internal static SqlFragment Null { get; } = "NULL";

    internal string Text => text ??= AppendTo(new StringBuilder()).ToString();

    /// <summary>Gets the length of the SQL without rendering it, because nested checks can make it very long.</summary>
    internal long Length { get; private set; }

    internal SqlFacts Facts { get; private set; }

    /// <summary>Gets the names behind a fragment that only reads one column.</summary>
    internal (string? Qualifier, string Name)? Column { get; private init; }

    /// <summary>Gets the sides of a condition that compares one column with a value that is the same for every row.</summary>
    internal (SqlFragment Column, SqlFragment Value)? ConstantEquality { get; private init; }

    /// <summary>Gets whether the fragment is one call of an aggregate function, without <c>OVER</c>.</summary>
    internal bool IsAggregateCall { get; private init; }

    /// <summary>Gets whether the fragment raises an error on purpose whenever SQLite evaluates it.</summary>
    internal bool IsRaise { get; private init; }

    /// <summary>Whether PostgreSQL computes the value once, while it plans the query.</summary>
    internal bool IsConstant => !Has(SqlFacts.NotConstant);

    /// <summary>Whether the SQL can raise an error on purpose.</summary>
    internal bool IsGuarded => Has(SqlFacts.AnyCheck);

    /// <summary>Whether the SQL can raise an error on purpose that depends on the values of a row.</summary>
    internal bool IsRowGuarded => Has(SqlFacts.RowCheck);

    [return: NotNullIfNotNull(nameof(sql))]
    public static implicit operator SqlFragment?(string? sql)
    {
        if (sql is null)
            return null;
        var fragment = new SqlFragment(sql.Length, 0);
        fragment.AppendLiteral(sql);
        return fragment;
    }

    public static SqlFragment operator +(SqlFragment left, SqlFragment right) => $"{left}{right}";

    /// <summary>Builds a fragment from an interpolated string where the target type does not already ask for one.</summary>
    internal static SqlFragment Of(SqlFragment sql) => sql;

    internal static SqlFragment ReadColumn(string? qualifier, string name, SqlFacts facts = SqlFacts.None, string? reads = null)
    {
        var quoted = SqliteIdentifierHelper.QuoteIdentifier(name);
        var sql = qualifier is null ? quoted : $"{SqliteIdentifierHelper.QuoteIdentifier(qualifier)}.{quoted}";
        return new SqlFragment(0, 1) { Column = (qualifier, name), Facts = facts | SqlFacts.ReadsRow }.With(sql + reads);
    }

    /// <summary>Compares two values for equality.</summary>
    internal static SqlFragment Equal(SqlFragment left, SqlFragment right) =>
        new SqlFragment(0, 5) { ConstantEquality = FindConstantEquality(left, right) ?? FindConstantEquality(right, left) }
            .With("(").With(left).With(" = ").With(right).With(")");

    internal static SqlFragment Compare(SqlFragment left, string op, SqlFragment right) =>
        op == "=" ? Equal(left, right) : $"({left} {op} {right})";

    /// <summary>Puts parentheses around a list of values.</summary>
    internal static SqlFragment Row(IEnumerable<SqlFragment> values) => $"({Join(", ", values)})";

    internal static SqlFragment Join(string separator, IEnumerable<SqlFragment> items)
    {
        var joined = new SqlFragment(0, 4);
        foreach (var item in items)
        {
            if (joined.parts.Count > 0)
                joined.AppendLiteral(separator);
            joined.AppendFormatted(item);
        }
        return joined;
    }

    internal static SqlFragment Join(string separator, IEnumerable<string> items) => string.Join(separator, items);

    public void AppendLiteral(string value)
    {
        parts.Add((value, null));
        Length += value.Length;
    }

    public void AppendFormatted(string? value) => AppendLiteral(value ?? string.Empty);

    public void AppendFormatted(long value) => AppendLiteral(value.ToString(CultureInfo.InvariantCulture));

    public void AppendFormatted(SqlFragment? value)
    {
        if (value is null)
            return;
        parts.Add((null, value));
        Length += value.Length;
        Facts |= value.Facts;
    }

    public override string ToString() => Text;

    internal bool Has(SqlFacts any) => (Facts & any) != 0;

    /// <summary>Adds facts that the parts of the fragment do not show.</summary>
    internal SqlFragment WithFacts(SqlFacts added) => new SqlFragment(0, 1) { Column = Column, ConstantEquality = ConstantEquality, IsAggregateCall = IsAggregateCall }.With(this).Set(Facts | added);

    /// <summary>Removes facts that end with this fragment.</summary>
    internal SqlFragment WithoutFacts(SqlFacts removed) => new SqlFragment(0, 1) { Column = Column, ConstantEquality = ConstantEquality, IsAggregateCall = IsAggregateCall }.With(this).Set(Facts & ~removed);

    /// <summary>Marks the call of an aggregate function, which a window function can read like a column.</summary>
    internal SqlFragment AsAggregateCall() => new SqlFragment(0, 1) { IsAggregateCall = true }.With(this);

    /// <summary>Marks a call that raises an error.</summary>
    internal SqlFragment AsRaise() => new SqlFragment(0, 1) { IsRaise = true }.With(this);

    /// <summary>Returns the SQL without its runtime checks, for a value that nobody reads.</summary>
    internal SqlFragment WithoutChecks()
    {
        if (IsRaise)
            return Null;
        if (!IsGuarded)
            return this;
        var result = new SqlFragment(0, parts.Count);
        foreach (var (literal, child) in parts)
        {
            if (child is null)
                result.AppendLiteral(literal!);
            else
                result.AppendFormatted(child.WithoutChecks());
        }
        return result;
    }

    /// <summary>Replaces each column that the fragment reads, or returns <see langword="null"/> when one has no replacement.</summary>
    internal SqlFragment? Substitute(Func<(string? Qualifier, string Name), SqlFragment?> replace) =>
        Replace(static f => f.Column is not null, f => replace(f.Column!.Value));

    /// <summary>Replaces each input of the fragment: the columns outside aggregate functions, and the calls of these functions.</summary>
    internal SqlFragment ReplaceInputs(Func<SqlFragment, SqlFragment> replace) => Replace(IsInput, replace)!;

    internal bool HasInput(Predicate<SqlFragment> isMatch) =>
        IsInput(this) ? isMatch(this) : parts.Exists(p => p.Child?.HasInput(isMatch) == true);

    private static bool IsInput(SqlFragment fragment) => fragment.IsAggregateCall || fragment.Column is not null;

    private SqlFragment? Replace(Predicate<SqlFragment> isTarget, Func<SqlFragment, SqlFragment?> replace)
    {
        if (isTarget(this))
            return replace(this);
        if (!Has(SqlFacts.ReadsRow))
            return this;

        var (before, isKnown) = (SqlFacts.None, true);
        var result = new SqlFragment(0, parts.Count) { ConstantEquality = ReplaceEquality(isTarget, replace) };
        foreach (var (literal, child) in parts)
        {
            if (child is null)
            {
                result.AppendFormatted(literal);
                continue;
            }
            before |= child.Facts;
            var inner = child.Replace(isTarget, replace);
            isKnown &= inner is not null;
            result.AppendFormatted(inner);
        }
        return isKnown ? result.Set((result.Facts & (Facts | ~before)) | (Facts & ~before)) : null;
    }

    private (SqlFragment Column, SqlFragment Value)? ReplaceEquality(Predicate<SqlFragment> isTarget, Func<SqlFragment, SqlFragment?> replace) =>
        ConstantEquality is { } equality && equality.Column.Replace(isTarget, replace) is { Column: not null } column ? (column, equality.Value) : null;

    private static (SqlFragment Column, SqlFragment Value)? FindConstantEquality(SqlFragment column, SqlFragment value) =>
        column.Column is not null && !value.Has(SqlFacts.DependsOnRow | SqlFacts.Subquery | SqlFacts.Volatile) ? (column, value) : null;

    private SqlFragment With(SqlFragment value)
    {
        AppendFormatted(value);
        return this;
    }

    private SqlFragment Set(SqlFacts facts)
    {
        Facts = facts;
        return this;
    }

    private StringBuilder AppendTo(StringBuilder builder)
    {
        foreach (var (literal, child) in parts)
        {
            if (child is null)
                builder.Append(literal);
            else
                child.AppendTo(builder);
        }
        return builder;
    }
}
