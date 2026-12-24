using System.Globalization;
using System.Text;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Renders the statements that create a table again, copy its rows and restore its indexes.</summary>
internal static class SqliteTableRebuildRenderer
{
    internal static string Render(SqliteTableModel table, IReadOnlyList<string> preservedColumns, SqliteTranslationContext context)
    {
        var tempName = $"__larasharp_rebuild_{table.Name}";
        var quotedTemp = SqliteIdentifierHelper.QuoteIdentifier(tempName);
        var quotedTable = SqliteIdentifierHelper.QuoteIdentifier(table.Name);

        var builder = new StringBuilder();
        builder.Append(table.RenderCreate(context, tempName, ifNotExists: false));
        builder.Append(";\n");

        if (preservedColumns.Count > 0)
        {
            var cols = string.Join(", ", preservedColumns.Select(SqliteIdentifierHelper.QuoteIdentifier));
            builder.Append(CultureInfo.InvariantCulture, $"INSERT INTO {quotedTemp} ({cols}) SELECT {cols} FROM {quotedTable};\n");
        }

        if (table.Columns.Any(static c => c.IsAutoIncrement))
        {
            var litTemp = SqliteIdentifierHelper.QuoteStringLiteral(tempName);
            var litTable = SqliteIdentifierHelper.QuoteStringLiteral(table.Name);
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
}
