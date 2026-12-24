using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL JSON extraction (<c>-&gt;</c>, <c>-&gt;&gt;</c>) operators.</summary>
internal static class SqliteJsonTranslator
{
    internal static TranslatedExpr TranslateJsonExtract(string op, Node lexpr, Node rexpr, SqliteTranslationContext context)
    {
        var lhs = SqliteExpressionTranslator.Translate(lexpr, context);
        var rhs = SqliteExpressionTranslator.Translate(rexpr, context);
        if (lhs.Type is not (SqlValueType.Json or SqlValueType.Jsonb))
            return context.FailExprType(lhs.Type, $"JSON operator '{op}'", $"JSON operator '{op}' requires a json or jsonb left operand (got '{lhs.Type}').", "Ensure the column is typed as json or jsonb.");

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

        SqlFragment sql = $"(CASE json_type({lhs.Sql}, {jsonPath}) WHEN 'null' THEN NULL WHEN 'true' THEN 'true' WHEN 'false' THEN 'false' WHEN 'text' THEN ({lhs.Sql} ->> {jsonPath}) ELSE ({lhs.Sql} -> {jsonPath}) END)";
        return new TranslatedExpr(sql, SqlValueType.Text);
    }
}
