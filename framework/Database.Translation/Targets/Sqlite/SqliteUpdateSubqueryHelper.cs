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
        List<string> parts,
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

        var usedNames = CollectUsedIdentifiers(update);
        var innerAlias = PickFreshAlias("__ls_y", usedNames);
        var subAlias = PickFreshAlias("__ls_s", usedNames);
        var keyCol = PickFreshAlias("__ls_k", usedNames);

        var targetAlias = update.Relation.Alias?.Aliasname ?? targetTable;
        var quotedTargetRef = SqliteIdentifierHelper.QuoteIdentifier(targetAlias);
        var quotedInner = SqliteIdentifierHelper.QuoteIdentifier(innerAlias);
        var quotedSub = SqliteIdentifierHelper.QuoteIdentifier(subAlias);
        var quotedKey = SqliteIdentifierHelper.QuoteIdentifier(keyCol);

        parts.Add($"UPDATE {SqliteIdentifierHelper.TranslateRangeVar(update.Relation, context)}");

        var (setClauses, selectItems) = BuildSnapshotAssignments(
            update.TargetList, tableModel, targetTable, targetAlias, innerAlias, subAlias, usedNames, context);

        var whereClause = BuildSnapshotWhere(update.WhereClause, tableModel, targetTable, targetAlias, innerAlias, context);
        var innerFrom = $"{SqliteIdentifierHelper.QuoteIdentifier(targetTable)} AS {quotedInner}";
        var subQuery = $"SELECT {quotedInner}.rowid AS {quotedKey}, {string.Join(", ", selectItems)} FROM {innerFrom}{whereClause}";

        parts.Add($"SET {string.Join(", ", setClauses)}");
        parts.Add($"FROM ({subQuery}) AS {quotedSub}");
        parts.Add($"WHERE {quotedSub}.{quotedKey} = {quotedTargetRef}.rowid");

        SqliteReturningAndConflictHelper.AppendReturning(
            update.ReturningClause, targetTable, update.Relation.Alias?.Aliasname, hasFromClause: false, parts, context);
        return true;
    }

    private static (List<string> SetClauses, List<string> SelectItems) BuildSnapshotAssignments(
        RepeatedField<Node> targetList,
        SqliteTableModel? tableModel,
        string targetTable,
        string targetAlias,
        string innerAlias,
        string subAlias,
        HashSet<string> usedNames,
        SqliteTranslationContext context)
    {
        var setClauses = new List<string>(targetList.Count);
        var selectItems = new List<string>(targetList.Count);
        var quotedSub = SqliteIdentifierHelper.QuoteIdentifier(subAlias);

        var scope = context.PushScope();
        try
        {
            if (tableModel is not null)
                scope.AddTable(innerAlias, tableModel);

            for (var i = 0; i < targetList.Count; i++)
            {
                var target = targetList[i].ResTarget;
                SqliteFieldGuard.Verify(target, context);
                context.RejectIf(target.Indirection.Count > 0, "column indirection",
                    "Array or composite field assignment in UPDATE is not supported in SQLite.",
                    "Assign whole column values.");

                var valAlias = PickFreshAlias($"__ls_v{(i + 1).ToString(CultureInfo.InvariantCulture)}", usedNames);
                var clonedVal = target.Val.Clone();
                RewriteTargetRefs(clonedVal, tableModel, targetTable, targetAlias, innerAlias, insideSubquery: false);

                var col = tableModel?.Columns.FirstOrDefault(c => string.Equals(c.Name, target.Name, StringComparison.OrdinalIgnoreCase));
                var expr = SqliteExpressionTranslator.Translate(clonedVal, context);
                var coercedSql = SqliteDmlTranslator.CoerceAssignedValue(expr, col, $"assignment to '{target.Name}'", context);

                selectItems.Add($"({coercedSql}) AS {SqliteIdentifierHelper.QuoteIdentifier(valAlias)}");
                setClauses.Add($"{SqliteIdentifierHelper.QuoteIdentifier(target.Name)} = {quotedSub}.{SqliteIdentifierHelper.QuoteIdentifier(valAlias)}");
            }
        }
        finally
        {
            context.PopScope();
        }

        return (setClauses, selectItems);
    }

    private static string BuildSnapshotWhere(
        Node? whereNode,
        SqliteTableModel? tableModel,
        string targetTable,
        string targetAlias,
        string innerAlias,
        SqliteTranslationContext context)
    {
        if (whereNode is null)
            return string.Empty;

        var scope = context.PushScope();
        try
        {
            if (tableModel is not null)
                scope.AddTable(innerAlias, tableModel);

            var clonedWhere = whereNode.Clone();
            RewriteTargetRefs(clonedWhere, tableModel, targetTable, targetAlias, innerAlias, insideSubquery: false);
            var expr = SqliteExpressionTranslator.Translate(clonedWhere, context);
            SqliteTypeRules.EnsureBooleanCondition(expr, "WHERE clause", context);
            return $" WHERE {expr.Sql}";
        }
        finally
        {
            context.PopScope();
        }
    }

    private static void RewriteTargetRefs(
        Node node,
        SqliteTableModel? tableModel,
        string targetTable,
        string targetAlias,
        string innerAlias,
        bool insideSubquery)
    {
        if (node.ColumnRef is { } colRef)
        {
            RewriteColumnRef(colRef, tableModel, targetTable, targetAlias, innerAlias, insideSubquery);
            return;
        }

        if (node.SubLink is { } subLink)
        {
            if (subLink.Testexpr is not null)
                RewriteTargetRefs(subLink.Testexpr, tableModel, targetTable, targetAlias, innerAlias, insideSubquery);
            if (subLink.Subselect?.SelectStmt is { } subSelect
                && !SubqueryShadowsAlias(subSelect, targetAlias))
            {
                RewriteSelectTargetRefs(subSelect, tableModel, targetTable, targetAlias, innerAlias);
            }
            return;
        }

        foreach (var child in node.DirectChildNodes())
            RewriteTargetRefs(child, tableModel, targetTable, targetAlias, innerAlias, insideSubquery);
    }

    private static void RewriteSelectTargetRefs(
        SelectStmt select,
        SqliteTableModel? tableModel,
        string targetTable,
        string targetAlias,
        string innerAlias)
    {
        if (select.Op != SetOperation.SetopNone)
        {
            if (select.Larg is not null && !SubqueryShadowsAlias(select.Larg, targetAlias))
                RewriteSelectTargetRefs(select.Larg, tableModel, targetTable, targetAlias, innerAlias);
            if (select.Rarg is not null && !SubqueryShadowsAlias(select.Rarg, targetAlias))
                RewriteSelectTargetRefs(select.Rarg, tableModel, targetTable, targetAlias, innerAlias);
            return;
        }

        foreach (var target in select.TargetList)
        {
            if (target.ResTarget?.Val is { } val)
                RewriteTargetRefs(val, tableModel, targetTable, targetAlias, innerAlias, insideSubquery: true);
        }
        if (select.WhereClause is not null)
            RewriteTargetRefs(select.WhereClause, tableModel, targetTable, targetAlias, innerAlias, insideSubquery: true);
        if (select.HavingClause is not null)
            RewriteTargetRefs(select.HavingClause, tableModel, targetTable, targetAlias, innerAlias, insideSubquery: true);
    }

    private static void RewriteColumnRef(
        ColumnRef colRef,
        SqliteTableModel? tableModel,
        string targetTable,
        string targetAlias,
        string innerAlias,
        bool insideSubquery)
    {
        if (colRef.Fields.Count == 2 && colRef.Fields[0].String is { } qualifier)
        {
            if (string.Equals(qualifier.Sval, targetAlias, StringComparison.OrdinalIgnoreCase)
                || string.Equals(qualifier.Sval, targetTable, StringComparison.OrdinalIgnoreCase))
            {
                qualifier.Sval = innerAlias;
            }
            return;
        }

        if (!insideSubquery
            && colRef.Fields.Count == 1
            && colRef.Fields[0].String is { } col
            && (tableModel is null || tableModel.Columns.Any(c => string.Equals(c.Name, col.Sval, StringComparison.OrdinalIgnoreCase))))
        {
            colRef.Fields.Insert(0, new Node { String = new PgSqlParser.String { Sval = innerAlias } });
        }
    }

    private static bool SubqueryShadowsAlias(SelectStmt select, string targetAlias)
    {
        foreach (var fromItem in select.FromClause)
        {
            foreach (var rv in fromItem.Descendants<RangeVar>())
            {
                var name = rv.Alias?.Aliasname ?? rv.Relname;
                if (string.Equals(name, targetAlias, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            if (fromItem.RangeVar is { } direct)
            {
                var name = direct.Alias?.Aliasname ?? direct.Relname;
                if (string.Equals(name, targetAlias, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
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
