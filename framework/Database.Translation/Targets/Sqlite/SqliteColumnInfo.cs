namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Describes one column of a relation. A <see langword="null"/> name stands for an unknown number of columns of a relation whose schema is not known. The facts tell whether reading the column can run a check, and a reader of such a column writes <paramref name="Reads"/> after its name.</summary>
internal readonly record struct SqliteColumnInfo(string? Name, SqlValueType Type, SqlFacts Facts = SqlFacts.None, string Reads = "")
{
    internal static readonly IReadOnlyList<SqliteColumnInfo> UnknownSchema = [new(null, SqlValueType.Unknown)];

    internal bool IsOpaque => Name is null;
}
