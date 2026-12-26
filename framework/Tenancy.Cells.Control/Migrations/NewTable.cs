using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// A table that a pending migration creates, together with its partitions and child tables.
/// Facts about columns, indexes and triggers belong to one of these tables, so they need its name.
/// </summary>
internal sealed class NewTable
{
    private readonly HashSet<(string Table, string Column)> indexed = [];
    private readonly Dictionary<(string Table, string Column), ColumnType> columns = [];
    private readonly Dictionary<string, IReadOnlyList<string>> primaryKeys = new(StringComparer.Ordinal);
    private readonly HashSet<string> identified = new(StringComparer.Ordinal);
    private readonly HashSet<string> audited = new(StringComparer.Ordinal);

    private readonly HashSet<string> partitions = new(StringComparer.Ordinal);

    /// <summary>Whether another role owns one of the tables. PostgreSQL runs the actions of a foreign key with the rights of the owner.</summary>
    internal bool HasOtherOwner { get; set; }

    /// <summary>Whether one of the tables has the history trigger, which fails without an actor.</summary>
    internal bool HasHistory => audited.Count > 0;

    internal void AddHistory(string name) => audited.Add(name);

    /// <summary>Whether every change of this table runs the history trigger.</summary>
    internal bool IsAudited(string name) => audited.Contains(name);

    /// <summary>Notes a partition. An update can move a row out of it.</summary>
    internal void AddPartition(string name) => partitions.Add(name);

    internal bool IsPartition(string name) => partitions.Contains(name);

    internal void AddColumn(string name, string column, ColumnType type) => columns[(name, column)] = type;

    /// <summary>Finds the type of a column that a statement writes out with a known type. A copied or inherited column is not known.</summary>
    internal ColumnType? FindColumn(string name, string column) => columns.GetValueOrDefault((name, column));

    /// <summary>The columns of the primary key, or nothing when they are not known.</summary>
    internal IReadOnlyList<string> PrimaryKey(string name) => primaryKeys.GetValueOrDefault(name, []);

    /// <summary>Whether a primary key that is not deferrable names each row. A publication needs it to publish a delete.</summary>
    internal bool HasIdentity(string name) => identified.Contains(name);

    /// <summary>Notes the index of a primary key or unique constraint.</summary>
    /// <param name="name">The table that has the rule.</param>
    /// <param name="rule">The rule.</param>
    /// <param name="keys">The columns for which it is written.</param>
    /// <param name="isDeferrable">Whether PostgreSQL may check the rule at the end of the transaction.</param>
    internal void AddRule(string name, Constraint rule, IReadOnlyList<string> keys, bool isDeferrable)
    {
        if (rule.Contype is not (ConstrType.ConstrPrimary or ConstrType.ConstrUnique))
            return;
        indexed.UnionWith(keys.Take(1).Select(column => (name, column)));
        if (rule.Contype != ConstrType.ConstrPrimary)
            return;
        primaryKeys[name] = keys;
        if (!isDeferrable)
            identified.Add(name);
    }

    /// <summary>Notes an index that finds rows by the value of its first column.</summary>
    internal void AddIndex(IndexStmt index)
    {
        var first = index.IndexParams[0].IndexElem;
        if (index.AccessMethod is "btree" or "hash" && index.WhereClause is null && index.Relation.Inh && first is { Expr: null, Opclass.Count: 0, Collation.Count: 0 })
            indexed.Add((CreatedNames.Show(index.Relation), first.Name));
    }

    /// <summary>Whether an index starts with the column.</summary>
    internal bool HasIndex(string name, string column) => indexed.Contains((name, column));
}
