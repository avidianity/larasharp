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
            [typeof(SetToDefault)] = static (_, c) => c.FailExpr("DEFAULT expression", "DEFAULT keyword in this expression is not supported in SQLite.", "Omit the column or supply an explicit value."),
            [typeof(RowExpr)] = static (n, c) => TranslateRowExpr((RowExpr)n, c),
        }.ToFrozenDictionary();

    internal static TranslatedExpr TranslateCondition(Node node, string construct, SqliteTranslationContext context)
    {
        var previous = context.InConditionContext;
        context.InConditionContext = true;
        try { var expr = Translate(node, context); SqliteTypeRules.EnsureBooleanCondition(expr, construct, context); return expr; }
        finally { context.InConditionContext = previous; }
    }

    internal static TranslatedExpr Translate(Node? node, SqliteTranslationContext context)
    {
        if (node is null)
            return new TranslatedExpr("NULL", SqlValueType.Null);
        var unwrapped = node.Unwrap();
        if (unwrapped is null || !NodeHandlers.TryGetValue(unwrapped.GetType(), out var handler))
        {
            return context.FailExpr(unwrapped?.GetType().Name ?? "unknown expression",
                $"Unsupported PostgreSQL expression node '{unwrapped?.GetType().Name ?? "null"}'.",
                "Rewrite using standard SQL expressions or write a handwritten SQLite query.");
        }
        if (unwrapped is BoolExpr or A_Expr)
            return handler(unwrapped, context);
        var prev = context.InConditionContext;
        context.InConditionContext = false;
        try { return handler(unwrapped, context); }
        finally { context.InConditionContext = prev; }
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
                IsNegativeLiteral: constant.Ival.Ival < 0,
                IsSimpleRepeatable: true),
            A_Const.ValOneofCase.Fval => TranslateFloatOrBigIntConst(constant.Fval.Fval),
            A_Const.ValOneofCase.Sval => new TranslatedExpr(
                SqliteIdentifierHelper.QuoteStringLiteral(constant.Sval.Sval),
                SqlValueType.Text,
                StringLiteral: constant.Sval.Sval,
                IsSimpleRepeatable: true),
            A_Const.ValOneofCase.Boolval => new TranslatedExpr(
                constant.Boolval.Boolval ? "1" : "0",
                SqlValueType.Boolean,
                IntLiteral: constant.Boolval.Boolval ? 1 : 0,
                IsSimpleRepeatable: true),
            _ => context.FailExpr($"constant ({constant.ValCase})", "Unsupported PostgreSQL constant literal.", "Use a standard integer, real, string, boolean, or NULL literal."),
        };
    }

    private static TranslatedExpr TranslateFloatOrBigIntConst(string raw) =>
        long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var bigVal)
            ? new TranslatedExpr(raw, SqlValueType.BigInt, IntLiteral: bigVal, IsNegativeLiteral: bigVal < 0, IsSimpleRepeatable: true)
            : new TranslatedExpr(raw, SqlValueType.DecimalLiteral, IsSimpleRepeatable: true);

    private static TranslatedExpr TranslateColumnRef(ColumnRef columnRef, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(columnRef, context);
        var parts = FormatColumnParts(columnRef, context);
        var rawNames = columnRef.Fields.Select(static f => f.String?.Sval).ToArray();
        if (parts.Length == 3 && rawNames[0] is { } schema)
        {
            SqliteIdentifierHelper.TranslateSchema(schema, context);
            parts = parts[1..];
            rawNames = rawNames[1..];
        }
        if (parts.Length > 2 || Array.Exists(rawNames, static n => n is null))
            return new TranslatedExpr(string.Join('.', parts), SqlValueType.Unknown, IsSimpleRepeatable: true);

        var name = rawNames[^1]!;
        var resolved = context.Scope.ResolveColumn(parts.Length == 2 ? rawNames[0] : null, name);
        if (resolved.ConflictingName is { } conflict)
        {
            return context.FailExpr($"column reference '{string.Join('.', rawNames)}'",
                $"SQLite ignores case and prefers names of the inner query, so it can read '{conflict}' where PostgreSQL reads another column or fails.",
                "Qualify the column with its table alias, and use names that differ by more than case.");
        }
        return new TranslatedExpr(string.Join('.', parts), resolved.Type, IsSimpleRepeatable: true);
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
                _ => context.FailExpr("column reference", "Unsupported column reference segment.", "Use plain column identifiers.").Sql,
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
            return context.FailExpr("parameter", "Invalid parameter reference.", "Use @name or $1 parameters.");
        return new TranslatedExpr($"@p{(paramRef.Number - 1).ToString(CultureInfo.InvariantCulture)}", SqlValueType.Unknown, IsParameter: true);
    }

    private static TranslatedExpr TranslateBoolExpr(BoolExpr boolExpr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(boolExpr, context);
        var args = boolExpr.Args.Select(a =>
            SqliteConversionTable.Convert(Translate(a, context), SqlValueType.Boolean, ConversionContext.Implicit, "boolean expression", context).Sql);
        var sql = boolExpr.Boolop switch
        {
            BoolExprType.AndExpr => $"({string.Join(" AND ", args)})",
            BoolExprType.OrExpr => $"({string.Join(" OR ", args)})",
            _ => $"(NOT {args.First()})",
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
        var arg = SqliteConversionTable.Convert(
            Translate(boolTest.Arg, context), SqlValueType.Boolean, ConversionContext.Implicit, "boolean test", context).Sql;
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
        var raw = coalesce.Args.Select(a => Translate(a, context)).ToArray();
        var (commonType, unified) = SqliteTypeUnifier.Unify(raw, ConversionContext.Implicit, "COALESCE", context);
        return new TranslatedExpr($"COALESCE({string.Join(", ", unified.Select(static a => a.Sql))})", commonType);
    }

    private static TranslatedExpr TranslateMinMax(MinMaxExpr minMax, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(minMax, context);
        var opName = minMax.Op == MinMaxOp.IsGreatest ? "GREATEST" : "LEAST";
        var fn = minMax.Op == MinMaxOp.IsGreatest ? "MAX" : "MIN";
        var raw = minMax.Args.Select(a => Translate(a, context)).ToArray();
        var (commonType, unified) = SqliteTypeUnifier.Unify(raw, ConversionContext.Implicit, opName, context);
        if (commonType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureOrderable(commonType, opName, context);
        var branches = string.Join(" UNION ALL ", unified.Select(static a => $"SELECT {a.Sql} AS _v"));
        return new TranslatedExpr($"(SELECT {fn}(_v) FROM ({branches}))", commonType);
    }

    private static TranslatedExpr TranslateCaseExpr(CaseExpr caseExpr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(caseExpr, context);
        var whenNodes = caseExpr.Args.Select(static w => w.CaseWhen).ToArray();
        foreach (var when in whenNodes)
            SqliteFieldGuard.Verify(when, context);

        var (switchSql, whenSqls) = TranslateCaseConditions(caseExpr.Arg, whenNodes, context);
        var rawResults = new List<TranslatedExpr>(whenNodes.Length + 1);
        foreach (var when in whenNodes)
            rawResults.Add(Translate(when.Result, context));
        if (caseExpr.Defresult is not null)
            rawResults.Add(Translate(caseExpr.Defresult, context));

        var (commonType, unifiedResults) = SqliteTypeUnifier.Unify(rawResults, ConversionContext.Implicit, "CASE", context);
        var parts = new List<string> { "CASE" };
        if (switchSql is not null)
            parts.Add(switchSql);
        for (var i = 0; i < whenSqls.Length; i++)
            parts.Add($"WHEN {whenSqls[i]} THEN {unifiedResults[i].Sql}");
        if (caseExpr.Defresult is not null)
            parts.Add($"ELSE {unifiedResults[^1].Sql}");
        parts.Add("END");
        return new TranslatedExpr($"({string.Join(' ', parts)})", commonType);
    }

    private static (string? SwitchSql, string[] WhenSqls) TranslateCaseConditions(
        Node? switchNode,
        CaseWhen[] whenNodes,
        SqliteTranslationContext context)
    {
        if (switchNode is null)
        {
            var boolWhens = new string[whenNodes.Length];
            for (var i = 0; i < whenNodes.Length; i++)
            {
                var cond = Translate(whenNodes[i].Expr, context);
                boolWhens[i] = SqliteConversionTable.Convert(cond, SqlValueType.Boolean, ConversionContext.Implicit, "CASE WHEN", context).Sql;
            }
            return (null, boolWhens);
        }

        var all = new TranslatedExpr[whenNodes.Length + 1];
        all[0] = Translate(switchNode, context);
        for (var i = 0; i < whenNodes.Length; i++)
            all[i + 1] = Translate(whenNodes[i].Expr, context);

        var (common, unified) = SqliteTypeUnifier.Unify(all, ConversionContext.Comparison, "CASE", context);
        if (common != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(common, context);

        var whenSqls = new string[whenNodes.Length];
        for (var i = 0; i < whenNodes.Length; i++)
            whenSqls[i] = unified[i + 1].Sql;
        return (unified[0].Sql, whenSqls);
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
            _ => context.FailExpr($"subquery ({subLink.SubLinkType})",
                $"Subquery kind '{subLink.SubLinkType}' is not supported in SQLite.",
                "Use scalar subqueries, IN (SELECT ...), or EXISTS (SELECT ...)."),
        };
    }

    private static TranslatedExpr TranslateSubLinkIn(Node testExpr, string innerSql, SqlValueType subType, SqliteTranslationContext context)
    {
        var lhs = Translate(testExpr, context);
        if (lhs.IsParameter && subType == SqlValueType.Date)
        {
            return context.FailExpr("IN (subquery)",
                "Comparing an untyped parameter with a date subquery depends on the bound .NET type.",
                "Cast the parameter, for example @p::date.");
        }
        var convertedLhs = SqliteConversionTable.Convert(lhs, subType, ConversionContext.Comparison, "IN (subquery)", context);
        if (subType != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(subType, context);
        return new TranslatedExpr($"({convertedLhs.Sql} IN ({innerSql}))", SqlValueType.Boolean);
    }

    private static TranslatedExpr TranslateCollate(CollateClause collate, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(collate, context);
        var name = SqliteIdentifierHelper.ExtractPlainName(collate.Collname, context, "COLLATE");
        var arg = Translate(collate.Arg, context);
        if (string.Equals(name, "C", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "POSIX", StringComparison.OrdinalIgnoreCase))
            return new TranslatedExpr($"({arg.Sql} COLLATE BINARY)", SqlValueType.BinaryText, StringLiteral: arg.StringLiteral);
        return context.FailExpr($"COLLATE \"{name}\"", $"PostgreSQL collation '{name}' is not built into SQLite.",
            "Use COLLATE \"C\" (translated to BINARY) or write a handwritten SQLite query.");
    }

    private static TranslatedExpr TranslateSqlValueFunction(SQLValueFunction sqlVal, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(sqlVal, context);
        if (context.InCheckConstraint)
        {
            return context.FailExpr($"non-deterministic '{sqlVal.Op}' in CHECK",
                "SQLite forbids non-deterministic date/time functions inside CHECK constraints.",
                "Validate current time in application code or remove the CHECK constraint.");
        }
        return sqlVal.Op switch
        {
            SQLValueFunctionOp.SvfopCurrentTimestamp => new TranslatedExpr(SqliteFunctionTranslator.SqliteNowExpression, SqlValueType.Timestamptz),
            SQLValueFunctionOp.SvfopCurrentDate => new TranslatedExpr("date('now')", SqlValueType.Date),
            SQLValueFunctionOp.SvfopCurrentTime => new TranslatedExpr("strftime('%H:%M:%f0000', 'now')", SqlValueType.Time),
            _ => context.FailExpr($"SQL value function ({sqlVal.Op})", $"PostgreSQL value function '{sqlVal.Op}' is not supported in SQLite.",
                "Pass the value as a parameter or write a handwritten SQLite query."),
        };
    }
}
