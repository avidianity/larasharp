namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// A generated query. <paramref name="IsReordered"/> tells that PostgreSQL may run its conditions in another order than SQLite, and
/// <paramref name="CanBeRefused"/> that a window function reads a value of another query level that can fail. <paramref name="PostgresError"/> and
/// <paramref name="SqliteError"/> name the documented reason why only that database can raise an error.
/// </summary>
internal sealed record SqlGeneratedCase(string Name, string Sql, bool IsReordered, bool CanBeRefused = false, string? PostgresError = null, string? SqliteError = null);
