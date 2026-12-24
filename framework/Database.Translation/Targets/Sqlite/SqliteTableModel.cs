using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Represents a translated SQLite table definition with AST-backed constraints in the schema catalog.</summary>
internal sealed class SqliteTableModel(string name)
{
    internal string Name { get; set; } = name;
    internal List<SqliteColumnModel> Columns { get; } = [];
    internal List<SqliteConstraintModel> TableConstraints { get; } = [];
    internal HashSet<string> ReferencedTables { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal IReadOnlyList<SqliteColumnInfo> DescribeColumns() =>
        Columns.Select(static c => new SqliteColumnInfo(c.Name, c.ValueType, c.IsVarchar ? SqlFacts.Varchar : SqlFacts.None)).ToArray();

    internal bool ReferencesTable(string targetTable) => ReferencedTables.Contains(targetTable);

    internal IEnumerable<(SqliteObjectName Name, SqliteObjectKind Kind)> EnumerateNames() =>
        TableConstraints.Where(static c => c.Name is not null).Select(static c => (c.Name!, c.Kind))
            .Concat(Columns.SelectMany(static c => c.EnumerateNames()));

    internal bool HasConstraint(string constraintName) =>
        EnumerateNames().Any(n => n.Name.IsExactly(constraintName)) || HasUncertainConstraint(constraintName);

    /// <summary>
    /// Whether the name may belong to a constraint, but the translator cannot be certain. PostgreSQL 18 and later also name each
    /// <c>NOT NULL</c> constraint.
    /// </summary>
    internal bool HasUncertainConstraint(string constraintName) =>
        EnumerateNames().Any(n => n.Name.IsPossibly(constraintName))
        || Columns.Exists(c => string.Equals(c.NotNullConstraintName, constraintName, StringComparison.Ordinal))
        || (Columns.Exists(static c => c.IsNotNull || c.IsPrimaryKey)
            && constraintName.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9').EndsWith("_not_null", StringComparison.Ordinal));

    /// <summary>Finds a column by its exact name, and refuses a name that differs only by case.</summary>
    internal SqliteColumnModel? FindColumn(string columnName, SqliteTranslationContext context)
    {
        var column = Columns.Find(c => string.Equals(c.Name, columnName, StringComparison.OrdinalIgnoreCase));
        return SqliteNameComparison.RejectCaseVariant("column", columnName, column?.Name, context) ? null : column;
    }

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

    internal IEnumerable<Constraint> ForeignKeysTo(string parentTable) =>
        TableConstraints.Concat(Columns.SelectMany(static c => c.InlineConstraints))
            .Select(static c => c.Ast)
            .Where(c => c.Contype == ConstrType.ConstrForeign && string.Equals(c.Pktable.Relname, parentTable, StringComparison.OrdinalIgnoreCase));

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
                col.TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(col.Name, col.ValueType, col.SizeLimit);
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
