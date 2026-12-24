using PgSqlParser;
using System.Collections.Frozen;
using System.Globalization;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL expression AST nodes into typed SQLite expressions with fail-closed validation.</summary>
internal static class SqliteExpressionTranslator
{
    private static readonly FrozenDictionary<Type, Func<object, SqliteTranslationContext, TranslatedExpr>> NodeHandlers =
        new Dictionary<Type, Func<object, SqliteTranslationContext, TranslatedExpr>>
        {
            [typeof(A_Const)] = static (n, c) => TranslateConst((A_Const)n, c),
            [typeof(ColumnRef)] = static (n, c) => TranslateColumnRef((ColumnRef)n, c),
            [typeof(ParamRef)] = static (n, c) => TranslateParamRef((ParamRef)n, c),
            [typeof(FuncCall)] = static (n, c) => SqliteFunctionTranslator.Translate((FuncCall)n, c),
            [typeof(TypeCast)] = static (n, c) => SqliteCastTranslator.Translate((TypeCast)n, c),
            [typeof(SQLValueFunction)] = static (n, c) => TranslateSqlValueFunction((SQLValueFunction)n, c),
            [typeof(CollateClause)] = static (n, c) => TranslateCollate((CollateClause)n, c),
            [typeof(A_Expr)] = static (n, c) => SqliteOperatorTranslator.Translate((A_Expr)n, c),
            [typeof(BoolExpr)] = static (n, c) => TranslateBoolExpr((BoolExpr)n, c),
            [typeof(NullTest)] = static (n, c) => TranslateNullTest((NullTest)n, c),
            [typeof(BooleanTest)] = static (n, c) => TranslateBooleanTest((BooleanTest)n, c),
            [typeof(CoalesceExpr)] = static (n, c) => TranslateCoalesce((CoalesceExpr)n, c),
            [typeof(MinMaxExpr)] = static (n, c) => TranslateMinMax((MinMaxExpr)n, c),
            [typeof(CaseExpr)] = static (n, c) => TranslateCaseExpr((CaseExpr)n, c),
            [typeof(SubLink)] = static (n, c) => TranslateSubLink((SubLink)n, c),
            [typeof(SetToDefault)] = static (_, c) => Reject(c, "DEFAULT expression", "DEFAULT keyword in this expression is not supported in SQLite.", "Omit the column or supply an explicit value."),
            [typeof(RowExpr)] = static (n, c) => TranslateRowExpr((RowExpr)n, c),
        }.ToFrozenDictionary();

    internal static TranslatedExpr Translate(Node? node, SqliteTranslationContext context)
    {
        if (node is null)
            return new TranslatedExpr("NULL", SqlValueType.Null);

        var unwrapped = node.Unwrap();
        if (unwrapped is not null && NodeHandlers.TryGetValue(unwrapped.GetType(), out var handler))
            return handler(unwrapped, context);

        return Reject(context, unwrapped?.GetType().Name ?? "unknown expression",
            $"Unsupported PostgreSQL expression node '{unwrapped?.GetType().Name ?? "null"}'.",
            "Rewrite using standard SQL expressions or write a handwritten SQLite query.");
    }

    private static TranslatedExpr TranslateRowExpr(RowExpr row, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(row, context);
        return new TranslatedExpr($"({string.Join(", ", row.Args.Select(a => Translate(a, context).Sql))})", SqlValueType.Unknown);
    }

    private static TranslatedExpr TranslateConst(A_Const constant, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(constant, context);
        if (constant.Isnull)
            return new TranslatedExpr("NULL", SqlValueType.Null);
        return constant.ValCase switch
        {
            A_Const.ValOneofCase.Ival => new TranslatedExpr(
                constant.Ival.Ival.ToString(CultureInfo.InvariantCulture),
                SqlValueType.Integer,
                IntLiteral: constant.Ival.Ival,
                IsNegativeLiteral: constant.Ival.Ival < 0),
            A_Const.ValOneofCase.Fval => new TranslatedExpr(constant.Fval.Fval, SqlValueType.DecimalLiteral),
            A_Const.ValOneofCase.Sval => new TranslatedExpr(
                SqliteIdentifierHelper.QuoteStringLiteral(constant.Sval.Sval),
                SqlValueType.Text,
                StringLiteral: constant.Sval.Sval),
            A_Const.ValOneofCase.Boolval => new TranslatedExpr(
                constant.Boolval.Boolval ? "1" : "0",
                SqlValueType.Boolean,
                IntLiteral: constant.Boolval.Boolval ? 1 : 0),
            _ => Reject(context, $"constant ({constant.ValCase})", "Unsupported PostgreSQL constant literal.", "Use a standard integer, real, string, boolean, or NULL literal."),
        };
    }

    private static TranslatedExpr TranslateColumnRef(ColumnRef columnRef, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(columnRef, context);
        var parts = FormatColumnParts(columnRef, context);
        var rawNames = columnRef.Fields.Select(static f => f.String?.Sval).ToArray();
        if (parts.Length == 3 && rawNames[0] is { } schema)
        {
            SqliteIdentifierHelper.TranslateSchema(schema, context);
            var t = rawNames[1] is not null && rawNames[2] is not null
                ? context.Scope.ResolveColumn(rawNames[1], rawNames[2]!)
                : SqlValueType.Unknown;
            return new TranslatedExpr($"{parts[1]}.{parts[2]}", t);
        }

        var resolved = parts.Length switch
        {
            1 when rawNames[0] is not null => context.Scope.ResolveColumn(null, rawNames[0]!),
            2 when rawNames[0] is not null && rawNames[1] is not null => context.Scope.ResolveColumn(rawNames[0], rawNames[1]!),
            _ => SqlValueType.Unknown,
        };
        return new TranslatedExpr(string.Join('.', parts), resolved);
    }

    private static string[] FormatColumnParts(ColumnRef columnRef, SqliteTranslationContext context)
    {
        var parts = new string[columnRef.Fields.Count];
        for (var i = 0; i < columnRef.Fields.Count; i++)
        {
            parts[i] = columnRef.Fields[i].Unwrap() switch
            {
                PgSqlParser.String str => SqliteIdentifierHelper.QuoteIdentifier(str.Sval),
                A_Star => "*",
                _ => Reject(context, "column reference", "Unsupported column reference segment.", "Use plain column identifiers.").Sql,
            };
        }
        return parts;
    }

    private static TranslatedExpr TranslateParamRef(ParamRef paramRef, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(paramRef, context);
        if (context.NamedParameters.TryGetValue(paramRef.Number, out var named))
            return new TranslatedExpr(named, SqlValueType.Unknown, IsParameter: true);
        if (paramRef.Number <= 0)
            return Reject(context, "parameter", "Invalid parameter reference.", "Use @name or $1 parameters.");
        return new TranslatedExpr($"@p{(paramRef.Number - 1).ToString(CultureInfo.InvariantCulture)}", SqlValueType.Unknown, IsParameter: true);
    }

    private static TranslatedExpr TranslateBoolExpr(BoolExpr boolExpr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(boolExpr, context);
        var sql = boolExpr.Boolop switch
        {
            BoolExprType.AndExpr => $"({string.Join(" AND ", boolExpr.Args.Select(a => Translate(a, context).Sql))})",
            BoolExprType.OrExpr => $"({string.Join(" OR ", boolExpr.Args.Select(a => Translate(a, context).Sql))})",
            _ => $"(NOT {Translate(boolExpr.Args[0], context).Sql})",
        };
        return new TranslatedExpr(sql, SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateNullTest(NullTest nullTest, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(nullTest, context);
        context.RejectIf(nullTest.Argisrow || nullTest.Arg.RowExpr is not null,
            "row IS NULL", "Row-value NULL tests are not supported in SQLite.", "Test individual columns for NULL.");
        var arg = Translate(nullTest.Arg, context).Sql;
        var sql = nullTest.Nulltesttype == NullTestType.IsNull ? $"({arg} IS NULL)" : $"({arg} IS NOT NULL)";
        return new TranslatedExpr(sql, SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateBooleanTest(BooleanTest boolTest, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(boolTest, context);
        var arg = Translate(boolTest.Arg, context).Sql;
        var sql = boolTest.Booltesttype switch
        {
            BoolTestType.IsTrue => $"({arg} IS 1)",
            BoolTestType.IsNotTrue => $"({arg} IS NOT 1)",
            BoolTestType.IsFalse => $"({arg} IS 0)",
            BoolTestType.IsNotFalse => $"({arg} IS NOT 0)",
            BoolTestType.IsUnknown => $"({arg} IS NULL)",
            _ => $"({arg} IS NOT NULL)",
        };
        return new TranslatedExpr(sql, SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateCoalesce(CoalesceExpr coalesce, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(coalesce, context);
        var args = coalesce.Args.Select(a => Translate(a, context)).ToArray();
        return new TranslatedExpr($"COALESCE({string.Join(", ", args.Select(static a => a.Sql))})", InferCommonType(args));
    }

    private static TranslatedExpr TranslateMinMax(MinMaxExpr minMax, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(minMax, context);
        var fn = minMax.Op == MinMaxOp.IsGreatest ? "MAX" : "MIN";
        var args = minMax.Args.Select(a => Translate(a, context)).ToArray();
        foreach (var arg in args)
            SqliteTypeRules.EnsureOrderable(arg.Type, minMax.Op == MinMaxOp.IsGreatest ? "GREATEST" : "LEAST", context);
        var branches = string.Join(" UNION ALL ", args.Select(static a => $"SELECT {a.Sql} AS _v"));
        return new TranslatedExpr($"(SELECT {fn}(_v) FROM ({branches}))", InferCommonType(args));
    }

    private static TranslatedExpr TranslateCaseExpr(CaseExpr caseExpr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(caseExpr, context);
        var parts = new List<string> { "CASE" };
        TranslatedExpr? switchArg = caseExpr.Arg is not null ? Translate(caseExpr.Arg, context) : null;
        if (switchArg.HasValue)
            parts.Add(switchArg.Value.Sql);

        var resultTypes = new List<TranslatedExpr>();
        foreach (var whenNode in caseExpr.Args)
            AppendCaseWhen(whenNode.CaseWhen, switchArg, parts, resultTypes, context);
        if (caseExpr.Defresult is not null)
        {
            var def = Translate(caseExpr.Defresult, context);
            resultTypes.Add(def);
            parts.Add($"ELSE {def.Sql}");
        }
        parts.Add("END");
        return new TranslatedExpr($"({string.Join(' ', parts)})", InferCommonType(resultTypes));
    }

    private static void AppendCaseWhen(
        CaseWhen when,
        TranslatedExpr? switchArg,
        List<string> parts,
        List<TranslatedExpr> resultTypes,
        SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(when, context);
        var whenExpr = Translate(when.Expr, context);
        if (switchArg.HasValue)
        {
            var (_, right) = SqliteOperatorTranslator.CoerceComparisonPair(switchArg.Value, whenExpr, context);
            whenExpr = right;
            SqliteTypeRules.EnsureEqualityComparable(
                switchArg.Value.IsParameter ? whenExpr.Type : switchArg.Value.Type,
                whenExpr.IsParameter ? switchArg.Value.Type : whenExpr.Type,
                context);
        }
        var res = Translate(when.Result, context);
        resultTypes.Add(res);
        parts.Add($"WHEN {whenExpr.Sql} THEN {res.Sql}");
    }

    private static TranslatedExpr TranslateSubLink(SubLink subLink, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(subLink, context);
        var (inner, outputTypes) = SqliteSelectTranslator.TranslateWithOutputTypes(subLink.Subselect.SelectStmt, context);
        var subType = outputTypes.Count > 0 ? outputTypes[0].Type : SqlValueType.Unknown;
        return subLink.SubLinkType switch
        {
            SubLinkType.ExprSublink => new TranslatedExpr($"({inner})", subType),
            SubLinkType.ExistsSublink => new TranslatedExpr($"EXISTS ({inner})", SqlValueType.Boolean),
            SubLinkType.AnySublink when subLink.OperName.Count == 0 => TranslateSubLinkIn(subLink.Testexpr, inner, subType, context),
            _ => Reject(context, $"subquery ({subLink.SubLinkType})",
                $"Subquery kind '{subLink.SubLinkType}' is not supported in SQLite.",
                "Use scalar subqueries, IN (SELECT ...), or EXISTS (SELECT ...)."),
        };
    }

    private static TranslatedExpr TranslateSubLinkIn(Node testExpr, string innerSql, SqlValueType subType, SqliteTranslationContext context)
    {
        var lhs = Translate(testExpr, context);
        var lhsType = lhs.IsParameter ? subType : lhs.Type;
        if (lhs.StringLiteral is not null && SqliteLiteralConverter.TryConvertStringLiteral(lhs.StringLiteral, subType, context, out var conv))
        {
            lhs = conv;
            lhsType = conv.Type;
        }
        SqliteTypeRules.EnsureEqualityComparable(lhsType, subType, context);
        return new TranslatedExpr($"({lhs.Sql} IN ({innerSql}))", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateCollate(CollateClause collate, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(collate, context);
        var name = SqliteIdentifierHelper.ExtractPlainName(collate.Collname, context, "COLLATE");
        var arg = Translate(collate.Arg, context);
        if (string.Equals(name, "C", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "POSIX", StringComparison.OrdinalIgnoreCase))
            return new TranslatedExpr($"({arg.Sql} COLLATE BINARY)", SqlValueType.BinaryText, StringLiteral: arg.StringLiteral);
        return Reject(context, $"COLLATE \"{name}\"", $"PostgreSQL collation '{name}' is not built into SQLite.",
            "Use COLLATE \"C\" (translated to BINARY) or write a handwritten SQLite query.");
    }

    private static TranslatedExpr TranslateSqlValueFunction(SQLValueFunction sqlVal, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(sqlVal, context);
        return sqlVal.Op switch
        {
            SQLValueFunctionOp.SvfopCurrentTimestamp => new TranslatedExpr(SqliteFunctionTranslator.SqliteNowExpression, SqlValueType.Timestamptz),
            SQLValueFunctionOp.SvfopCurrentDate => new TranslatedExpr("date('now')", SqlValueType.Date),
            SQLValueFunctionOp.SvfopCurrentTime => new TranslatedExpr("strftime('%H:%M:%f0000', 'now')", SqlValueType.Time),
            _ => Reject(context, $"SQL value function ({sqlVal.Op})", $"PostgreSQL value function '{sqlVal.Op}' is not supported in SQLite.",
                "Pass the value as a parameter or write a handwritten SQLite query."),
        };
    }

    private static SqlValueType InferCommonType(IReadOnlyList<TranslatedExpr> exprs)
    {
        var current = SqlValueType.Null;
        foreach (var e in exprs)
        {
            if (e.Type == SqlValueType.Null)
                continue;
            if (current == SqlValueType.Null)
                current = e.Type;
            else if (SqliteTypeRules.IsNumeric(current) && SqliteTypeRules.IsNumeric(e.Type))
                current = SqliteTypeRules.PromoteNumeric(current, e.Type);
            else if (current != e.Type)
                return SqlValueType.Unknown;
        }
        return current;
    }

    private static TranslatedExpr Reject(SqliteTranslationContext context, string construct, string reason, string suggestion)
    {
        context.Fail(construct, reason, suggestion);
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }
}
