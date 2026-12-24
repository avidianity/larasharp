namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>A translated SQLite expression paired with its inferred PostgreSQL type and optional literal metadata. <c>Conjuncts</c> holds the parts of a condition that must all be true.</summary>
internal readonly record struct TranslatedExpr(
    SqlFragment Sql,
    SqlValueType Type,
    string? StringLiteral = null,
    long? IntLiteral = null,
    bool IsParameter = false,
    bool IsNegativeLiteral = false,
    bool IsSimpleRepeatable = false,
    SqlFragment? UnguardedSql = null,
    SqlFragment? UnitsSql = null,
    SqlFragment? RangeCheckSql = null,
    SqlFragment? NotNullSql = null,
    IReadOnlyList<SqlFragment>? Conjuncts = null)
{
    /// <summary>Gets whether the expression computes a number from parameters and integers only, so that its bound value decides the type.</summary>
    internal bool IsParameterArithmetic => Type == SqlValueType.ParameterNumeric && Sql.IsConstant;

    /// <summary>Gets the result for an expression with a reported problem.</summary>
    internal static TranslatedExpr Refused { get; } = new(SqlFragment.Null.WithFacts(SqlFacts.Refused), SqlValueType.Unknown);
}
