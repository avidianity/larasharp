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

    /// <summary>PostgreSQL <c>numeric</c> with an integral value, such as <c>sum(bigint)</c>, stored as an SQLite integer.</summary>
    IntegralNumeric,

    /// <summary>PostgreSQL <c>numeric</c> average of integers, stored as an SQLite real.</summary>
    IntegerAverage,

    /// <summary>Integer combined with an untyped parameter, so the bound .NET type decides the PostgreSQL type.</summary>
    ParameterNumeric,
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
