using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>
/// Knows the types for which an index accepts every value.
/// PostgreSQL also builds an index on an array or a composite type whose parts cannot be compared, and then fails when it compares two rows.
/// </summary>
internal static class IndexableTypes
{
    private static readonly FrozenSet<string> Comparable = BuiltInNames.List(
        "bool int2 int4 int8 float4 float8 numeric money oid char text varchar bpchar name bytea bit varbit uuid jsonb " +
        "date time timetz timestamp timestamptz interval inet cidr macaddr macaddr8 tsvector tsquery " +
        "int4range int8range numrange daterange tsrange tstzrange " +
        "int4multirange int8multirange nummultirange datemultirange tsmultirange tstzmultirange");

    private static readonly FrozenSet<string> Shapes = BuiltInNames.List("point box polygon circle");
    private static readonly FrozenSet<string> ComparableExtensions = BuiltInNames.List("citext hstore ltree");
    private static readonly FrozenSet<string> Texts = BuiltInNames.List("text varchar bpchar name");
    private static readonly FrozenSet<string> ExtensionTexts = BuiltInNames.List("citext");
    private static readonly FrozenSet<string> Areas = BuiltInNames.List("geometry geography");
    private static readonly FrozenSet<string> Vectors = BuiltInNames.List("vector halfvec");

    private static readonly FrozenDictionary<string, Func<ColumnType, bool>> Methods = new Dictionary<string, Func<ColumnType, bool>>(StringComparer.Ordinal)
    {
        ["btree"] = IsComparable,
        ["gin"] = static type => IsComparable(type) && IsPlain(type),
        ["hash"] = IsSingle,
        ["brin"] = IsSingle,
        ["gist"] = IsInSpace,
        ["spgist"] = IsInSpace,
        ["hnsw"] = IsVector,
        ["ivfflat"] = IsVector,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>Whether an index with this method accepts every value of the type.</summary>
    internal static bool CanIndex(ColumnType? type, string method) => type is not null && Methods.TryGetValue(method, out var accepts) && accepts(type);

    /// <summary>Whether the type is no array. PostgreSQL finds out only for a value that it cannot compute the hash of an element.</summary>
    private static bool IsSingle(ColumnType type) => !type.IsArray && IsComparable(type) && IsPlain(type);

    private static bool IsInSpace(ColumnType type) =>
        IsSingle(type) || (!type.IsArray && (Is(type, TypeKind.BuiltIn, Shapes) || Is(type, TypeKind.Extension, Areas)));

    private static bool IsVector(ColumnType type) => !type.IsArray && Is(type, TypeKind.Extension, Vectors);

    /// <summary>Whether two values of the type can always be compared.</summary>
    internal static bool IsComparable(ColumnType type) =>
        type.Kind == TypeKind.Enum || Is(type, TypeKind.BuiltIn, Comparable) || Is(type, TypeKind.Extension, ComparableExtensions);

    /// <summary>Whether a pattern can be compared with the type. In <c>bytea</c>, a pattern can write its escape character in several ways.</summary>
    internal static bool CanMatch(ColumnType? type) =>
        type is { IsArray: false } && IsPlain(type) && (Is(type, TypeKind.BuiltIn, Texts) || Is(type, TypeKind.Extension, ExtensionTexts));

    /// <summary>Whether the collation is deterministic. Without this, a pattern fails before PostgreSQL 18, and some indexes always.</summary>
    private static bool IsPlain(ColumnType type) => type is { Collation: null or { IsDeterministic: true } };

    private static bool Is(ColumnType type, TypeKind kind, FrozenSet<string> names) => type.Kind == kind && names.Contains(type.Name);
}
