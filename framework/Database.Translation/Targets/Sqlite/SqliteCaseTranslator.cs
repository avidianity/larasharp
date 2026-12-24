using PgSqlParser;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL <c>CASE</c> expressions with a common type for the conditions and for the results.</summary>
internal static class SqliteCaseTranslator
{
    internal static TranslatedExpr Translate(CaseExpr caseExpr, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(caseExpr, context);
        var whenNodes = caseExpr.Args.Select(static w => w.CaseWhen).ToArray();
        foreach (var when in whenNodes)
            SqliteFieldGuard.Verify(when, context);

        var (switchSql, whenSqls) = TranslateConditions(caseExpr.Arg, whenNodes, context);
        var rawResults = new List<TranslatedExpr>(whenNodes.Length + 1);
        for (var i = 0; i < whenNodes.Length; i++)
            rawResults.Add(TranslateBranch(caseExpr, i, whenNodes[i].Result, context));
        if (caseExpr.Defresult is not null)
            rawResults.Add(TranslateBranch(caseExpr, whenNodes.Length, caseExpr.Defresult, context));

        var (commonType, unifiedResults) = SqliteTypeUnifier.Unify(rawResults, ConversionContext.Implicit, "CASE", context);
        var parts = new List<SqlFragment> { "CASE" };
        if (switchSql is not null)
            parts.Add(switchSql);
        for (var i = 0; i < whenSqls.Length; i++)
            parts.Add($"WHEN {whenSqls[i]} THEN {unifiedResults[i].Sql}");
        if (caseExpr.Defresult is not null)
            parts.Add($"ELSE {unifiedResults[^1].Sql}");
        parts.Add("END");
        return new TranslatedExpr($"({SqlFragment.Join(" ", parts)})", commonType);
    }

    /// <summary>Translates a result, which runs only when the conditions before its own one do not hold.</summary>
    private static TranslatedExpr TranslateBranch(CaseExpr caseExpr, int index, Node node, SqliteTranslationContext context) =>
        context.Scope.NonzeroColumns.InBranch(
            caseExpr.Arg is null ? caseExpr.Args.Take(index + 1).Select((w, i) => (w.CaseWhen.Expr, i == index)) : [],
            () => SqliteExpressionTranslator.Translate(node, context));

    private static (SqlFragment? SwitchSql, SqlFragment[] WhenSqls) TranslateConditions(
        Node? switchNode,
        CaseWhen[] whenNodes,
        SqliteTranslationContext context)
    {
        if (switchNode is null)
        {
            var boolWhens = new SqlFragment[whenNodes.Length];
            for (var i = 0; i < whenNodes.Length; i++)
            {
                var cond = SqliteExpressionTranslator.Translate(whenNodes[i].Expr, context);
                boolWhens[i] = SqliteConversionTable.Convert(cond, SqlValueType.Boolean, ConversionContext.Implicit, "CASE WHEN", context).Sql;
            }
            return (null, boolWhens);
        }

        var all = new TranslatedExpr[whenNodes.Length + 1];
        all[0] = SqliteExpressionTranslator.Translate(switchNode, context);
        for (var i = 0; i < whenNodes.Length; i++)
            all[i + 1] = SqliteExpressionTranslator.Translate(whenNodes[i].Expr, context);

        var (common, unified) = SqliteTypeUnifier.Unify(all, ConversionContext.Comparison, "CASE", context);
        if (common != SqlValueType.Unknown)
            SqliteTypeRules.EnsureEqualityAllowed(common, context);

        var whenSqls = new SqlFragment[whenNodes.Length];
        for (var i = 0; i < whenNodes.Length; i++)
            whenSqls[i] = unified[i + 1].Sql;
        return (unified[0].Sql, whenSqls);
    }
}
