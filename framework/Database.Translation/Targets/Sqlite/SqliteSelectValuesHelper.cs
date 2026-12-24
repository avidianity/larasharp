using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL set operations and <c>VALUES</c> queries for SQLite.</summary>
internal static class SqliteSelectValuesHelper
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

        (leftSql, rightSql, var finalCols, var reads) = UnifySetOperationBranches(select, isMerged, leftSql, leftCols, rightSql, rightCols, context);
        var parts = new List<SqlFragment> { WrapBranch(select, select.Larg, leftSql), op, WrapBranch(select, select.Rarg, rightSql) + reads };
        SqliteOrderByHelper.AppendCompoundOrderAndLimit(select, parts, finalCols, context);
        return (SqlFragment.Join(" ", parts), ApplyExpectedTypes(finalCols, expectedTypes, expectedContext, op, context));
    }

    private static SqlFragment WrapBranch(SelectStmt union, SelectStmt branch, SqlFragment sql) =>
        NeedsSetOpWrapper(branch) || SqliteUnionJoins.NeedsSubquery(union, branch) ? $"SELECT * FROM ({sql})" : sql;

    internal static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateValues(
        SelectStmt select,
        SqliteTranslationContext context,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext)
    {
        var rows = select.ValuesLists
            .Select(row => row.List.Items.Select(item => SqliteExpressionTranslator.Translate(item, context)).ToArray())
            .ToArray();
        var columnCount = rows[0].Length;
        if (Array.Exists(rows, r => r.Length != columnCount))
        {
            context.Fail("VALUES", "The rows have different numbers of values.", "Give each row the same number of values.");
            return ("SELECT 0", []);
        }

        var outputCols = new List<SqliteOutputColumn>(columnCount);
        for (var c = 0; c < columnCount; c++)
        {
            var (type, converted) = SqliteTypeUnifier.Unify(rows.Select(r => r[c]).ToArray(), ConversionContext.Implicit, "VALUES", context);
            for (var r = 0; r < rows.Length; r++)
                rows[r][c] = converted[r];
            var checks = rows.Aggregate(SqlFacts.None, (facts, row) => facts | (row[c].Sql.Facts & (SqlFacts.RowCheck | SqlFacts.Failure | SqlFacts.Varchar)));
            outputCols.Add(new SqliteOutputColumn($"column{(c + 1).ToString(CultureInfo.InvariantCulture)}", type, Checks: checks));
        }

        var valuesSql = "VALUES " + SqlFragment.Join(", ", rows.Select(static row => SqlFragment.Row(row.Select(static x => x.Sql))));
        var isPlain = select.SortClause.Count == 0 && select.LimitCount is null && select.LimitOffset is null;
        var parts = new List<SqlFragment> { isPlain ? valuesSql : $"SELECT * FROM ({valuesSql})" };
        SqliteOrderByHelper.AppendCompoundOrderAndLimit(select, parts, outputCols, context);
        return (SqlFragment.Join(" ", parts), ApplyExpectedTypes(outputCols, expectedTypes, expectedContext, "VALUES", context));
    }

    internal static bool NeedsSetOpWrapper(SelectStmt branch) =>
        branch.Op != SetOperation.SetopNone
        || branch.SortClause.Count > 0
        || branch.LimitCount is not null
        || branch.LimitOffset is not null;

    /// <summary>Accepts an expected type only when the stored value stays the same, because PostgreSQL converts after it removes duplicates and sorts.</summary>
    private static List<SqliteOutputColumn> ApplyExpectedTypes(
        List<SqliteOutputColumn> columns,
        IReadOnlyList<SqlValueType>? expectedTypes,
        ConversionContext expectedContext,
        string construct,
        SqliteTranslationContext context)
    {
        if (expectedTypes is null)
            return columns;
        SqlFragment placeholder = "value";
        for (var i = 0; i < columns.Count && i < expectedTypes.Count; i++)
        {
            if (expectedTypes[i] == SqlValueType.Unknown)
                continue;
            var converted = SqliteConversionTable.Convert(
                new TranslatedExpr(placeholder, columns[i].Type), expectedTypes[i], expectedContext, $"{construct} output conversion", context);
            context.RejectIf(!ReferenceEquals(converted.Sql, placeholder), $"{construct} output conversion",
                $"PostgreSQL converts column {(i + 1).ToString(CultureInfo.InvariantCulture)} from '{columns[i].Type}' to '{expectedTypes[i]}' after it combines the rows.",
                "Cast the column to the target type in each query.");
            columns[i] = columns[i] with { Type = converted.Type };
        }
        return columns;
    }

    private static string? MapSetOperator(SelectStmt select) =>
        select.Op switch
        {
            SetOperation.SetopUnion => select.All ? "UNION ALL" : "UNION",
            SetOperation.SetopIntersect when !select.All => "INTERSECT",
            SetOperation.SetopExcept when !select.All => "EXCEPT",
            _ => null,
        };

    private static (SqlFragment LeftSql, SqlFragment RightSql, List<SqliteOutputColumn> FinalCols, string Reads) UnifySetOperationBranches(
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
        var canDrop = CanDropColumns(select);

        for (var i = 0; i < leftCols.Count; i++)
        {
            var lExpr = leftCols[i].Source ?? new TranslatedExpr("x", leftCols[i].Type);
            var rExpr = rightCols[i].Source ?? new TranslatedExpr("y", rightCols[i].Type);
            var (common, _) = SqliteTypeUnifier.Unify([lExpr, rExpr], ConversionContext.Implicit, "set operation", context);
            unifiedTypes[i] = common;
            canDrop &= HasType(leftCols[i], common) && HasType(rightCols[i], common);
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

        var (columns, reads) = CombineColumns(leftCols, rightCols, unifiedTypes, canDrop);
        return (leftSql, rightSql, columns, reads);
    }

    /// <summary>Returns whether PostgreSQL drops an unread column in both branches. It does so only for a plain <c>UNION ALL</c> of equal types.</summary>
    private static bool CanDropColumns(SelectStmt select) =>
        select is { Op: SetOperation.SetopUnion, All: true, SortClause.Count: 0, WithClause: null };

    /// <summary>Returns whether PostgreSQL surely gives the column of a branch this type. An untyped <c>null</c> or string literal takes the type of the other branch.</summary>
    private static bool HasType(SqliteOutputColumn column, SqlValueType type) =>
        type != SqlValueType.Unknown
        && (column.Checks & SqlFacts.Varchar) == 0
        && (column.Type == type || column.Type == SqlValueType.Null || column.Source?.StringLiteral is not null);

    /// <summary>Returns the columns of a set operation, and the marks that read the columns of both branches when PostgreSQL computes them all.</summary>
    private static (List<SqliteOutputColumn> Columns, string Reads) CombineColumns(
        List<SqliteOutputColumn> left, List<SqliteOutputColumn> right, SqlValueType[] types, bool canDrop)
    {
        var columns = left.Zip(right, types).Select(static c => CombineColumn(c.First, c.Second, c.Third)).ToList();
        return canDrop
            ? (columns, string.Empty)
            : (columns.ConvertAll(static c => c with { Reads = string.Empty }), string.Concat(columns.Select(static c => c.Reads)));
    }

    private static SqliteOutputColumn CombineColumn(SqliteOutputColumn left, SqliteOutputColumn right, SqlValueType type) =>
        new(left.Name, type, Checks: (left.Checks | right.Checks) & (SqlFacts.Refused | SqlFacts.RowCheck | SqlFacts.Varchar), Reads: left.Reads + right.Reads);

    private static (SqlFragment Sql, List<SqliteOutputColumn> OutputColumns) TranslateBranch(
        SelectStmt branch,
        bool isMerged,
        IReadOnlyList<SqlValueType>? types,
        SqliteTranslationContext context)
    {
        context.OuterConditions.MergeBranch(isMerged);
        return SqliteSelectTranslator.TranslateWithOutputTypes(branch, context, types);
    }

    private static bool NeedsBranchRetranslation(SqliteOutputColumn col, SqlValueType targetType) =>
        col.Type != targetType
        || (col.Source?.StringLiteral is not null && !SqliteTypeRules.IsText(targetType))
        || (col.Source?.IsParameter == true && targetType is SqlValueType.Date or SqlValueType.Timestamp or SqlValueType.Timestamptz);
}
