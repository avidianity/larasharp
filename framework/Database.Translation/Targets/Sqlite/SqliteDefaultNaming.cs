using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Chooses the default names of constraints and indexes, and marks each name that PostgreSQL could choose differently.</summary>
internal static class SqliteDefaultNaming
{
    /// <summary>A table name up to this length is never cut in a default name.</summary>
    private const int NeverTruncatedLength = 29;

    internal static SqliteObjectName ForConstraint(
        Constraint constraint,
        SqliteObjectKind kind,
        SqliteTableModel table,
        SqliteColumnModel? column,
        SqliteTranslationContext context)
    {
        if (!string.IsNullOrEmpty(constraint.Conname))
            return SqliteObjectName.Certain(constraint.Conname);
        var (label, columns) = constraint.Contype switch
        {
            ConstrType.ConstrPrimary => ("pkey", (string[])[]),
            ConstrType.ConstrUnique => ("key", ReadNames(constraint.Keys, column)),
            ConstrType.ConstrForeign => ("fkey", ReadNames(constraint.FkAttrs, column)),
            _ => ("check", ReadCheckColumns(constraint.RawExpr)),
        };
        return Choose(table.Name, columns, label, kind, context, EnumerateNames(table, column, context.Catalog));
    }

    internal static SqliteObjectName ForIndex(IndexStmt index, SqliteTranslationContext context)
    {
        if (!string.IsNullOrEmpty(index.Idxname))
            return SqliteObjectName.Certain(index.Idxname);
        var table = index.Relation.Relname;
        var columns = index.IndexParams.Select(static p => string.IsNullOrEmpty(p.IndexElem?.Name) ? "expr" : p.IndexElem.Name).ToArray();
        var name = Choose(table, columns, "idx", SqliteObjectKind.Index, context, EnumerateNames(null, null, context.Catalog));
        var hasExpression = index.IndexParams.Any(static p => string.IsNullOrEmpty(p.IndexElem?.Name));
        return hasExpression || columns.Distinct(StringComparer.Ordinal).Count() < columns.Length
            ? new SqliteObjectName(name.Value, IsCertain: false, table.Length <= NeverTruncatedLength ? table + "_" : "", "idx")
            : name;
    }

    /// <summary>Refuses a name that belongs, or may belong, to the index of a constraint or to an unnamed index.</summary>
    internal static void RejectUncertainRelation(string construct, string name, SqliteTranslationContext context)
    {
        var names = EnumerateNames(null, null, context.Catalog).ToArray();
        if (names.Any(n => n.Kind == SqliteObjectKind.Index && n.Name.IsExactly(name)))
            return;
        foreach (var (existing, kind) in names)
        {
            var isConstraintIndex = kind == SqliteObjectKind.Key && existing.IsExactly(name);
            var isUncertain = kind is SqliteObjectKind.Key or SqliteObjectKind.Index && existing.IsPossibly(name);
            if (!isConstraintIndex && !isUncertain)
                continue;
            context.Fail($"{construct} '{name}'",
                isUncertain
                    ? $"PostgreSQL chose the name of an unnamed index or constraint, and it may be '{name}'. The translator cannot be certain."
                    : $"In PostgreSQL '{name}' is the index of a constraint. SQLite has no index with that name.",
                "Name each constraint and index explicitly, and use a different name here.");
            return;
        }
    }

    /// <summary>PostgreSQL merges two keys on the same columns and keeps only one name, so neither name is certain.</summary>
    internal static void MarkDuplicateKeys(SqliteTableModel table)
    {
        var keys = new List<(string Columns, Action MarkUncertain)>();
        foreach (var column in table.Columns)
        {
            if (column.PrimaryKeyConstraintName is { } primary)
                keys.Add((column.Name, () => column.PrimaryKeyConstraintName = Demote(primary)));
            if (column.UniqueConstraintName is { } unique)
                keys.Add((column.Name, () => column.UniqueConstraintName = Demote(unique)));
        }
        foreach (var constraint in table.TableConstraints.Where(static c => c.Kind == SqliteObjectKind.Key))
            keys.Add((string.Join('\0', constraint.Ast.Keys.Select(static k => k.String.Sval)), () => constraint.Name = Demote(constraint.Name!)));

        foreach (var (_, markUncertain) in keys.GroupBy(static k => k.Columns, StringComparer.Ordinal).Where(static g => g.Count() > 1).SelectMany(static g => g))
            markUncertain();
    }

    private static SqliteObjectName Demote(SqliteObjectName name) => name with { IsCertain = false };

    private static SqliteObjectName Choose(
        string table,
        string[] columns,
        string label,
        SqliteObjectKind kind,
        SqliteTranslationContext context,
        IEnumerable<(SqliteObjectName Name, SqliteObjectKind Kind)> existing)
    {
        var taken = existing.ToArray();
        var columnPart = columns.Length == 0 ? null : string.Join('_', columns);
        var stem = columnPart is null ? $"{table}_" : $"{table}_{columnPart}_";
        var baseName = SqlitePostgresNaming.MakeObjectName(table, columnPart, label);
        var isTruncated = !string.Equals(baseName, stem + label, StringComparison.Ordinal);
        var isCertain = (!isTruncated || System.Text.Ascii.IsValid(stem)) && !context.Catalog.MayHaveUnknownName(stem, table);

        var candidate = baseName;
        for (var number = 1; ; number++)
        {
            isCertain &= !taken.Any(t => t.Name.IsPossibly(candidate));
            var users = taken.Where(t => string.Equals(t.Name.Value, candidate, StringComparison.Ordinal)).ToArray();
            if (users.Length == 0)
                break;
            isCertain &= !context.ReordersConstraints && users.All(u => u.Kind == kind);
            candidate = SqlitePostgresNaming.MakeObjectName(table, columnPart, label + number.ToString(CultureInfo.InvariantCulture));
        }
        return isCertain ? SqliteObjectName.Certain(candidate) : new SqliteObjectName(candidate, IsCertain: false, isTruncated ? "" : stem, label);
    }

    private static IEnumerable<(SqliteObjectName Name, SqliteObjectKind Kind)> EnumerateNames(
        SqliteTableModel? table,
        SqliteColumnModel? column,
        SqliteSchemaCatalog catalog)
    {
        var names = catalog.EnumerateNames(except: table);
        if (table is not null)
            names = names.Concat(table.EnumerateNames());
        return column is null ? names : names.Concat(column.EnumerateNames());
    }

    private static string[] ReadNames(IList<Node> keys, SqliteColumnModel? column) =>
        column is not null ? [column.Name] : keys.Select(static k => k.String.Sval).ToArray();

    /// <summary>PostgreSQL uses the column name only when the expression reads exactly one column.</summary>
    private static string[] ReadCheckColumns(Node? expression)
    {
        if (expression is null)
            return [];
        var columns = expression.Descendants<ColumnRef>()
            .Concat(expression.ColumnRef is { } root ? [root] : [])
            .Select(static c => c.Fields[^1].String?.Sval ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return columns.Length == 1 ? columns : [];
    }
}
