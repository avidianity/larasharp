namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// A generated query. <paramref name="IsReordered"/> tells that PostgreSQL may run its conditions in another order than SQLite, and
/// <paramref name="CanBeRefused"/> that a window function reads a value of another query level that can fail.
/// </summary>
internal sealed record SqlGeneratedCase(string Name, string Sql, bool IsReordered, bool CanBeRefused = false);
