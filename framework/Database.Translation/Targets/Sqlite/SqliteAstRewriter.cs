using Google.Protobuf;
using PgSqlParser;
using System.Collections;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Walks and rewrites identifier references in catalog-stored PostgreSQL AST nodes for renames and column drops.</summary>
internal static class SqliteAstRewriter
{
    internal static IEnumerable<Node> DirectChildNodes(this Node node)
    {
        var unwrapped = node.Unwrap();
        if (unwrapped is not IMessage msg)
            yield break;
        foreach (var field in msg.Descriptor.Fields.InDeclarationOrder())
        {
            var value = field.Accessor.GetValue(msg);
            if (value is Node child)
                yield return child;
            else if (field.IsRepeated && value is IEnumerable items)
            {
                foreach (var item in items)
                {
                    if (item is Node listChild)
                        yield return listChild;
                }
            }
        }
    }
    internal static bool ConstraintReferencesColumn(Constraint constraint, string columnName)
    {
        if (ContainsName(constraint.Keys, columnName) || ContainsName(constraint.FkAttrs, columnName))
            return true;
        return constraint.RawExpr is not null && ExpressionReferencesColumn(constraint.RawExpr, columnName);
    }

    internal static bool IndexReferencesColumn(IndexStmt index, string columnName)
    {
        foreach (var param in index.IndexParams)
        {
            var elem = param.IndexElem;
            if (elem is null)
                continue;
            if (string.Equals(elem.Name, columnName, StringComparison.OrdinalIgnoreCase))
                return true;
            if (elem.Expr is not null && ExpressionReferencesColumn(elem.Expr, columnName))
                return true;
        }
        return index.WhereClause is not null && ExpressionReferencesColumn(index.WhereClause, columnName);
    }

    internal static bool ForeignKeyReferencesParentColumn(Constraint constraint, string parentTable, string columnName)
    {
        if (constraint.Contype != ConstrType.ConstrForeign)
            return false;
        if (!string.Equals(constraint.Pktable?.Relname, parentTable, StringComparison.OrdinalIgnoreCase))
            return false;
        if (constraint.PkAttrs.Count == 0)
            return true;
        return ContainsName(constraint.PkAttrs, columnName);
    }

    internal static void RenameTableInConstraint(Constraint constraint, string oldTable, string newTable)
    {
        if (constraint.Pktable is not null
            && string.Equals(constraint.Pktable.Relname, oldTable, StringComparison.OrdinalIgnoreCase))
        {
            constraint.Pktable.Relname = newTable;
        }
        if (constraint.RawExpr is not null)
            RenameTableInExpression(constraint.RawExpr, oldTable, newTable);
    }

    internal static void RenameTableInIndex(IndexStmt index, string oldTable, string newTable)
    {
        index.Relation.Relname = newTable;
        foreach (var param in index.IndexParams)
        {
            if (param.IndexElem?.Expr is not null)
                RenameTableInExpression(param.IndexElem.Expr, oldTable, newTable);
        }
        if (index.WhereClause is not null)
            RenameTableInExpression(index.WhereClause, oldTable, newTable);
    }

    internal static void RenameTableInExpression(IMessage root, string oldTable, string newTable)
    {
        foreach (var colRef in root.Descendants<ColumnRef>())
        {
            if (colRef.Fields.Count == 2
                && colRef.Fields[0].String is { } tbl
                && string.Equals(tbl.Sval, oldTable, StringComparison.OrdinalIgnoreCase))
            {
                tbl.Sval = newTable;
            }
        }
    }

    internal static void RenameColumnInConstraint(Constraint constraint, string tableName, string oldColumn, string newColumn)
    {
        RenameInStringList(constraint.Keys, oldColumn, newColumn);
        RenameInStringList(constraint.FkAttrs, oldColumn, newColumn);
        if (constraint.RawExpr is not null)
            RenameColumnInExpression(constraint.RawExpr, tableName, oldColumn, newColumn);
    }

    internal static void RenameParentColumnInForeignKey(Constraint constraint, string parentTable, string oldColumn, string newColumn)
    {
        if (constraint.Contype == ConstrType.ConstrForeign
            && string.Equals(constraint.Pktable?.Relname, parentTable, StringComparison.OrdinalIgnoreCase))
        {
            RenameInStringList(constraint.PkAttrs, oldColumn, newColumn);
        }
    }

    internal static void RenameColumnInIndex(IndexStmt index, string tableName, string oldColumn, string newColumn)
    {
        foreach (var param in index.IndexParams)
        {
            var elem = param.IndexElem;
            if (elem is null)
                continue;
            if (string.Equals(elem.Name, oldColumn, StringComparison.OrdinalIgnoreCase))
                elem.Name = newColumn;
            if (elem.Expr is not null)
                RenameColumnInExpression(elem.Expr, tableName, oldColumn, newColumn);
        }
        if (index.WhereClause is not null)
            RenameColumnInExpression(index.WhereClause, tableName, oldColumn, newColumn);
    }

    internal static void RenameColumnInExpression(IMessage root, string tableName, string oldColumn, string newColumn)
    {
        foreach (var colRef in root.Descendants<ColumnRef>())
        {
            if (colRef.Fields.Count == 1
                && colRef.Fields[0].String is { } single
                && string.Equals(single.Sval, oldColumn, StringComparison.OrdinalIgnoreCase))
            {
                single.Sval = newColumn;
            }
            else if (colRef.Fields.Count == 2
                && colRef.Fields[0].String is { } tbl
                && colRef.Fields[1].String is { } col
                && string.Equals(tbl.Sval, tableName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(col.Sval, oldColumn, StringComparison.OrdinalIgnoreCase))
            {
                col.Sval = newColumn;
            }
        }
    }

    private static bool ExpressionReferencesColumn(IMessage root, string columnName)
    {
        foreach (var colRef in root.Descendants<ColumnRef>())
        {
            var last = colRef.Fields.LastOrDefault()?.String?.Sval;
            if (string.Equals(last, columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool ContainsName(IList<Node> list, string name) =>
        list.Any(n => string.Equals(n.String?.Sval, name, StringComparison.OrdinalIgnoreCase));

    private static void RenameInStringList(IList<Node> list, string oldName, string newName)
    {
        foreach (var node in list)
        {
            if (node.String is { } str && string.Equals(str.Sval, oldName, StringComparison.OrdinalIgnoreCase))
                str.Sval = newName;
        }
    }
}
