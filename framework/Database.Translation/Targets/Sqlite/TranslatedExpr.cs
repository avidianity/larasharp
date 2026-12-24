namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>A translated SQLite expression paired with its inferred PostgreSQL type and optional literal metadata.</summary>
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
    string? RangeCheckSql = null);
