using PgSqlParser;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>A foreign key of a new table.</summary>
/// <param name="Child">The new table.</param>
/// <param name="ChildName">The name of the new table, or of the partition or child table that has the key.</param>
/// <param name="Columns">The columns of the new table.</param>
/// <param name="Created">The table that the key refers to, when a pending migration creates it.</param>
/// <param name="IsParentNew">Whether the old version does not know the table that the key refers to.</param>
/// <param name="Existing">The table that the key refers to, when the database has it.</param>
/// <param name="Rule">The key as written.</param>
/// <param name="Place">The statement that adds the key.</param>
internal sealed record ForeignKey(
    NewTable Child,
    string ChildName,
    IReadOnlyList<string> Columns,
    NewTable? Created,
    bool IsParentNew,
    ExistingTable? Existing,
    Constraint Rule,
    Place Place)
{
    /// <summary>The table that the key refers to, or null when the old version may use that table.</summary>
    internal NewTable? Parent => IsParentNew ? Created : null;

    internal string ParentName => CreatedNames.Show(Rule.Pktable);

    /// <summary>Whether it is sure which table the key refers to.</summary>
    internal bool IsParentSure => Created is not null || Existing is not null;

    /// <summary>Whether each delete from the table that the key refers to already needs an actor.</summary>
    internal bool IsParentAudited => Created?.IsAudited(ParentName) ?? Existing?.HasHistory ?? false;

    /// <summary>Whether the table that the key refers to is a partition.</summary>
    internal bool IsParentPartition => Created?.IsPartition(ParentName) ?? Existing is { IsPartition: true };

    internal bool Cascades => Rule.FkDelAction == "c";

    /// <summary>Whether the key has exactly the form <c>references table (id) on delete cascade</c>.</summary>
    internal bool IsSimple =>
        Cascades &&
        Rule.FkUpdAction == "a" &&
        Rule.FkMatchtype == "s" &&
        Rule.PkAttrs.Count == 1 &&
        Rule.PkAttrs[0].String.Sval == "id";

    /// <summary>Whether an index starts with a column of the key.</summary>
    internal bool HasIndex => Columns.Any(column => Child.HasIndex(ChildName, column));

    /// <summary>Whether the columns to which the key refers are known. Without a written column, they are unknown when an index or a copy gives the other table its primary key.</summary>
    internal bool HasKnownParentColumns => ParentColumns.Count > 0;

    /// <summary>Whether PostgreSQL can use such an index, because both columns surely have the same type.</summary>
    internal bool HasUsableIndex => Columns.Zip(ParentColumns).Any(pair =>
        Child.HasIndex(ChildName, pair.First) &&
        Child.FindColumn(ChildName, pair.First) is { } type &&
        type == FindParentColumn(pair.Second));

    private IReadOnlyList<string> ParentColumns =>
        Rule.PkAttrs.Count > 0 ? [.. Rule.PkAttrs.Select(static name => name.String.Sval)] : Created?.PrimaryKey(ParentName) ?? [];

    private ColumnType? FindParentColumn(string column) =>
        Created is null ? Existing?.Columns.GetValueOrDefault(column) : Created.FindColumn(ParentName, column);
}
