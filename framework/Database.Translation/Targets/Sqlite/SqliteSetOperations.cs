using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>UNION</c>, <c>INTERSECT</c> and <c>EXCEPT</c> queries for SQLite.</summary>
internal static class SqliteSetOperations
{
    internal static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateSetOperation(
        SelectStmt select,
        bool isMerged,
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

        isMerged &= select.LimitCount is null && select.LimitOffset is null;
        var (leftSql, leftCols) = TranslateBranch(select.Larg, isMerged, null, context);
        var (rightSql, rightCols) = TranslateBranch(select.Rarg, isMerged, null, context);
        var isKnown = !leftCols.Exists(static c => c.IsOpaque) && !rightCols.Exists(static c => c.IsOpaque);
        if (!isKnown || leftCols.Count != rightCols.Count)
        {
            context.Fail(op,
                isKnown
                    ? "The two queries return different numbers of columns."
                    : "The two queries must return the same columns, and SELECT * reads a table whose schema is not known.",
                "List the same number of columns in both queries.");
            return ("SELECT 0", []);
        }

        (leftSql, rightSql, var finalCols) = UnifySetOperationBranches(select, isMerged, leftSql, leftCols, rightSql, rightCols, context);
        var parts = new List<SqlFragment> { WrapBranch(select, select.Larg, leftSql), op, WrapBranch(select, select.Rarg, rightSql) };
        SqliteOrderBy.AppendCompoundOrderAndLimit(select, parts, finalCols, context);
        return (SqlFragment.Join(" ", parts), SqliteExpectedTypes.ApplyExpectedTypes(finalCols, expectedTypes, expectedContext, op, context));
    }

    private static SqlFragment WrapBranch(SelectStmt union, SelectStmt branch, SqlFragment sql) =>
        NeedsSetOpWrapper(branch) || SqliteUnionJoins.NeedsSubquery(union, branch) ? $"SELECT * FROM ({sql})" : sql;

    internal static bool NeedsSetOpWrapper(SelectStmt branch) =>
        branch.Op != SetOperation.SetopNone
        || branch.SortClause.Count > 0
        || branch.LimitCount is not null
        || branch.LimitOffset is not null;

    private static string? MapSetOperator(SelectStmt select) =>
        select.Op switch
        {
            SetOperation.SetopUnion => select.All ? "UNION ALL" : "UNION",
            SetOperation.SetopIntersect when !select.All => "INTERSECT",
            SetOperation.SetopExcept when !select.All => "EXCEPT",
            _ => null,
        };

    private static (SqlFragment LeftSql, SqlFragment RightSql, List<SqliteOutputColumn> FinalCols) UnifySetOperationBranches(
        SelectStmt select,
        bool isMerged,
        SqlFragment leftSql,
        List<SqliteOutputColumn> leftCols,
        SqlFragment rightSql,
        List<SqliteOutputColumn> rightCols,
        SqliteTranslationContext context)
    {
        var unifiedTypes = new SqlValueType[leftCols.Count];
        var retranslateLeft = false;
        var retranslateRight = false;

        for (var i = 0; i < leftCols.Count; i++)
        {
            var lExpr = leftCols[i].Source ?? new TranslatedExpr("x", leftCols[i].Type);
            var rExpr = rightCols[i].Source ?? new TranslatedExpr("y", rightCols[i].Type);
            var (common, _) = SqliteTypeUnifier.Unify([lExpr, rExpr], ConversionContext.Implicit, "set operation", context);
            unifiedTypes[i] = common;
            if (common is not (SqlValueType.Unknown or SqlValueType.Null))
            {
                retranslateLeft |= NeedsBranchRetranslation(leftCols[i], common);
                retranslateRight |= NeedsBranchRetranslation(rightCols[i], common);
            }
        }

        if (retranslateLeft)
            (leftSql, leftCols) = TranslateBranch(select.Larg, isMerged, unifiedTypes, context);
        if (retranslateRight)
            (rightSql, rightCols) = TranslateBranch(select.Rarg, isMerged, unifiedTypes, context);

        return (leftSql, rightSql, leftCols.Zip(rightCols, unifiedTypes).Select(static c => CombineColumn(c.First, c.Second, c.Third)).ToList());
    }

    private static SqliteOutputColumn CombineColumn(SqliteOutputColumn left, SqliteOutputColumn right, SqlValueType type) =>
        new(left.Name, type, Checks: (left.Checks | right.Checks) & (SqlFacts.Refused | SqlFacts.RowCheck));

    private static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateBranch(
        SelectStmt branch,
        bool isMerged,
        IReadOnlyList<SqlValueType>? types,
        SqliteTranslationContext context)
    {
        context.OuterConditions.MergeBranch(isMerged);
        return SqliteSelectTranslator.TranslateWithOutputTypes(branch, context, types, role: SqliteQueryRole.Branch);
    }

    private static bool NeedsBranchRetranslation(SqliteOutputColumn col, SqlValueType targetType) =>
        col.Type != targetType
        || (col.Source?.StringLiteral is not null && !SqliteTypeRules.IsText(targetType))
        || (col.Source?.IsParameter == true && targetType is SqlValueType.Date or SqlValueType.Timestamp or SqlValueType.Timestamptz);
}
