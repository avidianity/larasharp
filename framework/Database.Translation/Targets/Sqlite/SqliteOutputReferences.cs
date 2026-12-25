using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Resolves <c>ORDER BY</c>, <c>GROUP BY</c> and <c>DISTINCT ON</c> items as PostgreSQL does: an output name or position first, then an expression.</summary>
internal static class SqliteOutputReferences
{
    /// <summary>Returns the expression that an item refers to, with each output name or position replaced by the expression behind it.</summary>
    internal static TranslatedExpr ResolveToExpression(
        Node node,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context) =>
        FindOutputColumn(node, outputCols, clause, context) is { } index && outputCols[index].Source is { } source
            ? source
            : SqliteExpressionTranslator.Translate(node, context);

    internal static SqlFragment TranslateGroupItem(Node node, IReadOnlyList<SqliteOutputColumn> outputCols, SqliteTranslationContext context)
    {
        var isLocalColumn = BareColumnName(node) is { } name && context.Scope.HasLocalColumn(name);
        if (isLocalColumn || FindOutputColumn(node, outputCols, "GROUP BY", context) is not { } index)
            return SqliteExpressionTranslator.Translate(node, context).Sql;
        return outputCols[index] is { Source: { } source, IsConverted: true }
            ? source.Sql
            : FormatOutputReference(node, index, outputCols, "GROUP BY", context);
    }

    internal static int? FindOutputColumn(
        Node node,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context)
    {
        if (node.AConst is { ValCase: A_Const.ValOneofCase.Ival } position)
            return FindPosition(position.Ival.Ival, outputCols, clause, context);
        if (BareColumnName(node) is not { } name)
            return null;
        var matches = Enumerable.Range(0, outputCols.Count)
            .Where(i => string.Equals(outputCols[i].Name, name, StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
            return null;
        context.RejectIf(matches.Select(i => outputCols[i].Source?.Sql.Text).Distinct(StringComparer.Ordinal).Count() > 1, $"{clause} '{name}'",
            $"More than one output column has the name '{name}', and PostgreSQL rejects the ambiguous name.",
            "Use the position of the column, or give each column its own name with AS.");
        return matches[0];
    }

    internal static SqlFragment FormatOutputReference(
        Node node,
        int index,
        IReadOnlyList<SqliteOutputColumn> outputCols,
        string clause,
        SqliteTranslationContext context)
    {
        var sameName = outputCols.Count(c => string.Equals(c.Name, outputCols[index].Name, StringComparison.OrdinalIgnoreCase));
        if (BareColumnName(node) is { } name && sameName == 1)
            return SqliteQuoting.QuoteIdentifier(name) + outputCols[index].Reads;
        return FindPosition(index + 1, outputCols, clause, context) is null
            ? "NULL"
            : (index + 1).ToString(CultureInfo.InvariantCulture) + outputCols[index].Reads;
    }

    internal static string? BareColumnName(Node node) =>
        node.ColumnRef is { Fields.Count: 1 } column ? column.Fields[0].String?.Sval : null;

    private static int? FindPosition(int position, IReadOnlyList<SqliteOutputColumn> outputCols, string clause, SqliteTranslationContext context)
    {
        if (position >= 1 && position <= outputCols.Count && !outputCols.Take(position).Any(static c => c.IsOpaque))
            return position - 1;
        context.Fail($"{clause} position {position.ToString(CultureInfo.InvariantCulture)}",
            outputCols.Any(static c => c.IsOpaque)
                ? "The position counts the columns behind '*', and the schema of that table is not known."
                : $"The select list has {outputCols.Count.ToString(CultureInfo.InvariantCulture)} columns.",
            "List the columns explicitly, or use the column name.");
        return null;
    }
}
