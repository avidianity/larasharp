using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates array membership (<c>= ANY(@p)</c>, <c>&lt;&gt; ALL(@p)</c>) on a bound array parameter, with or without an array cast.</summary>
internal static class SqliteArrayMembershipTranslator
{
    private static readonly FrozenSet<SqlValueType> SupportedTypes = new[]
    {
        SqlValueType.SmallInt, SqlValueType.Integer, SqlValueType.BigInt,
        SqlValueType.Text, SqlValueType.BinaryText, SqlValueType.Uuid,
    }.ToFrozenSet();

    internal static TranslatedExpr Translate(A_Expr expr, bool isAll, SqliteTranslationContext context)
    {
        if (!context.InConditionContext)
            return context.FailExpr("= ANY(...) / <> ALL(...)", "SQLite translation of = ANY(@param) and <> ALL(@param) is only allowed in boolean conditions (WHERE, ON, HAVING, FILTER), not in select lists.", "Move the condition to WHERE/ON/HAVING/FILTER or write a handwritten SQLite query.");
        if (!IsMembershipOperator(expr, isAll) || !TryReadParameter(expr.Rexpr, context, out var parameter, out var elementType))
            return context.FailExpr("= ANY(...) / ALL(...)", "Only 'expr = ANY(@param)' and 'expr <> ALL(@param)' with a bound array parameter are supported in SQLite.", "Use '= ANY(@param)' or '<> ALL(@param)' with a bound parameter, or write a handwritten SQLite query.");

        var value = SqliteExpressionTranslator.Translate(expr.Lexpr, context);
        if (!SupportedTypes.Contains(value.Type))
            return context.FailExprType(value.Type, "= ANY(@param) / <> ALL(@param)", $"Array membership comparison is not supported for '{value.Type}' in SQLite.", "Use integer, bigint, text, or uuid columns with '= ANY(@param)' / '<> ALL(@param)'.");

        if (elementType is { } type && !IsComparable(value.Type, type))
            return context.FailExpr($"= ANY(@param::{type}[])", $"PostgreSQL cannot compare '{value.Type}' with elements of type '{type}'.", "Cast the parameter to an array of the column type.");

        var guard = elementType is { } castType ? RenderElementGuard(parameter, castType) : string.Empty;
        var inOp = isAll ? "NOT IN" : "IN";
        return new TranslatedExpr(
            $"(CASE WHEN {parameter} IS NULL THEN NULL{guard} ELSE ({value.Sql} {inOp} (SELECT value FROM json_each({parameter}))) END)",
            SqlValueType.Boolean);
    }

    private static bool TryReadParameter(Node? node, SqliteTranslationContext context, out SqlFragment parameter, out SqlValueType? elementType)
    {
        elementType = null;
        parameter = string.Empty;
        if (node?.TypeCast is { TypeName.ArrayBounds.Count: 1, Arg.ParamRef: not null } cast)
        {
            SqliteFieldGuard.Verify(cast, context);
            var element = cast.TypeName.Clone();
            element.ArrayBounds.Clear();
            var columnType = SqliteTypeTranslator.TranslateColumnType(element, context);
            if (columnType.SizeLimit is not null)
                return false;
            elementType = columnType.ValueType;
            node = cast.Arg;
        }
        if (node?.ParamRef is null)
            return false;
        parameter = SqliteExpressionTranslator.Translate(node, context).Sql;
        return true;
    }

    private static bool IsComparable(SqlValueType value, SqlValueType element) =>
        SqliteTypeRules.IsInteger(value)
            ? SqliteTypeRules.IsInteger(element)
            : value == element || (SqliteTypeRules.IsText(value) && element == SqlValueType.Text);

    private static bool IsMembershipOperator(A_Expr expr, bool isAll)
    {
        var op = expr.Name.Count == 1 ? expr.Name[0].String?.Sval : null;
        return expr.Lexpr is not null && (isAll ? op is "<>" or "!=" : op == "=");
    }

    /// <summary>PostgreSQL rejects an element that does not fit the cast, so SQLite must not skip it silently.</summary>
    private static SqlFragment RenderElementGuard(SqlFragment parameter, SqlValueType type) =>
        $" WHEN EXISTS (SELECT 1 FROM json_each({parameter}) WHERE type <> 'null' AND NOT {RenderElementCheck(type)}) "
        + $"THEN {SqliteRuntimeGuard.Raise($"parameter is not an array of type {type}", parameter)}";

    private static SqlFragment RenderElementCheck(SqlValueType type) => type switch
    {
        SqlValueType.SmallInt => "(type = 'integer' AND value BETWEEN -32768 AND 32767)",
        SqlValueType.Integer => "(type = 'integer' AND value BETWEEN -2147483648 AND 2147483647)",
        SqlValueType.BigInt => "type = 'integer'",
        SqlValueType.Uuid => $"(type = 'text' AND value GLOB '{SqliteRuntimeGuard.UuidPattern}')",
        _ => "type = 'text'",
    };
}
