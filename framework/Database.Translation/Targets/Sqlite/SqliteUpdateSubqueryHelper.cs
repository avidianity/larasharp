using Google.Protobuf.Collections;
using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Rewrites <c>UPDATE ... SET</c> statements whose expressions contain subqueries reading the target table into snapshot-safe SQLite <c>FROM (SELECT ... rowid ...)</c> updates.</summary>
internal static class SqliteUpdateSubqueryHelper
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

    internal static bool TryTranslateSnapshotUpdate(
        UpdateStmt update,
        SqliteTableModel? tableModel,
        List<SqlFragment> parts,
        SqliteTranslationContext context)
    {
        var targetTable = update.Relation.Relname;
        if (!HasSelfReferencingSubquery(update.TargetList, targetTable, update.WithClause))
            return false;

        if (update.FromClause.Count > 0)
        {
            context.Fail("UPDATE ... FROM with self-referencing SET subquery",
                "SQLite cannot combine UPDATE ... FROM with a SET subquery that reads the target table while preserving PostgreSQL snapshot semantics.",
                "Split the query into a temporary step or write a handwritten SQLite query.");
            return true;
        }

        context.RejectIf(tableModel?.Columns.Exists(static c => SqliteNameComparison.IsImplicitRowId(c.Name)) == true,
            "UPDATE with self-referencing SET subquery",
            $"Table '{targetTable}' has a column with the name of SQLite's row number, which this translation needs.",
            "Rename the column or write a handwritten SQLite query.");

        var usedNames = CollectUsedIdentifiers(update);
        var subAlias = PickFreshAlias("__ls_s", usedNames);
        var keyCol = PickFreshAlias("__ls_k", usedNames);

        var targetAlias = update.Relation.Alias?.Aliasname ?? targetTable;
        var quotedTargetRef = SqliteIdentifierHelper.QuoteIdentifier(targetAlias);
        var quotedSub = SqliteIdentifierHelper.QuoteIdentifier(subAlias);
        var quotedKey = SqliteIdentifierHelper.QuoteIdentifier(keyCol);

        parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");

        // The inner SELECT gives its source the name of the target, so each expression means the same as in the original statement.
        var (setClauses, selectItems) = BuildSnapshotAssignments(update.TargetList, tableModel, quotedSub, usedNames, context);
        var where = SqliteQueryFilters.RenderWhere(update.WhereClause, "WHERE clause", string.Empty, context);
        var whereClause = where is null ? string.Empty : " WHERE " + where;
        SqlFragment innerFrom = $"{SqliteIdentifierHelper.QuoteIdentifier(targetTable)} AS {quotedTargetRef}";
        SqlFragment subQuery = $"SELECT {quotedTargetRef}.rowid AS {quotedKey}, {SqlFragment.Join(", ", selectItems)} FROM {innerFrom}{whereClause}";

        parts.Add($"SET {SqlFragment.Join(", ", setClauses)}");
        parts.Add($"FROM ({subQuery}) AS {quotedSub}");
        parts.Add($"WHERE {quotedSub}.{quotedKey} = {quotedTargetRef}.rowid");

        SqliteReturningAndConflictHelper.AppendReturning(
            update.ReturningClause, targetTable, update.Relation.Alias?.Aliasname, joinConstruct: null, parts, context);
        return true;
    }

    private static (List<SqlFragment> SetClauses, List<SqlFragment> SelectItems) BuildSnapshotAssignments(
        RepeatedField<Node> targetList,
        SqliteTableModel? tableModel,
        string quotedSub,
        HashSet<string> usedNames,
        SqliteTranslationContext context)
    {
        var setClauses = new List<SqlFragment>(targetList.Count);
        var selectItems = new List<SqlFragment>(targetList.Count);
        for (var i = 0; i < targetList.Count; i++)
        {
            var target = targetList[i].ResTarget;
            var valAlias = SqliteIdentifierHelper.QuoteIdentifier(PickFreshAlias($"__ls_v{(i + 1).ToString(CultureInfo.InvariantCulture)}", usedNames));
            selectItems.Add($"({SqliteDmlTranslator.TranslateAssignedValue(target, tableModel, context)}) AS {valAlias}");
            setClauses.Add($"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {quotedSub}.{valAlias}");
        }
        return (setClauses, selectItems);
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

    private static HashSet<string> CollectUsedIdentifiers(UpdateStmt update)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rv in update.Descendants<RangeVar>())
        {
            if (!string.IsNullOrEmpty(rv.Relname))
                used.Add(rv.Relname);
            if (!string.IsNullOrEmpty(rv.Alias?.Aliasname))
                used.Add(rv.Alias.Aliasname);
        }
        foreach (var cte in update.Descendants<CommonTableExpr>())
        {
            if (!string.IsNullOrEmpty(cte.Ctename))
                used.Add(cte.Ctename);
        }
        return used;
    }

    private static string PickFreshAlias(string prefix, HashSet<string> usedNames)
    {
        if (usedNames.Add(prefix))
            return prefix;
        var n = 1;
        while (!usedNames.Add($"{prefix}_{n.ToString(CultureInfo.InvariantCulture)}"))
            n++;
        return $"{prefix}_{n.ToString(CultureInfo.InvariantCulture)}";
    }
}
