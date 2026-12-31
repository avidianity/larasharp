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
        SqliteReservedNames.ValidateIdentifierName(colDef.Colname, "column", context);
        context.RejectIf(colDef.IsNotNull && colDef.Constraints.Count == 0, "column flag",
            "Unexpected standalone NOT NULL flag.", "Use standard NOT NULL column constraints.");
        context.RejectIf(colDef.Fdwoptions.Count > 0 || !string.IsNullOrEmpty(colDef.Compression),
            "column storage options",
            "PostgreSQL column compression and FDW options are not supported in SQLite.",
            "Remove PostgreSQL-specific column options.");

        var colType = SqliteTypeTranslator.TranslateColumnType(colDef.TypeName, context);
        var col = new SqliteColumnModel(colDef.Colname, colType.SqliteType, colType.ValueType)
        {
            SizeLimit = colType.SizeLimit,
            TypeCheckSql = SqliteTypeTranslator.BuildTypeCheckSql(colDef.Colname, colType.ValueType, colType.SizeLimit),
        };

        if (colDef.CollClause is not null)
            SqliteColumnConstraints.ApplyColumnCollation(col, colDef.CollClause, context);

        var hasIdentity = false;
        foreach (var node in colDef.Constraints)
        {
            if (node.Constraint is { } constraint)
                SqliteColumnConstraints.ApplyColumnConstraint(col, constraint, tableModel, ref hasIdentity, context);
        }

        if (colType.IsSerial || hasIdentity)
            SqliteColumnConstraints.ApplySerialOrIdentity(col, context);

        return col;
    }

    internal static SqliteConstraintModel TranslateTableConstraint(
        Constraint constraint,
        SqliteTableModel tableModel,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(constraint, context);
        ValidateConstraintCommon(constraint, isForeignKey: constraint.Contype == ConstrType.ConstrForeign, context);
        ValidateTableConstraintKind(constraint, tableModel, context);
        var name = SqliteDefaultNaming.ForConstraint(constraint, SqliteConstraintModel.KindOf(constraint.Contype), tableModel, column: null, context);
        return new SqliteConstraintModel(name, constraint.Clone());
    }

    internal static string RenderTableConstraint(
        SqliteConstraintModel model,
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
            : $"CONSTRAINT {SqliteQuoting.QuoteIdentifier(model.Ast.Conname)} {sql}";
    }

    internal static string RenderInlineConstraint(
        SqliteConstraintModel model,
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
            : $"CONSTRAINT {SqliteQuoting.QuoteIdentifier(model.Ast.Conname)} {sql}";
    }

    internal static string FormatDefaultExpression(Node expr, SqlValueType targetType, int? sizeLimit, SqliteTranslationContext context)
    {
        if (IsCurrentTimestampDefault(expr) && SqliteConversionTable.TryTranslateTimestampDefault(targetType) is { } tsDefault)
            return tsDefault;

        var translated = SqliteExpressionTranslator.Translate(expr, context);
        var converted = targetType == SqlValueType.Unknown
            ? translated
            : SqliteConversionTable.Convert(translated, targetType, ConversionContext.Assignment, "column DEFAULT", context, sizeLimit);

        var isSimpleConst = IsPlainSqliteLiteral(converted.Sql.Text);
        return isSimpleConst ? converted.Sql.Text : $"({converted.Sql.Text})";
    }

    internal static bool IsPlainSqliteLiteral(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        if (string.Equals(text, "NULL", StringComparison.OrdinalIgnoreCase))
            return true;
        if (text[0] == '\'')
            return IsSingleQuotedStringLiteral(text);
        if (text.Length >= 3 && (text[0] is 'X' or 'x') && text[1] == '\'' && text[^1] == '\'')
            return IsBlobLiteral(text);
        return IsSignedNumericLiteral(text);
    }

    internal static string RenderCheckConstraint(Node rawExpr, SqliteTranslationContext context)
    {
        var prev = context.InCheckConstraint;
        context.InCheckConstraint = true;
        try
        {
            return $"CHECK ({SqliteExpressionTranslator.Translate(rawExpr, context).Sql.Text})";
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
        var target = SqliteTableReferences.TranslateRangeVar(constraint.Pktable, context, allowAlias: false);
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
        string.Join(", ", keys.Select(k => SqliteQuoting.QuoteIdentifier(k.String.Sval)));

    private static bool IsSingleQuotedStringLiteral(string text)
    {
        if (text.Length < 2 || text[^1] != '\'')
            return false;
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] != '\'')
                continue;
            if (i + 1 >= text.Length - 1 || text[i + 1] != '\'')
                return false;
            i++;
        }
        return true;
    }

    private static bool IsBlobLiteral(string text)
    {
        if (((text.Length - 3) & 1) != 0)
            return false;
        for (var i = 2; i < text.Length - 1; i++)
        {
            if (!char.IsAsciiHexDigit(text[i]))
                return false;
        }
        return true;
    }

    private static bool IsSignedNumericLiteral(string text)
    {
        var i = text[0] is '+' or '-' ? 1 : 0;
        var hasDigits = ConsumeDigits(text, ref i);
        if (i < text.Length && text[i] == '.')
        {
            i++;
            hasDigits |= ConsumeDigits(text, ref i);
        }
        return hasDigits && TryConsumeExponent(text, ref i) && i == text.Length;
    }

    private static bool TryConsumeExponent(string text, ref int index)
    {
        if (index >= text.Length || text[index] is not ('e' or 'E'))
            return true;
        index++;
        if (index < text.Length && text[index] is '+' or '-')
            index++;
        return ConsumeDigits(text, ref index);
    }

    private static bool ConsumeDigits(string text, ref int index)
    {
        var start = index;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
            index++;
        return index > start;
    }

    private static void RejectConstraint(SqliteTranslationContext context, string construct, string reason) =>
        context.Fail(construct, reason, "Remove the constraint, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite migration.");
}
