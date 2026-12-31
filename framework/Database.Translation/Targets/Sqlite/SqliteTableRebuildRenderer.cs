using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Renders the statements that create a table again, copy its rows and restore its indexes.</summary>
internal static class SqliteTableRebuildRenderer
{
    internal static string Render(
        SqliteTableModel table,
        IReadOnlyList<string> preservedColumns,
        IReadOnlyDictionary<string, string?> addedColumnDefaults,
        SqliteTranslationContext context)
    {
        var tempName = $"__larasharp_rebuild_{table.Name}";
        var quotedTemp = SqliteQuoting.QuoteIdentifier(tempName);
        var quotedTable = SqliteQuoting.QuoteIdentifier(table.Name);

        var builder = new StringBuilder();
        builder.Append(table.RenderCreate(context, tempName, ifNotExists: false));
        builder.Append(";\n");

        AppendBackfillInsert(builder, table, preservedColumns, addedColumnDefaults, quotedTemp, quotedTable);

        var preservedSet = new HashSet<string>(preservedColumns, StringComparer.OrdinalIgnoreCase);
        if (table.Columns.Any(col => col.IsAutoIncrement && preservedSet.Contains(col.Name)))
        {
            var litTemp = SqliteQuoting.QuoteStringLiteral(tempName);
            var litTable = SqliteQuoting.QuoteStringLiteral(table.Name);
            builder.Append(CultureInfo.InvariantCulture, $"DELETE FROM sqlite_sequence WHERE name = {litTemp};\n");
            builder.Append(CultureInfo.InvariantCulture,
                $"INSERT INTO sqlite_sequence (name, seq) SELECT {litTemp}, seq FROM sqlite_sequence WHERE name = {litTable};\n");
        }

        builder.Append(CultureInfo.InvariantCulture, $"DROP TABLE {quotedTable};\n");
        builder.Append(CultureInfo.InvariantCulture, $"ALTER TABLE {quotedTemp} RENAME TO {quotedTable};");

        foreach (var index in context.Catalog.Indexes.ForTable(table.Name))
        {
            builder.Append('\n');
            builder.Append(SqliteIndexAndViewTranslator.RenderIndexModel(index, table, context));
            builder.Append(';');
        }

        return builder.ToString();
    }

    private static void AppendBackfillInsert(
        StringBuilder builder,
        SqliteTableModel table,
        IReadOnlyList<string> preservedColumns,
        IReadOnlyDictionary<string, string?> addedColumnDefaults,
        string quotedTemp,
        string quotedTable)
    {
        var insertColumns = new List<string>(preservedColumns.Count);
        var selectExpressions = new List<string>(preservedColumns.Count);
        foreach (var name in preservedColumns)
        {
            var quoted = SqliteQuoting.QuoteIdentifier(name);
            insertColumns.Add(quoted);
            selectExpressions.Add(quoted);
        }

        AppendAddedBackfillColumns(table, addedColumnDefaults, insertColumns, selectExpressions);

        if (insertColumns.Count > 0)
        {
            builder.Append(CultureInfo.InvariantCulture,
                $"INSERT INTO {quotedTemp} ({string.Join(", ", insertColumns)}) SELECT {string.Join(", ", selectExpressions)} FROM {quotedTable};\n");
        }
    }

    private static void AppendAddedBackfillColumns(
        SqliteTableModel table,
        IReadOnlyDictionary<string, string?> addedColumnDefaults,
        List<string> insertColumns,
        List<string> selectExpressions)
    {
        foreach (var col in table.Columns)
        {
            if (col.GeneratedExprAst is null
                && addedColumnDefaults.TryGetValue(col.Name, out var addDefault)
                && !string.Equals(addDefault, col.DefaultExpression, StringComparison.Ordinal))
            {
                insertColumns.Add(SqliteQuoting.QuoteIdentifier(col.Name));
                selectExpressions.Add(addDefault ?? "NULL");
            }
        }

        if (insertColumns.Count == 0
            && table.Columns.FirstOrDefault(static col => col.GeneratedExprAst is null) is { } fallback)
        {
            insertColumns.Add(SqliteQuoting.QuoteIdentifier(fallback.Name));
            selectExpressions.Add(addedColumnDefaults.GetValueOrDefault(fallback.Name) ?? "NULL");
        }
    }
}
