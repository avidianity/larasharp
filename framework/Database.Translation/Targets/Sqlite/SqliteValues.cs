using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>VALUES</c> queries for SQLite.</summary>
internal static class SqliteValues
{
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
            var checks = rows.Aggregate(SqlFacts.None, (facts, row) => facts | (row[c].Sql.Facts & (SqlFacts.RowCheck | SqlFacts.Failure)));
            outputCols.Add(new SqliteOutputColumn($"column{(c + 1).ToString(CultureInfo.InvariantCulture)}", type, Checks: checks));
        }

        var valuesSql = "VALUES " + SqlFragment.Join(", ", rows.Select(static row => SqlFragment.Row(row.Select(static x => x.Sql))));
        var isPlain = select.SortClause.Count == 0 && select.LimitCount is null && select.LimitOffset is null;
        var parts = new List<SqlFragment> { isPlain ? valuesSql : $"SELECT * FROM ({valuesSql})" };
        SqliteOrderBy.AppendCompoundOrderAndLimit(select, parts, outputCols, context);
        return (SqlFragment.Join(" ", parts), SqliteExpectedTypes.ApplyExpectedTypes(outputCols, expectedTypes, expectedContext, "VALUES", context));
    }
}
