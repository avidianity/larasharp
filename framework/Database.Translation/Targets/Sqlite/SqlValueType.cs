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

    /// <summary>Exact <c>numeric</c> with at most this many decimals and 15 digits, stored as the nearest double. See <see cref="SqliteScaledNumeric"/>.</summary>
    NumericScale0,
    NumericScale1,
    NumericScale2,
    NumericScale3,
    NumericScale4,
    NumericScale5,
    NumericScale6,
    NumericScale7,
    NumericScale8,
    NumericScale9,
    NumericScale10,
    NumericScale11,
    NumericScale12,
    NumericScale13,
    NumericScale14,
    NumericScale15,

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
