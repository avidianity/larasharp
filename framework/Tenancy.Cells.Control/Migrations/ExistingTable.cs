namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>A table of the checked database.</summary>
/// <param name="Schema">Its schema.</param>
/// <param name="Name">Its name.</param>
/// <param name="IsVisible">Whether its name without a schema means this table.</param>
/// <param name="IsPartition">Whether it is a partition of another table. An update can move a row out of it.</param>
/// <param name="HasHistory">Whether the history trigger runs for each change of a row, also in every partition. Then each delete already has an actor.</param>
/// <param name="Columns">The type of each column.</param>
internal sealed record ExistingTable(
    string Schema,
    string Name,
    bool IsVisible,
    bool IsPartition,
    bool HasHistory,
    IReadOnlyDictionary<string, ColumnType> Columns) : ExistingName(Schema, Name, IsVisible);
