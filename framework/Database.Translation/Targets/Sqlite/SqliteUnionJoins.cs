using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>
/// Finds the branches for which SQLite 3.53.4 returns wrong rows. When a branch of <c>UNION ALL</c> has a right or full join, SQLite can
/// lose the filter of the other branch, or treat it as a join condition. A subquery around the join prevents both.
/// </summary>
internal static class SqliteUnionJoins
{
    internal static bool NeedsSubquery(SelectStmt union, SelectStmt branch) =>
        union is { Op: SetOperation.SetopUnion, All: true } && branch.FromClause.Any(SqliteJoinTranslator.ContainsRightOrFullJoin);
}
