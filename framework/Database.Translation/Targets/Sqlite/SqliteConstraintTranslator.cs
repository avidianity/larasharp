using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL column definitions and AST-backed table/column constraints into SQLite schema models.</summary>
internal static class SqliteConstraintTranslator
{
    internal static SqliteColumnModel TranslateColumnDef(
        ColumnDef colDef,
        SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(colDef, context);
        SqliteIdentifierHelper.ValidateIdentifierName(colDef.Colname, "column", context);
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
            SqliteColumnConstraintHelper.ApplyColumnCollation(col, colDef.CollClause, context);

        var hasIdentity = false;
        foreach (var node in colDef.Constraints)
        {
            if (node.Constraint is { } constraint)
                SqliteColumnConstraintHelper.ApplyColumnConstraint(col, constraint, tableModel, ref hasIdentity, context);
        }

        if (colType.IsSerial || hasIdentity)
            SqliteColumnConstraintHelper.ApplySerialOrIdentity(col, context);

        return col;
    }

    internal static SqliteSchemaCatalog.SqliteConstraintModel TranslateTableConstraint(
        Constraint constraint,
        SqliteTableModel tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(constraint, context);
        ValidateConstraintCommon(constraint, isForeignKey: constraint.Contype == ConstrType.ConstrForeign, context);
        ValidateTableConstraintKind(constraint, tableModel, context);
        var name = ResolveTableConstraintName(constraint, tableModel);
        return new SqliteSchemaCatalog.SqliteConstraintModel(name, constraint.Clone());
    }

    private static string? ResolveTableConstraintName(Constraint constraint, SqliteTableModel tableModel)
    {
        if (!string.IsNullOrEmpty(constraint.Conname))
            return constraint.Conname;
        var (colPart, label) = constraint.Contype switch
        {
            ConstrType.ConstrPrimary => ((string?)null, "pkey"),
            ConstrType.ConstrUnique => (JoinKeyNames(constraint.Keys), "key"),
            ConstrType.ConstrCheck => (ExtractSingleCheckColumn(constraint.RawExpr), "check"),
            ConstrType.ConstrForeign => (JoinKeyNames(constraint.FkAttrs), "fkey"),
            _ => (null, string.Empty),
        };
        return string.IsNullOrEmpty(label)
            ? null
            : SqlitePostgresNaming.MakeUniqueName(tableModel.Name, colPart, label, tableModel.HasConstraintName);
    }

    private static string? ExtractSingleCheckColumn(Node? expr)
    {
        if (expr is null)
            return null;
        string? single = null;
        foreach (var colRef in expr.Descendants<ColumnRef>())
        {
            var name = colRef.Fields.LastOrDefault()?.String?.Sval;
            if (string.IsNullOrEmpty(name))
                continue;
            if (single is null)
                single = name;
            else if (!string.Equals(single, name, StringComparison.OrdinalIgnoreCase))
                return null;
        }
        return single;
    }

    private static string? JoinKeyNames(Google.Protobuf.Collections.RepeatedField<Node> keys) =>
        keys.Count == 0 ? null : string.Join('_', keys.Select(static k => k.String?.Sval ?? string.Empty));

    internal static string RenderTableConstraint(
        SqliteSchemaCatalog.SqliteConstraintModel model,
        SqliteTableModel tableModel,
        SqliteTranslationContext context)
    {
        var constraint = model.Ast;
        var sql = constraint.Contype switch
        {
            ConstrType.ConstrPrimary => FormatPrimaryKeyTableConstraint(constraint, tableModel),
            ConstrType.ConstrUnique => FormatUniqueTableConstraint(constraint, context),
            ConstrType.ConstrCheck => RenderCheckConstraint(constraint.RawExpr, context),
            ConstrType.ConstrForeign => $"FOREIGN KEY ({FormatKeyList(constraint.FkAttrs)}) {FormatReferencesClause(constraint, tableModel, context)}",
            _ => string.Empty,
        };
        return string.IsNullOrEmpty(model.Ast.Conname)
            ? sql
            : $"CONSTRAINT {SqliteIdentifierHelper.QuoteIdentifier(model.Ast.Conname)} {sql}";
    }

    internal static string RenderInlineConstraint(
        SqliteSchemaCatalog.SqliteConstraintModel model,
        SqliteTableModel? tableModel,
        SqliteTranslationContext context)
    {
        var constraint = model.Ast;
        var sql = constraint.Contype switch
        {
            ConstrType.ConstrCheck => RenderCheckConstraint(constraint.RawExpr, context),
            ConstrType.ConstrForeign => FormatReferencesClause(constraint, tableModel, context),
            _ => string.Empty,
        };
        return string.IsNullOrEmpty(model.Ast.Conname)
            ? sql
            : $"CONSTRAINT {SqliteIdentifierHelper.QuoteIdentifier(model.Ast.Conname)} {sql}";
    }

    internal static string FormatDefaultExpression(Node expr, SqlValueType targetType, int? maxLength, SqliteTranslationContext context)
    {
        if (IsCurrentTimestampDefault(expr) && SqliteConversionTable.TryTranslateTimestampDefault(targetType) is { } tsDefault)
            return tsDefault;

        var translated = SqliteExpressionTranslator.Translate(expr, context);
        var converted = targetType == SqlValueType.Unknown
            ? translated
            : SqliteConversionTable.Convert(translated, targetType, ConversionContext.Assignment, "column DEFAULT", context, maxLength);

        var isSimpleConst = expr.Unwrap() is A_Const && converted.Sql == translated.Sql;
        return isSimpleConst ? converted.Sql : $"({converted.Sql})";
    }

    internal static string RenderCheckConstraint(Node rawExpr, SqliteTranslationContext context)
    {
        var prev = context.InCheckConstraint;
        context.InCheckConstraint = true;
        try
        {
            return $"CHECK ({SqliteExpressionTranslator.Translate(rawExpr, context).Sql})";
        }
        finally
        {
            context.InCheckConstraint = prev;
        }
    }

    internal static string FormatReferencesClause(
        Constraint constraint,
        SqliteTableModel? tableModel,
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

    internal static void ValidateConstraintCommon(Constraint constraint, bool isForeignKey, SqliteTranslationContext context)
    {
        context.RejectIf(constraint.SkipValidation, "NOT VALID constraint",
            "SQLite does not support NOT VALID constraints.",
            "Validate existing rows and remove NOT VALID, or write a handwritten SQLite migration.");
        context.RejectIf(constraint.Contype is ConstrType.ConstrCheck or ConstrType.ConstrForeign && !constraint.IsEnforced,
            "NOT ENFORCED constraint",
            "SQLite does not support NOT ENFORCED constraints.",
            "Remove NOT ENFORCED or write a handwritten SQLite migration.");
        context.RejectIf(constraint.Deferrable && !isForeignKey, "DEFERRABLE constraint",
            "SQLite only supports DEFERRABLE on FOREIGN KEY constraints.",
            "Remove DEFERRABLE or write a handwritten SQLite migration.");
        context.RejectIf(constraint.IsNoInherit, "NO INHERIT",
            "SQLite does not support NO INHERIT constraints.",
            "Remove NO INHERIT.");
    }

    private static void ValidateTableConstraintKind(
        Constraint constraint,
        SqliteTableModel tableModel,
        SqliteTranslationContext context)
    {
        switch (constraint.Contype)
        {
            case ConstrType.ConstrPrimary:
                FormatPrimaryKeyTableConstraint(constraint, tableModel);
                break;
            case ConstrType.ConstrUnique:
                FormatUniqueTableConstraint(constraint, context);
                break;
            case ConstrType.ConstrCheck:
                RenderCheckConstraint(constraint.RawExpr, context);
                break;
            case ConstrType.ConstrForeign:
                FormatReferencesClause(constraint, tableModel, context);
                break;
            case ConstrType.ConstrExclusion:
                RejectConstraint(context, "EXCLUDE constraint", "SQLite does not support PostgreSQL exclusion constraints.");
                break;
            default:
                RejectConstraint(context, $"table constraint ({constraint.Contype})", $"Table constraint '{constraint.Contype}' is not supported in SQLite.");
                break;
        }
    }

    private static bool IsCurrentTimestampDefault(Node expr) =>
        expr.Unwrap() switch
        {
            SQLValueFunction { Op: SQLValueFunctionOp.SvfopCurrentTimestamp } => true,
            FuncCall { Funcname.Count: > 0 } call =>
                string.Equals(call.Funcname[^1].String?.Sval, "now", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };

    private static string FormatPrimaryKeyTableConstraint(Constraint constraint, SqliteTableModel tableModel)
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

    private static void RejectConstraint(SqliteTranslationContext context, string construct, string reason) =>
        context.Fail(construct, reason, "Remove the constraint, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
}
