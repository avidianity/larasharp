using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Translates <c>lag</c>, <c>lead</c>, <c>first_value</c>, <c>last_value</c> and <c>nth_value</c> over an expression that can fail. PostgreSQL computes
/// the expression only for the row that the function reads, and SQLite computes it for every row. So the function reads the columns and the
/// aggregates of the expression, and the expression is computed from them: <c>lag(a / b)</c> becomes <c>lag(a) / lag(b)</c>.
/// </summary>
internal static class SqliteLazyWindow
{
    private static readonly HashSet<string> Functions = new(StringComparer.OrdinalIgnoreCase) { "lag", "lead", "first_value", "last_value", "nth_value" };

    internal static bool Applies(string name) => Functions.Contains(name);

    /// <summary>Returns <see langword="null"/> for another function, and for arguments that cannot fail.</summary>
    internal static TranslatedExpr? TryTranslate(string name, FuncCall call, SqlFragment suffix, SqliteTranslationContext context)
    {
        if (call.Over is null || !Applies(name))
            return null;
        var args = SqliteFunctionTranslator.TranslateArguments(name, call, context);
        if (!Array.Exists(args, static a => a.Sql.Has(SqlFacts.Failure)))
            return null;

        var position = args.Length > 1 ? $", {args[1].Sql}" : SqlFragment.Empty;
        SqlFragment Read(SqlFragment value) => $"{name.ToUpperInvariant()}({value}{position}){suffix}";
        if (!CanSplit(args))
        {
            return context.FailExpr($"{name}() over an expression that can fail",
                "PostgreSQL computes the argument only for the rows that a frame reads, and SQLite computes it for every row, so it could fail where PostgreSQL does not.",
                "Prevent the error where the value is computed, for example with nullif(x, 0) for a divisor.");
        }
        var otherwise = args.Length > 2 ? $" ELSE {args[2].Sql}" : SqlFragment.Empty;
        return new TranslatedExpr(
            $"(CASE WHEN {Read("1")} IS NOT NULL THEN {args[0].Sql.ReplaceInputs(Read)}{otherwise} END)", SqliteFunctionValidator.InferReturnType(name, args));
    }

    /// <summary>
    /// Whether the columns and aggregates give the same value in the row that the function reads. A column that can fail belongs to a subquery
    /// that PostgreSQL merges with this query, so it is computed as late as the argument.
    /// </summary>
    private static bool CanSplit(TranslatedExpr[] args) =>
        !args[0].Sql.Has(SqlFacts.Subquery | SqlFacts.Volatile)
        && !args[0].Sql.HasInput(static input => input.Has(SqlFacts.Failure))
        && (args.Length < 2 || args[1].IntLiteral is not null);
}
