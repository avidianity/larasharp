namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Inferred PostgreSQL value type of a column, literal, cast, parameter, or expression.</summary>
internal enum SqlValueType
{
    Unknown,
    Null,
    Boolean,
    SmallInt,
    Integer,
    BigInt,
    Double,
    Numeric,
    DecimalLiteral,
    Text,
    BinaryText,
    Uuid,
    Date,
    Time,
    Timestamp,
    Timestamptz,
    Json,
    Jsonb,
    Bytea,
    Interval,
}
