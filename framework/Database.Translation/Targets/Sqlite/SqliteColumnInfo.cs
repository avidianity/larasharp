namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Describes one column of a relation. A <see langword="null"/> name stands for an unknown number of columns of a relation whose schema is not known.</summary>
internal readonly record struct SqliteColumnInfo(string? Name, SqlValueType Type)
{
    internal static readonly IReadOnlyList<SqliteColumnInfo> UnknownSchema = [new(null, SqlValueType.Unknown)];

    internal bool IsOpaque => Name is null;
}
