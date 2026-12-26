using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Tenancy.Migrations;

/// <summary>Knows the types that cannot hide a default or a check. The parser cannot tell a domain from another type.</summary>
internal static class ColumnTypes
{
    private static readonly FrozenSet<string> BuiltIn = BuiltInNames.List(
        "bool int2 int4 int8 float4 float8 numeric money oid text varchar bpchar name bytea bit varbit uuid json jsonb jsonpath xml " +
        "date time timetz timestamp timestamptz interval inet cidr macaddr macaddr8 tsvector tsquery point line lseg box path polygon circle " +
        "int4range int8range numrange daterange tsrange tstzrange " +
        "int4multirange int8multirange nummultirange datemultirange tsmultirange tstzmultirange");

    private static readonly FrozenSet<string> Moments = BuiltInNames.List("date time timetz timestamp timestamptz");
    private static readonly FrozenSet<string> Serial = BuiltInNames.List("smallserial serial bigserial serial2 serial4 serial8");

    internal static bool IsKnown(TypeName type, CreatedNames created) =>
        !IsSerial(type) && (BuiltInNames.IsIn(type.Names, BuiltIn) || created.IsPlain(type));

    /// <summary>Whether a column gets a sequence and is not null. PostgreSQL reads these names this way also when a real type has the same name.</summary>
    internal static bool IsSerial(TypeName type) => type.Names.Count == 1 && Serial.Contains(type.Names[0].String.Sval);

    /// <summary>The name of a built-in type in the catalog, or null for any other type.</summary>
    internal static string? FindBuiltIn(TypeName type) => type.Names[^1].String.Sval switch
    {
        "smallserial" or "serial2" when IsSerial(type) => "int2",
        "serial" or "serial4" when IsSerial(type) => "int4",
        "bigserial" or "serial8" when IsSerial(type) => "int8",
        var name when BuiltInNames.IsIn(type.Names, BuiltIn) => name,
        _ => null,
    };

    /// <summary>Whether a value of this type is a date or time.</summary>
    internal static bool IsMoment(TypeName type) => type.ArrayBounds.Count == 0 && BuiltInNames.IsIn(type.Names, Moments);
}
