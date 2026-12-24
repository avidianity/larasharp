namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Describes one output column of a translated query. <paramref name="Source"/> is the expression before any conversion to an expected type, and a guarded column can raise an error on purpose.</summary>
internal sealed record SqliteOutputColumn(string? Name, SqlValueType Type, TranslatedExpr? Source = null, bool IsConverted = false, bool IsGuarded = false)
{
    /// <summary>Gets the marker for the unknown number of columns behind <c>*</c> on a relation whose schema is not known.</summary>
    internal static readonly SqliteOutputColumn Opaque = new(null, SqlValueType.Unknown);

    internal bool IsOpaque => Name is null;

    internal SqlValueType SortType => Source?.Type ?? Type;
}
