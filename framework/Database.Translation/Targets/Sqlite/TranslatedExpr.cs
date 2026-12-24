namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>A translated SQLite expression paired with its inferred PostgreSQL type and optional literal metadata. <c>Conjuncts</c> holds the parts of a condition that must all be true.</summary>
internal readonly record struct TranslatedExpr(
    string Sql,
    SqlValueType Type,
    string? StringLiteral = null,
    long? IntLiteral = null,
    bool IsParameter = false,
    bool IsNegativeLiteral = false,
    bool IsSimpleRepeatable = false,
    string? UnguardedSql = null,
    string? UnitsSql = null,
    string? RangeCheckSql = null,
    string? NotNullSql = null,
    IReadOnlyList<string>? Conjuncts = null);
