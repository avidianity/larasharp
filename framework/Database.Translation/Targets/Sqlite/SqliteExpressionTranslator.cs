using PgSqlParser;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL expression AST nodes into SQLite expressions with fail-closed validation.</summary>
internal static class SqliteExpressionTranslator
{
    internal static string Translate(Node? node, SqliteTranslationContext context)
    {
        if (node is null)
            return "NULL";

        var unwrapped = node.Unwrap();
        if (TryTranslateScalar(unwrapped, context, out var scalar))
            return scalar;
        return TranslateCompound(unwrapped, context);
    }

    private static bool TryTranslateScalar(object? node, SqliteTranslationContext context, out string sql)
    {
        sql = node switch
        {
            A_Const constant => TranslateConst(constant, context),
            ColumnRef columnRef => TranslateColumnRef(columnRef, context),
            ParamRef paramRef => TranslateParamRef(paramRef, context),
            FuncCall funcCall => SqliteFunctionTranslator.Translate(funcCall, context),
            TypeCast typeCast => TranslateTypeCast(typeCast, context),
            SQLValueFunction sqlVal => TranslateSqlValueFunction(sqlVal, context),
            CollateClause collate => TranslateCollate(collate, context),
            _ => null!,
        };
        return sql is not null;
    }

    private static string TranslateCompound(object? node, SqliteTranslationContext context)
    {
        if (TryTranslateLogic(node, context, out var logic))
            return logic;
        if (TryTranslateStructured(node, context, out var structured))
            return structured;
        return Reject(context, node?.GetType().Name ?? "unknown expression",
            $"Unsupported PostgreSQL expression node '{node?.GetType().Name ?? "null"}'.",
            "Rewrite using standard SQL expressions or write a handwritten SQLite query.");
    }

    private static bool TryTranslateStructured(object? node, SqliteTranslationContext context, out string sql)
    {
        sql = node switch
        {
            CoalesceExpr coalesce => $"COALESCE({string.Join(", ", coalesce.Args.Select(a => Translate(a, context)))})",
            MinMaxExpr minMax => TranslateMinMax(minMax, context),
            CaseExpr caseExpr => TranslateCaseExpr(caseExpr, context),
            SubLink subLink => TranslateSubLink(subLink, context),
            SetToDefault => Reject(context, "DEFAULT expression", "DEFAULT keyword in this expression is not supported in SQLite.", "Omit the column or supply an explicit value."),
            RowExpr row => $"({string.Join(", ", row.Args.Select(a => Translate(a, context)))})",
            _ => null!,
        };
        return sql is not null;
    }

    private static bool TryTranslateLogic(object? node, SqliteTranslationContext context, out string sql)
    {
        sql = node switch
        {
            A_Expr expr => SqliteOperatorTranslator.Translate(expr, context),
            BoolExpr boolExpr => TranslateBoolExpr(boolExpr, context),
            NullTest nullTest => TranslateNullTest(nullTest, context),
            BooleanTest boolTest => TranslateBooleanTest(boolTest, context),
            _ => null!,
        };
        return sql is not null;
    }

    private static string TranslateConst(A_Const constant, SqliteTranslationContext context)
    {
        if (constant.Isnull)
            return "NULL";
        return constant.ValCase switch
        {
            A_Const.ValOneofCase.Ival => constant.Ival.Ival.ToString(CultureInfo.InvariantCulture),
            A_Const.ValOneofCase.Fval => constant.Fval.Fval,
            A_Const.ValOneofCase.Sval => SqliteIdentifierHelper.QuoteStringLiteral(constant.Sval.Sval),
            A_Const.ValOneofCase.Boolval => constant.Boolval.Boolval ? "1" : "0",
            _ => Reject(context, $"constant ({constant.ValCase})", "Unsupported PostgreSQL constant literal.", "Use a standard integer, real, string, boolean, or NULL literal."),
        };
    }

    private static string TranslateColumnRef(ColumnRef columnRef, SqliteTranslationContext context)
    {
        var parts = new string[columnRef.Fields.Count];
        for (var i = 0; i < columnRef.Fields.Count; i++)
        {
            var field = columnRef.Fields[i].Unwrap();
            parts[i] = field switch
            {
                PgSqlParser.String str => SqliteIdentifierHelper.QuoteIdentifier(str.Sval),
                A_Star => "*",
                _ => Reject(context, "column reference", "Unsupported column reference segment.", "Use plain column identifiers."),
            };
        }

        if (parts.Length == 3 && columnRef.Fields[0].String is { } schema)
        {
            SqliteIdentifierHelper.TranslateSchema(schema.Sval, context);
            return $"{parts[1]}.{parts[2]}";
        }
        return string.Join('.', parts);
    }

    private static string TranslateParamRef(ParamRef paramRef, SqliteTranslationContext context)
    {
        if (context.NamedParameters.TryGetValue(paramRef.Number, out var named))
            return named;
        if (paramRef.Number <= 0)
            return Reject(context, "parameter", "Invalid parameter reference.", "Use @name or $1 parameters.");
        return $"@p{(paramRef.Number - 1).ToString(CultureInfo.InvariantCulture)}";
    }

    private static string TranslateBoolExpr(BoolExpr boolExpr, SqliteTranslationContext context) =>
        boolExpr.Boolop switch
        {
            BoolExprType.AndExpr => $"({string.Join(" AND ", boolExpr.Args.Select(a => Translate(a, context)))})",
            BoolExprType.OrExpr => $"({string.Join(" OR ", boolExpr.Args.Select(a => Translate(a, context)))})",
            _ => $"(NOT {Translate(boolExpr.Args[0], context)})",
        };

    private static string TranslateNullTest(NullTest nullTest, SqliteTranslationContext context)
    {
        context.RejectIf(nullTest.Argisrow || nullTest.Arg.RowExpr is not null,
            "row IS NULL", "Row-value NULL tests are not supported in SQLite.", "Test individual columns for NULL.");
        var arg = Translate(nullTest.Arg, context);
        return nullTest.Nulltesttype == NullTestType.IsNull ? $"({arg} IS NULL)" : $"({arg} IS NOT NULL)";
    }

    private static string TranslateBooleanTest(BooleanTest boolTest, SqliteTranslationContext context)
    {
        var arg = Translate(boolTest.Arg, context);
        return boolTest.Booltesttype switch
        {
            BoolTestType.IsTrue => $"({arg} IS 1)",
            BoolTestType.IsNotTrue => $"({arg} IS NOT 1)",
            BoolTestType.IsFalse => $"({arg} IS 0)",
            BoolTestType.IsNotFalse => $"({arg} IS NOT 0)",
            BoolTestType.IsUnknown => $"({arg} IS NULL)",
            _ => $"({arg} IS NOT NULL)",
        };
    }

    private static string TranslateTypeCast(TypeCast typeCast, SqliteTranslationContext context)
    {
        var sqliteType = SqliteTypeTranslator.TranslateCastType(typeCast.TypeName, context);
        var arg = Translate(typeCast.Arg, context);
        if (SqliteTypeTranslator.IsBooleanType(typeCast.TypeName))
            return $"(CASE WHEN {arg} IS NULL THEN NULL WHEN lower(CAST({arg} AS TEXT)) IN ('1', 'true', 't', 'yes', 'y', 'on') THEN 1 ELSE 0 END)";
        return $"CAST({arg} AS {sqliteType})";
    }

    private static string TranslateMinMax(MinMaxExpr minMax, SqliteTranslationContext context)
    {
        var fn = minMax.Op == MinMaxOp.IsGreatest ? "MAX" : "MIN";
        var branches = string.Join(" UNION ALL ", minMax.Args.Select(a => $"SELECT {Translate(a, context)} AS _v"));
        return $"(SELECT {fn}(_v) FROM ({branches}))";
    }

    private static string TranslateCaseExpr(CaseExpr caseExpr, SqliteTranslationContext context)
    {
        var parts = new List<string> { "CASE" };
        if (caseExpr.Arg is not null)
            parts.Add(Translate(caseExpr.Arg, context));
        foreach (var whenNode in caseExpr.Args)
        {
            var when = whenNode.CaseWhen;
            parts.Add($"WHEN {Translate(when.Expr, context)} THEN {Translate(when.Result, context)}");
        }
        if (caseExpr.Defresult is not null)
            parts.Add($"ELSE {Translate(caseExpr.Defresult, context)}");
        parts.Add("END");
        return $"({string.Join(' ', parts)})";
    }

    private static string TranslateSubLink(SubLink subLink, SqliteTranslationContext context)
    {
        var inner = SqliteSelectTranslator.Translate(subLink.Subselect.SelectStmt, context);
        return subLink.SubLinkType switch
        {
            SubLinkType.ExprSublink => $"({inner})",
            SubLinkType.ExistsSublink => $"EXISTS ({inner})",
            SubLinkType.AnySublink when subLink.OperName.Count == 0 => $"({Translate(subLink.Testexpr, context)} IN ({inner}))",
            _ => Reject(context, $"subquery ({subLink.SubLinkType})",
                $"Subquery kind '{subLink.SubLinkType}' is not supported in SQLite.",
                "Use scalar subqueries, IN (SELECT ...), or EXISTS (SELECT ...)."),
        };
    }

    private static string TranslateCollate(CollateClause collate, SqliteTranslationContext context)
    {
        var name = SqliteIdentifierHelper.ExtractPlainName(collate.Collname, context, "COLLATE");
        var arg = Translate(collate.Arg, context);
        if (string.Equals(name, "C", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "POSIX", StringComparison.OrdinalIgnoreCase))
            return $"({arg} COLLATE BINARY)";
        return Reject(context, $"COLLATE \"{name}\"", $"PostgreSQL collation '{name}' is not built into SQLite.",
            "Use COLLATE \"C\" (translated to BINARY) or write a handwritten SQLite query.");
    }

    private static string TranslateSqlValueFunction(SQLValueFunction sqlVal, SqliteTranslationContext context) =>
        sqlVal.Op switch
        {
            SQLValueFunctionOp.SvfopCurrentTimestamp => SqliteFunctionTranslator.SqliteNowExpression,
            SQLValueFunctionOp.SvfopCurrentDate => "date('now')",
            SQLValueFunctionOp.SvfopCurrentTime => "strftime('%H:%M:%f0000', 'now')",
            _ => Reject(context, $"SQL value function ({sqlVal.Op})", $"PostgreSQL value function '{sqlVal.Op}' is not supported in SQLite.",
                "Pass the value as a parameter or write a handwritten SQLite query."),
        };

    private static string Reject(SqliteTranslationContext context, string construct, string reason, string suggestion)
    {
        context.Fail(construct, reason, suggestion);
        return "NULL";
    }
}
