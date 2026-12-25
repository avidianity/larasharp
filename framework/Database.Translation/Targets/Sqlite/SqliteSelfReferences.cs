using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Finds <c>SET</c> expressions with a subquery that reads the target table, also through a common table expression.</summary>
internal static class SqliteSelfReferences
{
    internal static bool HasSelfReferencingSubquery(
        IList<Node> targetList,
        string targetTable,
        WithClause? withClause)
    {
        var selfCtes = CollectSelfReferencingCtes(withClause, targetTable);
        foreach (var node in targetList)
        {
            var val = node.ResTarget?.Val;
            if (val is not null && ExpressionHasSelfSubquery(val, targetTable, selfCtes))
                return true;
        }
        return false;
    }

    private static bool ExpressionHasSelfSubquery(Node node, string targetTable, HashSet<string> selfCtes)
    {
        foreach (var subLink in node.Descendants<SubLink>())
        {
            if (SubqueryReadsTarget(subLink.Subselect, targetTable, selfCtes))
                return true;
        }
        return node.SubLink is { } direct && SubqueryReadsTarget(direct.Subselect, targetTable, selfCtes);
    }

    private static bool SubqueryReadsTarget(Node? subselect, string targetTable, HashSet<string> selfCtes)
    {
        if (subselect is null)
            return false;
        foreach (var rv in subselect.Descendants<RangeVar>())
        {
            if (string.Equals(rv.Relname, targetTable, StringComparison.OrdinalIgnoreCase)
                || selfCtes.Contains(rv.Relname))
            {
                return true;
            }
        }
        return false;
    }

    private static HashSet<string> CollectSelfReferencingCtes(WithClause? withClause, string targetTable)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (withClause is null)
            return result;

        var changed = true;
        while (changed)
        {
            changed = false;
            foreach (var cteNode in withClause.Ctes)
            {
                var cte = cteNode.CommonTableExpr;
                if (cte is null || result.Contains(cte.Ctename))
                    continue;
                if (SubqueryReadsTarget(cte.Ctequery, targetTable, result))
                {
                    result.Add(cte.Ctename);
                    changed = true;
                }
            }
        }
        return result;
    }
}
