using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated SQLite table definition with AST-backed constraints in the schema catalog.</summary>
internal sealed class SqliteTableModel(string name)
{
    internal string Name { get; set; } = name;
    internal List<SqliteColumnModel> Columns { get; } = [];
    internal List<SqliteSchemaCatalog.SqliteConstraintModel> TableConstraints { get; } = [];
    internal HashSet<string> ReferencedTables { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<SqliteColumnInfo> DescribeColumns() =>
        Columns.Select(static c => new SqliteColumnInfo(c.Name, c.ValueType)).ToArray();

    internal bool ReferencesTable(string targetTable) => ReferencedTables.Contains(targetTable);

    internal bool HasConstraintName(string name) =>
        TableConstraints.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))
        || Columns.Any(col => HasInlineConstraintName(col, name));

    internal static bool HasInlineConstraintName(SqliteColumnModel col, string name) =>
        string.Equals(col.PrimaryKeyConstraintName, name, StringComparison.OrdinalIgnoreCase)
        || string.Equals(col.UniqueConstraintName, name, StringComparison.OrdinalIgnoreCase)
        || col.InlineConstraints.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    internal void RebuildReferencedTables()
    {
        ReferencedTables.Clear();
        foreach (var c in TableConstraints)
        {
            if (c.Ast.Contype == ConstrType.ConstrForeign && !string.IsNullOrEmpty(c.Ast.Pktable?.Relname))
                ReferencedTables.Add(c.Ast.Pktable.Relname);
        }
        foreach (var col in Columns)
        {
            foreach (var c in col.InlineConstraints)
            {
                if (c.Ast.Contype == ConstrType.ConstrForeign && !string.IsNullOrEmpty(c.Ast.Pktable?.Relname))
                    ReferencedTables.Add(c.Ast.Pktable.Relname);
            }
        }
    }

    internal bool HasForeignKeyToColumn(string parentTable, string columnName) =>
        TableConstraints.Any(c => SqliteAstRewriter.ForeignKeyReferencesParentColumn(c.Ast, parentTable, columnName))
        || Columns.Any(col => col.InlineConstraints.Any(c => SqliteAstRewriter.ForeignKeyReferencesParentColumn(c.Ast, parentTable, columnName)));

    internal void RewriteForeignKeyTable(string oldTable, string newTable)
    {
        foreach (var c in TableConstraints)
            SqliteAstRewriter.RenameTableInConstraint(c.Ast, oldTable, newTable);
        foreach (var col in Columns)
        {
            foreach (var c in col.InlineConstraints)
                SqliteAstRewriter.RenameTableInConstraint(c.Ast, oldTable, newTable);
        }
        if (ReferencedTables.Remove(oldTable))
            ReferencedTables.Add(newTable);
    }

    internal void RewriteForeignKeyParentColumn(string parentTable, string oldColumn, string newColumn)
    {
        foreach (var c in TableConstraints)
            SqliteAstRewriter.RenameParentColumnInForeignKey(c.Ast, parentTable, oldColumn, newColumn);
        foreach (var col in Columns)
        {
            foreach (var c in col.InlineConstraints)
                SqliteAstRewriter.RenameParentColumnInForeignKey(c.Ast, parentTable, oldColumn, newColumn);
        }
    }

    internal void RewriteColumnName(string oldColumn, string newColumn)
    {
        foreach (var col in Columns)
        {
            if (string.Equals(col.Name, oldColumn, StringComparison.OrdinalIgnoreCase))
            {
                col.Name = newColumn;
                col.TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(col.Name, col.ValueType, col.MaxLength);
            }
            if (col.GeneratedExprAst is not null)
                SqliteAstRewriter.RenameColumnInExpression(col.GeneratedExprAst, Name, oldColumn, newColumn);
            foreach (var inline in col.InlineConstraints)
                SqliteAstRewriter.RenameColumnInConstraint(inline.Ast, Name, oldColumn, newColumn);
        }
        foreach (var constraint in TableConstraints)
            SqliteAstRewriter.RenameColumnInConstraint(constraint.Ast, Name, oldColumn, newColumn);
    }

    internal SqliteTableModel Clone()
    {
        var copy = new SqliteTableModel(Name);
        foreach (var col in Columns)
            copy.Columns.Add(col.Clone());
        foreach (var c in TableConstraints)
            copy.TableConstraints.Add(c.Clone());
        copy.ReferencedTables.UnionWith(ReferencedTables);
        return copy;
    }

    internal string RenderCreate(SqliteTranslationContext context, string? overrideName = null, bool ifNotExists = false)
    {
        var scope = context.PushScope();
        try
        {
            scope.AddTable(Name, this);
            var name = SqliteIdentifierHelper.QuoteIdentifier(overrideName ?? Name);
            var exists = ifNotExists ? "IF NOT EXISTS " : string.Empty;
            var entries = new List<string>(Columns.Count + TableConstraints.Count);
            foreach (var col in Columns)
                entries.Add("    " + col.Render(this, context));
            foreach (var constraint in TableConstraints)
                entries.Add("    " + SqliteConstraintTranslator.RenderTableConstraint(constraint, this, context));
            return $"CREATE TABLE {exists}{name} (\n{string.Join(",\n", entries)}\n)";
        }
        finally
        {
            context.PopScope();
        }
    }
}
