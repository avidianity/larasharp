using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// The columns of one query level that a condition proves not to be zero for the expression that is translated now, as <c>where visits &gt; 0</c>
/// does for <c>orders / visits</c>. Such a divisor needs no check.
/// </summary>
internal sealed class SqliteNonzeroColumns
{
    private HashSet<(string? Qualifier, string Name)> inRow = [];
    private HashSet<(string? Qualifier, string Name)> inBranch = [];

    internal bool Contains(Node divisor) => TryReadColumn(divisor) is { } column && (inRow.Contains(column) || inBranch.Contains(column));

    /// <summary>Uses <c>WHERE</c> for the clauses that PostgreSQL computes after it.</summary>
    internal void StartRows(Node? where) => inRow = [.. FindProven(where, holds: true)];

    /// <summary>Forgets <c>WHERE</c> while the clause itself is translated.</summary>
    internal void EndRows() => inRow = [];

    /// <summary>Translates a part of an expression that runs only when a condition holds, or only when it does not hold.</summary>
    internal T InBranch<T>(IEnumerable<(Node Condition, bool Holds)> conditions, Func<T> translate) =>
        Use([.. inBranch, .. conditions.SelectMany(static c => FindProven(c.Condition, c.Holds))], translate);

    /// <summary>Translates an aggregate or window function, which both databases compute before the <c>CASE</c> around it.</summary>
    internal T OutsideBranches<T>(Func<T> translate) => Use([], translate);

    private T Use<T>(HashSet<(string? Qualifier, string Name)> branch, Func<T> translate)
    {
        var previous = inBranch;
        inBranch = branch;
        try
        {
            return translate();
        }
        finally
        {
            inBranch = previous;
        }
    }

    private static IEnumerable<(string? Qualifier, string Name)> FindProven(Node? condition, bool holds)
    {
        if (condition?.BoolExpr is { } combined)
            return FindProvenInCombination(combined, holds);
        return condition?.AExpr is { Name.Count: 1, Lexpr: not null } comparison && FindComparedColumn(comparison, holds) is { } column ? [column] : [];
    }

    private static IEnumerable<(string? Qualifier, string Name)> FindProvenInCombination(BoolExpr combined, bool holds)
    {
        if (combined.Boolop == BoolExprType.NotExpr)
            return FindProven(combined.Args[0], !holds);
        return (combined.Boolop == BoolExprType.AndExpr) == holds ? combined.Args.SelectMany(a => FindProven(a, holds)) : [];
    }

    private static (string? Qualifier, string Name)? FindComparedColumn(A_Expr comparison, bool holds)
    {
        var left = TryReadColumn(comparison.Lexpr);
        if (comparison.Kind != A_Expr_Kind.AexprOp)
            return holds && ExcludesZero(comparison) ? left : null;
        var constant = SqliteConstantNumber.TryRead(left is null ? comparison.Lexpr : comparison.Rexpr)?.Value;
        if (constant is not { } value)
            return null;
        var op = comparison.Name[0].String.Sval;
        var isTrueForZero = left is null ? Compare(value, op, 0) : Compare(0, op, value);
        return isTrueForZero == !holds ? left ?? TryReadColumn(comparison.Rexpr) : null;
    }

    /// <summary>Whether <c>IN</c>, <c>NOT IN</c> or <c>BETWEEN</c> with constants is not true for zero.</summary>
    private static bool ExcludesZero(A_Expr comparison)
    {
        var values = comparison.Rexpr?.List?.Items.Select(static i => SqliteConstantNumber.TryRead(i)?.Value).ToArray() ?? [];
        return comparison.Kind switch
        {
            A_Expr_Kind.AexprIn when comparison.Name[0].String.Sval == "=" => values.Length > 0 && !values.Contains(null) && !values.Contains(0),
            A_Expr_Kind.AexprIn => values.Contains(0),
            A_Expr_Kind.AexprBetween => values is [> 0, _] or [_, < 0],
            _ => false,
        };
    }

    private static bool? Compare(decimal left, string op, decimal right) => op switch
    {
        "=" => left == right,
        "<>" or "!=" => left != right,
        "<" => left < right,
        "<=" => left <= right,
        ">" => left > right,
        ">=" => left >= right,
        _ => null,
    };

    private static (string? Qualifier, string Name)? TryReadColumn(Node? node) =>
        node?.ColumnRef?.Fields.Select(static f => f.String?.Sval).ToArray() switch
        {
            [{ } name] => (null, name),
            [{ } qualifier, { } name] => (qualifier, name),
            _ => null,
        };
}
