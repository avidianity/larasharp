namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>How a statement uses the rows of a query, where that decides which columns PostgreSQL computes.</summary>
internal enum SqliteQueryRole
{
    /// <summary>The reader names the columns that it needs.</summary>
    Source,

    /// <summary>The query is a branch of a set operation, and all its columns count as read.</summary>
    Branch,

    /// <summary>The query is the argument of <c>EXISTS</c> in a <c>SELECT</c> statement, so nobody reads its select list.</summary>
    Exists,
}
