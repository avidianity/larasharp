using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL column definitions and table/column constraints into SQLite schema models.</summary>
internal static class SqliteConstraintTranslator
{
    internal static SqliteColumnModel TranslateColumnDef(
        ColumnDef colDef,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(colDef, context);
        context.RejectIf(colDef.IsNotNull && colDef.Constraints.Count == 0, "column flag",
            "Unexpected standalone NOT NULL flag.", "Use standard NOT NULL column constraints.");
        context.RejectIf(colDef.Fdwoptions.Count > 0 || !string.IsNullOrEmpty(colDef.Compression),
            "column storage options",
            "PostgreSQL column compression and FDW options are not supported in SQLite.",
            "Remove PostgreSQL-specific column options.");

        var colType = SqliteTypeTranslator.TranslateColumnType(colDef.TypeName, context);
        var col = new SqliteColumnModel(colDef.Colname, colType.SqliteType, colType.ValueType)
        {
            MaxLength = colType.MaxLength,
            TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(colDef.Colname, colType.ValueType, colType.MaxLength),
        };

        if (colDef.CollClause is not null)
            ApplyColumnCollation(col, colDef.CollClause, context);

        var hasIdentity = false;
        foreach (var node in colDef.Constraints)
        {
            if (node.Constraint is { } constraint)
                ApplyColumnConstraint(col, constraint, tableModel, ref hasIdentity, context);
        }

        if (colType.IsSerial || hasIdentity)
            ApplySerialOrIdentity(col, context);

        return col;
    }

    internal static SqliteSchemaCatalog.SqliteConstraintModel TranslateTableConstraint(
        Constraint constraint,
        SqliteSchemaCatalog.SqliteTableModel tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(constraint, context);
        ValidateConstraintCommon(constraint, isForeignKey: constraint.Contype == ConstrType.ConstrForeign, context);
        var sql = constraint.Contype switch
        {
            ConstrType.ConstrPrimary => FormatPrimaryKeyTableConstraint(constraint, tableModel),
            ConstrType.ConstrUnique => FormatUniqueTableConstraint(constraint, context),
            ConstrType.ConstrCheck => $"CHECK ({SqliteExpressionTranslator.Translate(constraint.RawExpr, context).Sql})",
            ConstrType.ConstrForeign => FormatForeignKeyTableConstraint(constraint, tableModel, context),
            ConstrType.ConstrExclusion => RejectConstraint(context, "EXCLUDE constraint", "SQLite does not support PostgreSQL exclusion constraints."),
            _ => RejectConstraint(context, $"table constraint ({constraint.Contype})", $"Table constraint '{constraint.Contype}' is not supported in SQLite."),
        };
        return new SqliteSchemaCatalog.SqliteConstraintModel(
            string.IsNullOrEmpty(constraint.Conname) ? null : constraint.Conname,
            sql);
    }

    internal static string FormatDefaultExpression(Node expr, SqlValueType targetType, SqliteTranslationContext context)
    {
        if (IsCurrentTimestampDefault(expr))
        {
            if (targetType == SqlValueType.Date)
                return "(date('now'))";
            if (targetType == SqlValueType.Timestamp)
                return "(strftime('%Y-%m-%dT%H:%M:%f0000', 'now'))";
        }

        var translated = SqliteExpressionTranslator.Translate(expr, context);
        if (translated.StringLiteral is not null
            && SqliteLiteralConverter.TryConvertStringLiteral(translated.StringLiteral, targetType, context, out var converted))
        {
            return converted.Sql;
        }

        if (translated.Type == SqlValueType.DecimalLiteral
            && targetType != SqlValueType.Double
            && !SqliteTypeRules.EnsureApproximateNumeric("decimal literal default", context))
        {
            return "NULL";
        }

        return expr.Unwrap() is A_Const ? translated.Sql : $"({translated.Sql})";
    }

    private static bool IsCurrentTimestampDefault(Node expr) =>
        expr.Unwrap() switch
        {
            SQLValueFunction { Op: SQLValueFunctionOp.SvfopCurrentTimestamp } => true,
            FuncCall { Funcname.Count: > 0 } call =>
                string.Equals(call.Funcname[^1].String?.Sval, "now", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    private static void ApplySerialOrIdentity(SqliteColumnModel col, SqliteTranslationContext context)
    {
        if (!col.IsPrimaryKey)
        {
            context.Fail("serial / identity column",
                $"Column '{col.Name}' uses serial or identity without being the PRIMARY KEY; SQLite only supports auto-increment on an INTEGER PRIMARY KEY column.",
                "Make the column PRIMARY KEY or write a handwritten SQLite migration.");
            return;
        }
        col.IsAutoIncrement = true;
        col.IsNotNull = true;
    }

    private static void ApplyColumnCollation(SqliteColumnModel col, CollateClause collate, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(collate, context);
        var collName = SqliteIdentifierHelper.ExtractPlainName(collate.Collname, context, "COLLATE");
        if (string.Equals(collName, "C", StringComparison.OrdinalIgnoreCase)
            || string.Equals(collName, "POSIX", StringComparison.OrdinalIgnoreCase))
        {
            col.Collation = "BINARY";
            if (col.ValueType == SqlValueType.Text)
                col.ValueType = SqlValueType.BinaryText;
        }
        else
        {
            context.Fail($"COLLATE \"{collName}\"",
                $"PostgreSQL column collation '{collName}' is not built into SQLite.",
                "Use COLLATE \"C\" or write a handwritten SQLite migration.");
        }
    }

    private static void ApplyColumnConstraint(
        SqliteColumnModel col,
        Constraint constraint,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        ref bool hasIdentity,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(constraint, context);
        ValidateConstraintCommon(constraint, isForeignKey: constraint.Contype == ConstrType.ConstrForeign, context);
        if (TryApplySimpleColumnFlag(col, constraint, ref hasIdentity, context))
            return;
        ApplyRichColumnConstraint(col, constraint, tableModel, context);
    }

    private static bool TryApplySimpleColumnFlag(
        SqliteColumnModel col,
        Constraint constraint,
        ref bool hasIdentity,
        SqliteTranslationContext context)
    {
        switch (constraint.Contype)
        {
            case ConstrType.ConstrNotnull:
                col.IsNotNull = true;
                return true;
            case ConstrType.ConstrNull:
                col.IsNotNull = false;
                return true;
            case ConstrType.ConstrPrimary:
                col.IsPrimaryKey = true;
                col.IsNotNull = true;
                return true;
            case ConstrType.ConstrUnique:
                context.RejectIf(constraint.NullsNotDistinct, "UNIQUE NULLS NOT DISTINCT",
                    "SQLite does not support UNIQUE NULLS NOT DISTINCT.", "Write a handwritten SQLite migration.");
                col.IsUnique = true;
                return true;
            case ConstrType.ConstrIdentity:
                context.RejectIf(constraint.Options.Count > 0, "IDENTITY sequence options",
                    "SQLite AUTOINCREMENT does not support custom START WITH, INCREMENT BY, or other identity sequence options.",
                    "Use plain GENERATED BY DEFAULT AS IDENTITY or write a handwritten SQLite migration.");
                hasIdentity = true;
                if (string.Equals(constraint.GeneratedWhen, "a", StringComparison.OrdinalIgnoreCase))
                    col.IsGeneratedAlwaysIdentity = true;
                return true;
            default:
                return false;
        }
    }

    private static void ApplyRichColumnConstraint(
        SqliteColumnModel col,
        Constraint constraint,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        switch (constraint.Contype)
        {
            case ConstrType.ConstrDefault:
                col.DefaultExpression = FormatDefaultExpression(constraint.RawExpr, col.ValueType, context);
                break;
            case ConstrType.ConstrGenerated:
                var kind = string.Equals(constraint.GeneratedKind, "v", StringComparison.OrdinalIgnoreCase) ? "VIRTUAL" : "STORED";
                col.GeneratedClause = $"GENERATED ALWAYS AS ({SqliteExpressionTranslator.Translate(constraint.RawExpr, context).Sql}) {kind}";
                break;
            case ConstrType.ConstrCheck:
                col.ExtraConstraints.Add($"CHECK ({SqliteExpressionTranslator.Translate(constraint.RawExpr, context).Sql})");
                break;
            case ConstrType.ConstrForeign:
                col.ExtraConstraints.Add(FormatReferencesClause(constraint, tableModel, context));
                break;
            case ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrDeferred or ConstrType.ConstrAttrImmediate:
                ApplyDeferrableAttribute(col, constraint.Contype, context);
                break;
            default:
                context.Fail($"column constraint ({constraint.Contype})",
                    $"Column constraint '{constraint.Contype}' is not supported in SQLite.",
                    "Rewrite using portable SQL constraints or write a handwritten SQLite migration.");
                break;
        }
    }

    private static void ApplyDeferrableAttribute(SqliteColumnModel col, ConstrType type, SqliteTranslationContext context)
    {
        var lastFkIndex = col.ExtraConstraints.FindLastIndex(static c => c.StartsWith("REFERENCES ", StringComparison.Ordinal));
        if (lastFkIndex < 0)
        {
            context.Fail("DEFERRABLE constraint", "SQLite only supports DEFERRABLE on FOREIGN KEY constraints.",
                "Remove DEFERRABLE or write a handwritten SQLite migration.");
            return;
        }
        var suffix = type switch
        {
            ConstrType.ConstrAttrDeferrable => " DEFERRABLE",
            ConstrType.ConstrAttrDeferred => " INITIALLY DEFERRED",
            _ => " INITIALLY IMMEDIATE",
        };
        col.ExtraConstraints[lastFkIndex] += suffix;
    }

    private static string FormatPrimaryKeyTableConstraint(Constraint constraint, SqliteSchemaCatalog.SqliteTableModel tableModel)
    {
        foreach (var key in constraint.Keys)
        {
            var col = tableModel.Columns.FirstOrDefault(c => string.Equals(c.Name, key.String.Sval, StringComparison.OrdinalIgnoreCase));
            if (col is not null)
                col.IsNotNull = true;
        }
        return $"PRIMARY KEY ({FormatKeyList(constraint.Keys)})";
    }

    private static string FormatUniqueTableConstraint(Constraint constraint, SqliteTranslationContext context)
    {
        context.RejectIf(constraint.NullsNotDistinct, "UNIQUE NULLS NOT DISTINCT",
            "SQLite does not support UNIQUE NULLS NOT DISTINCT.",
            "Write a handwritten SQLite migration.");
        return $"UNIQUE ({FormatKeyList(constraint.Keys)})";
    }

    private static string FormatForeignKeyTableConstraint(
        Constraint constraint,
        SqliteSchemaCatalog.SqliteTableModel tableModel,
        SqliteTranslationContext context) =>
        $"FOREIGN KEY ({FormatKeyList(constraint.FkAttrs)}) {FormatReferencesClause(constraint, tableModel, context)}";

    private static string FormatReferencesClause(
        Constraint constraint,
        SqliteSchemaCatalog.SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        context.RejectIf(!string.IsNullOrEmpty(constraint.FkMatchtype)
            && !string.Equals(constraint.FkMatchtype, "s", StringComparison.OrdinalIgnoreCase),
            "FOREIGN KEY MATCH FULL/PARTIAL",
            "SQLite does not enforce PostgreSQL MATCH FULL or MATCH PARTIAL foreign key semantics.",
            "Use MATCH SIMPLE (the default) or write a handwritten SQLite migration.");
        var target = SqliteIdentifierHelper.TranslateRangeVar(constraint.Pktable, context, allowAlias: false);
        tableModel?.ReferencedTables.Add(constraint.Pktable.Relname);
        var cols = constraint.PkAttrs.Count > 0 ? $" ({FormatKeyList(constraint.PkAttrs)})" : string.Empty;
        var sql = $"REFERENCES {target}{cols}";
        if (TryFormatFkAction("ON DELETE", constraint.FkDelAction, out var onDelete))
            sql += " " + onDelete;
        if (TryFormatFkAction("ON UPDATE", constraint.FkUpdAction, out var onUpdate))
            sql += " " + onUpdate;
        if (constraint.Deferrable)
            sql += constraint.Initdeferred ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE INITIALLY IMMEDIATE";
        return sql;
    }

    private static bool TryFormatFkAction(string prefix, string action, out string clause)
    {
        clause = action switch
        {
            "r" => $"{prefix} RESTRICT",
            "c" => $"{prefix} CASCADE",
            "n" => $"{prefix} SET NULL",
            "d" => $"{prefix} SET DEFAULT",
            _ => string.Empty,
        };
        return clause.Length > 0;
    }

    private static string FormatKeyList(IList<Node> keys) =>
        string.Join(", ", keys.Select(k => SqliteIdentifierHelper.QuoteIdentifier(k.String.Sval)));

    private static void ValidateConstraintCommon(Constraint constraint, bool isForeignKey, SqliteTranslationContext context)
    {
        context.RejectIf(constraint.SkipValidation, "NOT VALID constraint",
            "SQLite does not support NOT VALID constraints.",
            "Validate existing rows and remove NOT VALID, or write a handwritten SQLite migration.");
        context.RejectIf(constraint.Deferrable && !isForeignKey, "DEFERRABLE constraint",
            "SQLite only supports DEFERRABLE on FOREIGN KEY constraints.",
            "Remove DEFERRABLE or write a handwritten SQLite migration.");
        context.RejectIf(constraint.IsNoInherit, "NO INHERIT",
            "SQLite does not support NO INHERIT constraints.",
            "Remove NO INHERIT.");
    }

    private static string RejectConstraint(SqliteTranslationContext context, string construct, string reason)
    {
        context.Fail(construct, reason, "Remove the constraint, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
        return string.Empty;
    }
}
