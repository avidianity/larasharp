using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL set operations, <c>VALUES</c> queries, and unnamed result column names for SQLite.</summary>
internal static class SqliteSelectValuesHelper
{
    internal static (string Sql, List<SqliteSelectTranslator.OutputColumn> OutputColumns) TranslateSetOperation(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        var op = MapSetOperator(select);
        if (op is null)
        {
            context.Fail($"{select.Op} ALL",
                "SQLite does not support INTERSECT ALL or EXCEPT ALL.",
                "Use INTERSECT/EXCEPT without ALL or write a handwritten SQLite query.");
            return ("SELECT 0", []);
        }

        var (leftSql, leftCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Larg, context, expectedTypes, expectedContext);
        var (rightSql, rightCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Rarg, context, expectedTypes, expectedContext);

        var finalCols = leftCols;
        if (expectedTypes is null && leftCols.Count > 0 && leftCols.Count == rightCols.Count)
            (leftSql, rightSql, finalCols) = UnifySetOperationBranches(select, leftSql, leftCols, rightSql, rightCols, context);

        if (NeedsSetOpWrapper(select.Larg))
            leftSql = $"SELECT * FROM ({leftSql})";
        if (NeedsSetOpWrapper(select.Rarg))
            rightSql = $"SELECT * FROM ({rightSql})";

        var parts = new List<string> { leftSql, op, rightSql };
        SqliteSelectTranslator.AppendOrderAndLimit(select, parts, finalCols, hasStar: false, context);
        return (string.Join(' ', parts), finalCols);
    }

    internal static (string Sql, List<SqliteSelectTranslator.OutputColumn> OutputColumns) TranslateValues(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        var rawRows = select.ValuesLists
            .Select(row => row.List.Items.Select(item => SqliteExpressionTranslator.Translate(item, context)).ToArray())
            .ToArray();

        var colCount = rawRows.Length > 0 ? rawRows[0].Length : 0;
        var unifiedRows = rawRows.Select(static r => new TranslatedExpr[r.Length]).ToArray();
        var outputCols = new List<SqliteSelectTranslator.OutputColumn>(colCount);

        for (var c = 0; c < colCount; c++)
        {
            var colType = UnifyValuesColumn(rawRows, unifiedRows, c, expectedTypes, expectedContext, context);
            outputCols.Add(new SqliteSelectTranslator.OutputColumn($"column{(c + 1).ToString(CultureInfo.InvariantCulture)}", colType));
        }

        var rows = unifiedRows.Select(static row => $"({string.Join(", ", row.Select(static x => x.Sql))})");
        var valuesSql = "VALUES " + string.Join(", ", rows);
        if (select.SortClause.Count == 0 && select.LimitCount is null && select.LimitOffset is null)
            return (valuesSql, outputCols);

        var parts = new List<string> { $"SELECT * FROM ({valuesSql})" };
        SqliteSelectTranslator.AppendOrderAndLimit(select, parts, outputCols, hasStar: false, context);
        return (string.Join(' ', parts), outputCols);
    }

    internal static string? InferPostgresColumnName(Node val) =>
        val.Unwrap() switch
        {
            ColumnRef colRef => colRef.Fields.LastOrDefault()?.String?.Sval,
            CollateClause collate => InferPostgresColumnName(collate.Arg),
            FuncCall call => ExtractLastAsciiLower(call.Funcname),
            TypeCast cast => InferCastColumnName(cast),
            SQLValueFunction svf => InferSqlValueFunctionName(svf.Op),
            var expr => InferFixedExpressionName(expr),
        };

    private static string? InferCastColumnName(TypeCast cast) =>
        cast.Arg.ColumnRef?.Fields.LastOrDefault()?.String?.Sval
        ?? (cast.Arg.FuncCall is { } call ? ExtractLastAsciiLower(call.Funcname) : null)
        ?? ExtractLastAsciiLower(cast.TypeName.Names);

    private static readonly FrozenSet<Type> UnnamedExpressionTypes = new[]
    {
        typeof(A_Const), typeof(A_Expr), typeof(BoolExpr), typeof(NullTest), typeof(BooleanTest), typeof(RowExpr),
    }.ToFrozenSet();

    private static string? InferFixedExpressionName(object? expr)
    {
        if (expr is null)
            return null;
        return expr switch
        {
            CoalesceExpr => "coalesce",
            MinMaxExpr mm => mm.Op == MinMaxOp.IsGreatest ? "greatest" : "least",
            CaseExpr ce => ce.Defresult?.ColumnRef?.Fields.LastOrDefault()?.String?.Sval ?? "case",
            A_Expr { Kind: A_Expr_Kind.AexprNullif } => "nullif",
            SubLink { SubLinkType: SubLinkType.ExistsSublink } => "exists",
            _ when UnnamedExpressionTypes.Contains(expr.GetType()) => "?column?",
            _ => null,
        };
    }

    private static string? ExtractLastAsciiLower(IList<Node> names) =>
        names.LastOrDefault()?.String?.Sval is { } raw
            ? Parsing.DirectiveParser.NormalizeAsciiLower(raw)
            : null;

    private static string? InferSqlValueFunctionName(SQLValueFunctionOp op) =>
        op switch
        {
            SQLValueFunctionOp.SvfopCurrentTimestamp => "current_timestamp",
            SQLValueFunctionOp.SvfopCurrentDate => "current_date",
            SQLValueFunctionOp.SvfopCurrentTime => "current_time",
            _ => null,
        };

    private static string? MapSetOperator(SelectStmt select) =>
        select.Op switch
        {
            SetOperation.SetopUnion => select.All ? "UNION ALL" : "UNION",
            SetOperation.SetopIntersect when !select.All => "INTERSECT",
            SetOperation.SetopExcept when !select.All => "EXCEPT",
            _ => null,
        };

    private static (string LeftSql, string RightSql, List<SqliteSelectTranslator.OutputColumn> FinalCols) UnifySetOperationBranches(
        SelectStmt select,
        string leftSql,
        List<SqliteSelectTranslator.OutputColumn> leftCols,
        string rightSql,
        List<SqliteSelectTranslator.OutputColumn> rightCols,
        SqliteTranslationContext context)
    {
        var unifiedTypes = new SqlValueType[leftCols.Count];
        var retranslateLeft = false;
        var retranslateRight = false;

        for (var i = 0; i < leftCols.Count; i++)
        {
            var lExpr = new TranslatedExpr("x", leftCols[i].Type, StringLiteral: leftCols[i].StringLiteral, IsParameter: leftCols[i].IsParameter);
            var rExpr = new TranslatedExpr("y", rightCols[i].Type, StringLiteral: rightCols[i].StringLiteral, IsParameter: rightCols[i].IsParameter);
            var (common, _) = SqliteTypeUnifier.Unify([lExpr, rExpr], ConversionContext.Implicit, "set operation", context);
            unifiedTypes[i] = common;
            if (common is not (SqlValueType.Unknown or SqlValueType.Null))
            {
                retranslateLeft |= NeedsBranchRetranslation(leftCols[i], common);
                retranslateRight |= NeedsBranchRetranslation(rightCols[i], common);
            }
        }

        if (retranslateLeft)
            (leftSql, leftCols) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Larg, context, unifiedTypes, ConversionContext.Implicit);
        if (retranslateRight)
            (rightSql, _) = SqliteSelectTranslator.TranslateWithOutputTypes(select.Rarg, context, unifiedTypes, ConversionContext.Implicit);

        var finalCols = new List<SqliteSelectTranslator.OutputColumn>(leftCols.Count);
        for (var i = 0; i < leftCols.Count; i++)
            finalCols.Add(new SqliteSelectTranslator.OutputColumn(leftCols[i].Name, unifiedTypes[i]));
        return (leftSql, rightSql, finalCols);
    }

    private static bool NeedsBranchRetranslation(SqliteSelectTranslator.OutputColumn col, SqlValueType targetType) =>
        col.Type != targetType
        || (col.StringLiteral is not null && !SqliteTypeRules.IsText(targetType))
        || (col.IsParameter && targetType is SqlValueType.Date or SqlValueType.Timestamp or SqlValueType.Timestamptz);

    private static bool NeedsSetOpWrapper(SelectStmt branch) =>
        branch.Op != SetOperation.SetopNone
        || branch.SortClause.Count > 0
        || branch.LimitCount is not null
        || branch.LimitOffset is not null;

    private static SqlValueType UnifyValuesColumn(
        TranslatedExpr[][] rawRows,
        TranslatedExpr[][] unifiedRows,
        int colIndex,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        var colExprs = new TranslatedExpr[rawRows.Length];
        for (var r = 0; r < rawRows.Length; r++)
            colExprs[r] = colIndex < rawRows[r].Length ? rawRows[r][colIndex] : new TranslatedExpr("NULL", SqlValueType.Null);

        var (colType, converted) = ConvertOrUnifyColumn(colExprs, colIndex, expectedTypes, expectedContext, context);
        for (var r = 0; r < rawRows.Length; r++)
        {
            if (colIndex < unifiedRows[r].Length)
                unifiedRows[r][colIndex] = converted[r];
        }
        return colType;
    }

    private static (SqlValueType Type, TranslatedExpr[] Converted) ConvertOrUnifyColumn(
        TranslatedExpr[] colExprs,
        int colIndex,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        SqliteTranslationContext context)
    {
        if (expectedTypes is not null && colIndex < expectedTypes.Count && expectedTypes[colIndex] != SqlValueType.Unknown)
        {
            var target = expectedTypes[colIndex];
            var converted = new TranslatedExpr[colExprs.Length];
            for (var r = 0; r < colExprs.Length; r++)
                converted[r] = SqliteConversionTable.Convert(colExprs[r], target, expectedContext, "VALUES", context);
            return (target, converted);
        }
        return SqliteTypeUnifier.Unify(colExprs, ConversionContext.Implicit, "VALUES", context);
    }
}
