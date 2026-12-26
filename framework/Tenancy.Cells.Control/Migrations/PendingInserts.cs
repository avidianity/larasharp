using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Knows which pending migrations insert rows, and which new tables these inserts can use.</summary>
internal sealed class PendingInserts
{
    private readonly List<(string Migration, string Table)> inserts = [];
    private readonly Dictionary<string, HashSet<string>> named = new(StringComparer.Ordinal);

    /// <summary>The migrations that insert rows into any table.</summary>
    internal IReadOnlyList<string> Migrations => [.. inserts.Select(static insert => insert.Migration).Distinct()];

    /// <summary>Notes the statements of a migration.</summary>
    internal void Add(string migration, ParseResult sql)
    {
        inserts.AddRange(sql.Descendants<InsertStmt>().Select(insert => (migration, CreatedNames.Show(insert.Relation))));
        foreach (var table in sql.Descendants<CreateStmt>())
        {
            AddNamed(table.Relation, table.Descendants<RangeVar>());
            foreach (var parent in table.InhRelations)
                AddNamed(parent.RangeVar, [table.Relation]);
        }

        foreach (var table in sql.Descendants<AlterTableStmt>())
            AddNamed(table.Relation, table.Descendants<RangeVar>());
    }

    private void AddNamed(RangeVar table, IEnumerable<RangeVar> others)
    {
        var name = CreatedNames.Show(table);
        if (!named.TryGetValue(name, out var known))
            named[name] = known = new(StringComparer.Ordinal);
        known.UnionWith(others.Select(CreatedNames.Show));
    }

    /// <summary>
    /// Finds the migrations with an insert that can use the table.
    /// An insert uses its own table, and every table that the statements of a used table name: the target of a foreign key, a copied table and a parent.
    /// It also uses the partitions of a table, because PostgreSQL puts the rows there.
    /// </summary>
    internal IReadOnlyList<string> FindFor(RangeVar table) =>
        [.. inserts.Where(insert => FindUsed(insert.Table).Contains(CreatedNames.Show(table))).Select(static insert => insert.Migration).Distinct()];

    private HashSet<string> FindUsed(string table)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<string>([table]);
        while (open.TryPop(out var next))
        {
            if (!used.Add(next) || !named.TryGetValue(next, out var others))
                continue;
            foreach (var other in others)
                open.Push(other);
        }

        return used;
    }
}
