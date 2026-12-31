using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL function calls, aggregates, and window specifications to typed SQLite expressions.</summary>
internal static class SqliteFunctionTranslator
{
    internal const string SqliteNowExpression = "strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')";
    internal const string SqliteUuidV4Expression =
        "(lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) "
        + "|| '-' || substr('89ab', abs(random()) % 4 + 1, 1) || substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6))))";

    internal static readonly SqlFragment Now = SqlFragment.Of(SqliteNowExpression).WithFacts(SqlFacts.Stable);
    private static readonly SqlFragment RandomUuid = SqlFragment.Of(SqliteUuidV4Expression).WithFacts(SqlFacts.Volatile);

    private static readonly FrozenSet<string> DirectFunctions = new[]
    {
        "abs", "avg", "count", "length", "lower", "ltrim",
        "max", "min", "replace", "rtrim", "sum", "trim", "upper",
        "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value",
        "last_value", "nth_value", "cume_dist", "percent_rank",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> AggregateFunctions = new[]
    {
        "avg", "bool_and", "bool_or", "count", "every", "max", "min", "string_agg", "sum",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> RenamedFunctions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["char_length"] = "length",
            ["character_length"] = "length",
            ["position"] = "instr",
            ["strpos"] = "instr",
            ["btrim"] = "trim",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<FuncCall, SqliteTranslationContext, TranslatedExpr>> SpecialHandlers =
        new Dictionary<string, Func<FuncCall, SqliteTranslationContext, TranslatedExpr>>(StringComparer.OrdinalIgnoreCase)
        {
            ["now"] = TranslateNow,
            ["clock_timestamp"] = TranslateNow,
            ["statement_timestamp"] = TranslateNow,
            ["gen_random_uuid"] = TranslateUuid,
            ["mod"] = TranslateMod,
            ["floor"] = static (call, context) => SqliteRoundTranslator.TranslateWhole("floor", call, context),
            ["ceil"] = static (call, context) => SqliteRoundTranslator.TranslateWhole("ceil", call, context),
            ["ceiling"] = static (call, context) => SqliteRoundTranslator.TranslateWhole("ceil", call, context),
            ["sign"] = static (call, context) => SqliteRoundTranslator.TranslateWhole("sign", call, context),
            ["left"] = TranslateLeft,
            ["substr"] = TranslateSubstr,
            ["substring"] = TranslateSubstr,
            ["round"] = SqliteRoundTranslator.Translate,
            ["concat"] = TranslateConcat,
            ["concat_ws"] = TranslateConcatWs,
            ["string_agg"] = SqliteAggregateTranslator.TranslateStringAgg,
            ["bool_or"] = static (call, context) => SqliteAggregateTranslator.TranslateBoolean("max", "bool_or", call, context),
            ["bool_and"] = static (call, context) => SqliteAggregateTranslator.TranslateBoolean("min", "bool_and", call, context),
            ["every"] = static (call, context) => SqliteAggregateTranslator.TranslateBoolean("min", "every", call, context),
            ["starts_with"] = TranslateStartsWith,
            ["date_trunc"] = SqliteTemporalFunctions.TranslateDateTrunc,
            ["extract"] = SqliteTemporalFunctions.RejectUncastExtract,
            ["to_char"] = SqliteTemporalFunctions.TranslateToChar,
            ["timezone"] = SqliteTemporalFunctions.TranslateTimezone,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static TranslatedExpr Translate(FuncCall call, SqliteTranslationContext context)
    {
        VerifyCall(call, context);
        var name = SqliteQualifiedNames.ExtractCatalogOrPublicName(
            call.Funcname, context, "function", "Use a standard SQL function or write a handwritten SQLite query.");
        if (string.IsNullOrEmpty(name))
            return TranslatedExpr.Refused;

        if (name.StartsWith("pg_advisory", StringComparison.OrdinalIgnoreCase))
        {
            return context.FailExpr(name, "PostgreSQL advisory locks are not supported in SQLite.",
                "Remove the advisory lock, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        }

        return AggregateFunctions.Contains(name) || call.Over is not null
            ? context.Scope.NonzeroColumns.OutsideBranches(() => TranslateSetCall(name, call, context))
            : TranslateCoreCall(name, call, context);
    }

    /// <summary>Translates an aggregate or window function.</summary>
    private static TranslatedExpr TranslateSetCall(string name, FuncCall call, SqliteTranslationContext context)
    {
        call = SqliteGuardedWindow.Prepare(name, call, context);
        var suffix = SqliteWindowTranslator.TranslateAggregateSuffix(call, context);
        if (string.Equals(name, "sum", StringComparison.OrdinalIgnoreCase) && call.Args.Count == 1)
        {
            var argument = SqliteScaledConversion.KeepWrittenScale(SqliteExpressionTranslator.Translate(call.Args[0], context));
            if (SqliteScaledNumeric.IsScaled(argument.Type))
                return SqliteScaledAggregateTranslator.Sum(call, argument, suffix);
        }
        if (SqliteLazyWindow.TryTranslate(name, call, suffix, context) is { } lazy)
            return lazy with { Sql = DescribeWindow(lazy.Sql) };
        var result = TranslateCoreCall(name, call, context);
        SqlFragment sql = $"{result.Sql}{suffix}";
        return result with { Sql = AggregateFunctions.Contains(name) ? DescribeAggregate(sql, call) : DescribeWindow(sql) };
    }

    private static SqlFragment DescribeWindow(SqlFragment sql) => sql.WithFacts(SqlFacts.ReadsRow | SqlFacts.Window);

    /// <summary>Both databases compute the arguments of an aggregate for each row, so a failure there does not depend on the reader of the result.</summary>
    internal static SqlFragment DescribeAggregate(SqlFragment sql, FuncCall call) =>
        call.Over is null
            ? sql.WithoutFacts(SqlFacts.Failure).WithFacts(SqlFacts.ReadsRow | SqlFacts.Aggregate).AsAggregateCall()
            : DescribeWindow(sql.WithoutFacts(SqlFacts.Failure));

    internal static void VerifyCall(FuncCall call, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(call, context);
        context.RejectIf(call.AggWithinGroup, "WITHIN GROUP",
            "Ordered-set aggregates (WITHIN GROUP) are not supported in SQLite.",
            "Rewrite without WITHIN GROUP or write a handwritten SQLite query.");
        context.RejectIf(call.FuncVariadic, "VARIADIC",
            "VARIADIC function calls are not supported in SQLite.",
            "Pass arguments directly or write a handwritten SQLite query.");
    }

    private static TranslatedExpr TranslateNow(FuncCall _, SqliteTranslationContext context)
    {
        if (context.InCheckConstraint)
        {
            return context.FailExpr("now() in CHECK constraint",
                "SQLite forbids non-deterministic date/time functions inside CHECK constraints.",
                "Validate current time in application code or remove the CHECK constraint.");
        }
        return new TranslatedExpr(Now, SqlValueType.Timestamptz);
    }

    private static TranslatedExpr TranslateUuid(FuncCall _, SqliteTranslationContext context)
    {
        if (context.InCheckConstraint)
        {
            return context.FailExpr("gen_random_uuid() in CHECK constraint",
                "SQLite forbids non-deterministic random functions inside CHECK constraints.",
                "Remove gen_random_uuid() from the CHECK constraint.");
        }
        return new TranslatedExpr(RandomUuid, SqlValueType.Uuid);
    }

    private static TranslatedExpr TranslateCoreCall(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (SpecialHandlers.TryGetValue(name, out var handler))
            return handler(call, context);
        if (RenamedFunctions.TryGetValue(name, out var renamed))
            return TranslateRenamed(renamed, call, context);
        if (DirectFunctions.Contains(name))
            return TranslateDirect(name, call, context);
        return FailUnsupportedFunction(name, context);
    }

    private static TranslatedExpr TranslateDirect(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.AggStar)
            return new TranslatedExpr($"{name.ToUpperInvariant()}(*)", SqlValueType.BigInt);

        var args = TranslateArguments(name, call, context);
        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var argsSql = SqlFragment.Join(", ", args.Select(static a => a.Sql));
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteOrderBy.TranslateExpressionSort(call.AggOrder, context)}"
            : SqlFragment.Empty;
        return new TranslatedExpr($"{name.ToUpperInvariant()}({distinct}{argsSql}{order})", SqliteFunctionValidator.InferReturnType(name, args));
    }

    internal static TranslatedExpr[] TranslateArguments(string name, FuncCall call, SqliteTranslationContext context)
    {
        var args = call.Args.Select(a => SqliteExpressionTranslator.Translate(a, context)).ToArray();
        SqliteFunctionValidator.ValidateArgs(name, args, context);

        if (name is "lag" or "lead" && args.Length == 3)
        {
            var (_, unified) = SqliteTypeUnifier.Unify([args[0], args[2]], ConversionContext.Implicit, $"{name}()", context);
            args[0] = unified[0];
            args[2] = unified[1];
        }
        return args;
    }

    private static TranslatedExpr TranslateRenamed(string renamed, FuncCall call, SqliteTranslationContext context)
    {
        var args = call.Args.Select(a => SqliteExpressionTranslator.Translate(a, context)).ToArray();
        SqliteFunctionValidator.ValidateArgs(renamed, args, context);
        var retType = renamed switch
        {
            "length" or "instr" => SqlValueType.Integer,
            "trim" => SqlValueType.Text,
            _ => SqlValueType.Unknown,
        };
        return new TranslatedExpr($"{renamed}({SqlFragment.Join(", ", args.Select(static a => a.Sql))})", retType);
    }

    private static TranslatedExpr TranslateMod(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 2)
            return FailUnsupportedFunction("mod", context);
        var a = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var b = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!SqliteTypeRules.IsInteger(a.Type) || !SqliteTypeRules.IsInteger(b.Type))
            return context.FailExpr("mod()", "SQLite % only matches PostgreSQL mod() on integer operands.", "Use integer operands, or cast an untyped parameter (@p::int).");
        SqliteDivisor.RejectConstantZero(call.Args[0], call.Args[1], b, context);
        return new TranslatedExpr($"({a.Sql} % {SqliteDivisor.Check(a, call.Args[1], b, context)})", SqliteTypeRules.PromoteNumeric(a.Type, b.Type), NotNullSql: SqliteRuntimeGuard.BothNotNull(a, b));
    }

    private static TranslatedExpr TranslateLeft(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 2)
            return FailUnsupportedFunction("left", context);
        var str = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureTextArg("left", str, context);
        var count = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (count.IntLiteral is null or < 0)
        {
            return context.FailExpr("left(s, n)",
                "SQLite substr(s, 1, n) differs from PostgreSQL left(s, n) when n is negative or dynamic.",
                "Pass a non-negative integer literal for n or compute in application code.");
        }
        return new TranslatedExpr($"substr({str.Sql}, 1, {count.Sql})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateSubstr(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count is < 2 or > 3)
            return FailUnsupportedFunction("substring", context);

        var str = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureTextArg("substr", str, context);
        var start = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!SqliteTypeRules.IsInteger(start.Type) || start.IntLiteral is null or < 1)
        {
            return context.FailExpr("substr/substring",
                "Only substr(text, start[, len]) with a positive integer literal start >= 1 (and non-negative length) matches SQLite substr(). Regex substring(s FROM pattern) and start <= 0 are not supported.",
                "Use a positive literal start >= 1 or write a handwritten SQLite query.");
        }
        if (call.Args.Count == 2)
            return new TranslatedExpr($"substr({str.Sql}, {start.Sql})", SqlValueType.Text);

        var len = SqliteExpressionTranslator.Translate(call.Args[2], context);
        if (len.IntLiteral is null or < 0)
        {
            return context.FailExpr("substr/substring",
                "substr/substring length must be a non-negative integer literal to match PostgreSQL semantics.",
                "Pass a non-negative integer literal length.");
        }
        return new TranslatedExpr($"substr({str.Sql}, {start.Sql}, {len.Sql})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateConcat(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 0)
            return new TranslatedExpr("''", SqlValueType.Text, StringLiteral: string.Empty);
        var parts = new List<SqlFragment>(call.Args.Count);
        foreach (var argNode in call.Args)
        {
            var arg = SqliteExpressionTranslator.Translate(argNode, context);
            SqliteTypeRules.EnsureConcatOperand(arg.Type, "concat()", context);
            parts.Add($"COALESCE(CAST({arg.Sql} AS TEXT), '')");
        }
        return new TranslatedExpr($"({SqlFragment.Join(" || ", parts)})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateConcatWs(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 0)
            return context.FailExpr("concat_ws()", "concat_ws() requires at least a separator argument.", "Pass a separator and values to concat_ws().");
        var sep = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureTextArg("concat_ws", sep, context);
        if (call.Args.Count == 1)
            return new TranslatedExpr($"concat_ws({sep.Sql}, NULL)", SqlValueType.Text);
        var rendered = new List<SqlFragment>(call.Args.Count) { sep.Sql };
        for (var i = 1; i < call.Args.Count; i++)
        {
            var arg = SqliteExpressionTranslator.Translate(call.Args[i], context);
            SqliteTypeRules.EnsureConcatOperand(arg.Type, "concat_ws()", context);
            rendered.Add(arg.Sql);
        }
        return new TranslatedExpr($"concat_ws({SqlFragment.Join(", ", rendered)})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateStartsWith(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 2)
            return FailUnsupportedFunction("starts_with", context);
        var text = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var prefix = SqliteExpressionTranslator.Translate(call.Args[1], context);
        SqliteFunctionValidator.EnsureTextArg("starts_with", text, context);
        SqliteFunctionValidator.EnsureTextArg("starts_with", prefix, context);
        return new TranslatedExpr($"(substr({text.Sql}, 1, length({prefix.Sql})) = {prefix.Sql})", SqlValueType.Boolean);
    }

    internal static TranslatedExpr FailUnsupportedFunction(string name, SqliteTranslationContext context) =>
        context.FailExpr(
            $"function '{name}'",
            $"PostgreSQL function '{name}' is not in the supported SQLite translation set.",
            "Rewrite with portable SQL functions, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
}
