using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL JSON extraction (<c>-&gt;</c>, <c>-&gt;&gt;</c>) and array membership (<c>= ANY</c>, <c>&lt;&gt; ALL</c>) operators.</summary>
internal static class SqliteJsonAndArrayHelper
{
    private static readonly FrozenSet<SqlValueType> AnyAllSupportedTypes = new[]
    {
        SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt,
        SqlValueType.Text, SqlValueType.BinaryText, SqlValueType.Uuid,
    }.ToFrozenSet();

    internal static TranslatedExpr TranslateJsonExtract(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (lhs.Type is not (SqlValueType.Json or SqlValueType.Jsonb))
            return context.FailExpr($"JSON operator '{op}'", $"JSON operator '{op}' requires a json or jsonb left operand (got '{lhs.Type}').", "Ensure the column is typed as json or jsonb.");

        string jsonPath;
        if (rhs.StringLiteral is not null)
        {
            var escaped = rhs.StringLiteral.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
            jsonPath = SqliteIdentifierHelper.QuoteStringLiteral($"$.\"{escaped}\"");
        }
        else if (rhs.IntLiteral is >= 0)
        {
            jsonPath = SqliteIdentifierHelper.QuoteStringLiteral($"$[{rhs.IntLiteral.Value.ToString(CultureInfo.InvariantCulture)}]");
        }
        else
        {
            return context.FailExpr($"JSON operator '{op}'",
                "JSON extraction requires a constant string key or non-negative integer array index.",
                "Use a literal key/index or write a handwritten SQLite query.");
        }

        if (op == "->")
            return new TranslatedExpr($"({lhs.Sql} -> {jsonPath})", lhs.Type);

        var sql = $"(CASE json_type({lhs.Sql}, {jsonPath}) WHEN 'null' THEN NULL WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' WHEN 'text' THEN ({lhs.Sql} ->> {jsonPath}) ELSE ({lhs.Sql} -> {jsonPath}) END)";
        return new TranslatedExpr(sql, SqlValueType.Text);
    }

    internal static TranslatedExpr TranslateAnyAll(A_Expr expr, bool isAll, SqliteTranslationContext context)
    {
        if (!context.InConditionContext)
            return context.FailExpr("= ANY(...) / <> ALL(...)", "SQLite translation of = ANY(@param) and <> ALL(@param) is only allowed in boolean conditions (WHERE, ON, HAVING, FILTER), not in select lists.", "Move the condition to WHERE/ON/HAVING/FILTER or write a handwritten SQLite query.");
        var op = expr.Name.Count == 1 ? expr.Name[0].String?.Sval : null;
        if (!(isAll ? op is "<>" or "!=" : op == "=") || expr.Lexpr is null || expr.Rexpr?.ParamRef is null)
            return context.FailExpr("= ANY(...) / ALL(...)", "Only 'expr = ANY(@param)' and 'expr <> ALL(@param)' with a bound array parameter are supported in SQLite.", "Use '= ANY(@param)' or '<> ALL(@param)' with a bound parameter, or write a handwritten SQLite query.");
        var lhs = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(expr.Rexpr, context);
        if (!AnyAllSupportedTypes.Contains(lhs.Type))
            return context.FailExpr("= ANY(@param) / <> ALL(@param)", $"Array membership comparison is not supported for '{lhs.Type}' in SQLite.", "Use integer, bigint, text, or uuid columns with '= ANY(@param)' / '<> ALL(@param)'.");
        var inOp = isAll ? "NOT IN" : "IN";
        return new TranslatedExpr($"(CASE WHEN {rhs.Sql} IS NULL THEN NULL ELSE ({lhs.Sql} {inOp} (SELECT value FROM json_each({rhs.Sql}))) END)", SqlValueType.Boolean);
    }
}
