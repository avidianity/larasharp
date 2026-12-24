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

    private static readonly FrozenSet<string> DirectFunctions = new[]
    {
        "abs", "avg", "count", "length", "lower", "ltrim",
        "max", "min", "replace", "rtrim", "sum", "trim", "upper",
        "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value",
        "last_value", "nth_value", "cume_dist", "percent_rank",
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
            ["floor"] = static (call, context) => TranslateRounding("floor", call, context),
            ["ceil"] = static (call, context) => TranslateRounding("ceil", call, context),
            ["ceiling"] = static (call, context) => TranslateRounding("ceil", call, context),
            ["sign"] = static (call, context) => TranslateRounding("sign", call, context),
            ["left"] = TranslateLeft,
            ["substr"] = TranslateSubstr,
            ["substring"] = TranslateSubstr,
            ["round"] = TranslateRound,
            ["concat"] = TranslateConcat,
            ["concat_ws"] = TranslateConcatWs,
            ["string_agg"] = TranslateStringAgg,
            ["date_trunc"] = SqliteTemporalFunctionHelper.TranslateDateTrunc,
            ["extract"] = SqliteTemporalFunctionHelper.RejectUncastExtract,
            ["to_char"] = SqliteTemporalFunctionHelper.TranslateToChar,
            ["timezone"] = SqliteTemporalFunctionHelper.TranslateTimezone,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static TranslatedExpr Translate(FuncCall call, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(call, context);
        context.RejectIf(call.AggWithinGroup, "WITHIN GROUP",
            "Ordered-set aggregates (WITHIN GROUP) are not supported in SQLite.",
            "Rewrite without WITHIN GROUP or write a handwritten SQLite query.");
        context.RejectIf(call.FuncVariadic, "VARIADIC",
            "VARIADIC function calls are not supported in SQLite.",
            "Pass arguments directly or write a handwritten SQLite query.");

        var name = SqliteIdentifierHelper.ExtractCatalogOrPublicName(
            call.Funcname, context, "function", "Use a standard SQL function or write a handwritten SQLite query.");
        if (string.IsNullOrEmpty(name))
            return new TranslatedExpr("NULL", SqlValueType.Unknown);

        if (name.StartsWith("pg_advisory", StringComparison.OrdinalIgnoreCase))
        {
            return context.FailExpr(name, "PostgreSQL advisory locks are not supported in SQLite.",
                "Remove the advisory lock, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        }

        var result = TranslateCoreCall(name, call, context);
        var sql = result.Sql;
        if (call.AggFilter is not null)
        {
            var filter = SqliteExpressionTranslator.TranslateCondition(call.AggFilter, "FILTER (WHERE ...)", context);
            sql = $"{sql} FILTER (WHERE {filter.Sql})";
        }
        if (call.Over is not null)
            sql = $"{sql} OVER {TranslateOver(call.Over, context)}";
        return result with { Sql = sql };
    }

    /// <summary>Translates the target of <c>OVER</c>: the bare name of a window, or a definition in parentheses.</summary>
    private static string TranslateOver(WindowDef window, SqliteTranslationContext context) =>
        string.IsNullOrEmpty(window.Name)
            ? TranslateWindowDefinition(window, context)
            : SqliteIdentifierHelper.QuoteIdentifier(window.Name);

    internal static string TranslateWindowDefinition(WindowDef window, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(window, context);
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(window.Refname))
            parts.Add(SqliteIdentifierHelper.QuoteIdentifier(window.Refname));
        if (window.PartitionClause.Count > 0)
            parts.Add($"PARTITION BY {string.Join(", ", window.PartitionClause.Select(n => SqliteExpressionTranslator.Translate(n, context).Sql))}");
        if (window.OrderClause.Count > 0)
            parts.Add($"ORDER BY {SqliteOrderByHelper.TranslateExpressionSort(window.OrderClause, context)}");
        if (SqliteWindowFrameHelper.TranslateFrameClause(window, context) is { } frame)
            parts.Add(frame);
        return $"({string.Join(' ', parts)})";
    }

    private static TranslatedExpr TranslateNow(FuncCall _, SqliteTranslationContext context)
    {
        if (context.InCheckConstraint)
        {
            return context.FailExpr("now() in CHECK constraint",
                "SQLite forbids non-deterministic date/time functions inside CHECK constraints.",
                "Validate current time in application code or remove the CHECK constraint.");
        }
        return new TranslatedExpr(SqliteNowExpression, SqlValueType.Timestamptz);
    }

    private static TranslatedExpr TranslateUuid(FuncCall _, SqliteTranslationContext context)
    {
        if (context.InCheckConstraint)
        {
            return context.FailExpr("gen_random_uuid() in CHECK constraint",
                "SQLite forbids non-deterministic random functions inside CHECK constraints.",
                "Remove gen_random_uuid() from the CHECK constraint.");
        }
        return new TranslatedExpr(SqliteUuidV4Expression, SqlValueType.Uuid);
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

        var args = call.Args.Select(a => SqliteExpressionTranslator.Translate(a, context)).ToArray();
        SqliteFunctionValidator.ValidateArgs(name, args, context);

        if (name is "lag" or "lead" && args.Length == 3)
        {
            var (_, unified) = SqliteTypeUnifier.Unify([args[0], args[2]], ConversionContext.Implicit, $"{name}()", context);
            args[0] = unified[0];
            args[2] = unified[1];
        }

        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var argsSql = string.Join(", ", args.Select(static a => a.Sql));
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteOrderByHelper.TranslateExpressionSort(call.AggOrder, context)}"
            : string.Empty;
        return new TranslatedExpr($"{name.ToUpperInvariant()}({distinct}{argsSql}{order})", SqliteFunctionValidator.InferReturnType(name, args));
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
        return new TranslatedExpr($"{renamed}({string.Join(", ", args.Select(static a => a.Sql))})", retType);
    }

    /// <summary>PostgreSQL floor(), ceil() and sign() return double precision for integers and numeric for numeric.</summary>
    private static TranslatedExpr TranslateRounding(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count != 1)
            return FailUnsupportedFunction(name, context);
        var arg = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureNumericArg(name, arg, context);
        var sql = $"{name}({arg.Sql})";
        return arg.Type switch
        {
            SqlValueType.IntegralNumeric when name != "sign" => arg,
            SqlValueType.IntegralNumeric => new TranslatedExpr(sql, SqlValueType.IntegralNumeric),
            SqlValueType.IntegerAverage => new TranslatedExpr(SqliteRuntimeGuard.IntegerInDoubleRange(arg.Sql, sql), SqlValueType.IntegralNumeric),
            SqlValueType.Numeric or SqlValueType.DecimalLiteral => new TranslatedExpr($"CAST({sql} AS REAL)", SqlValueType.Numeric),
            SqlValueType.ParameterNumeric => new TranslatedExpr(sql, SqlValueType.ParameterNumeric),
            _ when arg.IsParameter => context.FailExpr($"{name}(@p)",
                $"The result type of {name}() depends on the bound .NET type.",
                "Cast the parameter, for example @p::double precision."),
            _ => new TranslatedExpr($"CAST({sql} AS REAL)", SqlValueType.Double),
        };
    }

    private static TranslatedExpr TranslateMod(FuncCall call, SqliteTranslationContext context)
    {
        var a = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var b = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!SqliteTypeRules.IsInteger(a.Type) || !SqliteTypeRules.IsInteger(b.Type))
            return context.FailExpr("mod()", "SQLite % only matches PostgreSQL mod() on integer operands.", "Use integer operands, or cast an untyped parameter (@p::int).");
        return new TranslatedExpr($"({a.Sql} % {b.Sql})", SqliteTypeRules.PromoteNumeric(a.Type, b.Type));
    }

    private static TranslatedExpr TranslateLeft(FuncCall call, SqliteTranslationContext context)
    {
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

    private static TranslatedExpr TranslateRound(FuncCall call, SqliteTranslationContext context) =>
        context.FailExpr("round()",
            "PostgreSQL round() uses half-to-even for double precision and half-away-from-zero for numeric, and accepts negative scales, which differs from SQLite round().",
            "Round in application code or write a handwritten SQLite query.");

    private static TranslatedExpr TranslateConcat(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 0)
            return new TranslatedExpr("''", SqlValueType.Text, StringLiteral: string.Empty);
        var parts = new List<string>(call.Args.Count);
        foreach (var argNode in call.Args)
        {
            var arg = SqliteExpressionTranslator.Translate(argNode, context);
            SqliteTypeRules.EnsureConcatOperand(arg.Type, "concat()", context);
            parts.Add($"COALESCE(CAST({arg.Sql} AS TEXT), '')");
        }
        return new TranslatedExpr($"({string.Join(" || ", parts)})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateConcatWs(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 0)
            return context.FailExpr("concat_ws()", "concat_ws() requires at least a separator argument.", "Pass a separator and values to concat_ws().");
        var sep = SqliteExpressionTranslator.Translate(call.Args[0], context);
        SqliteFunctionValidator.EnsureTextArg("concat_ws", sep, context);
        var rendered = new List<string>(call.Args.Count) { sep.Sql };
        for (var i = 1; i < call.Args.Count; i++)
        {
            var arg = SqliteExpressionTranslator.Translate(call.Args[i], context);
            SqliteTypeRules.EnsureConcatOperand(arg.Type, "concat_ws()", context);
            rendered.Add(arg.Sql);
        }
        return new TranslatedExpr($"concat_ws({string.Join(", ", rendered)})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateStringAgg(FuncCall call, SqliteTranslationContext context)
    {
        context.RejectIf(call.AggDistinct, "string_agg(DISTINCT ...)",
            "SQLite group_concat(DISTINCT ...) does not accept a custom separator.",
            "Remove DISTINCT or write a handwritten SQLite query.");
        if (call.Args.Count != 2)
            return context.FailExpr("string_agg", "Expected 2 arguments to string_agg(value, delimiter).", "Pass value and delimiter arguments.");
        var value = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var delimiter = SqliteExpressionTranslator.Translate(call.Args[1], context);
        SqliteFunctionValidator.EnsureTextArg("string_agg", value, context);
        SqliteFunctionValidator.EnsureTextArg("string_agg", delimiter, context);
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteOrderByHelper.TranslateExpressionSort(call.AggOrder, context)}"
            : string.Empty;
        return new TranslatedExpr($"group_concat({value.Sql}, {delimiter.Sql}{order})", SqlValueType.Text);
    }

    private static TranslatedExpr FailUnsupportedFunction(string name, SqliteTranslationContext context) =>
        context.FailExpr(
            $"function '{name}'",
            $"PostgreSQL function '{name}' is not in the supported SQLite translation set.",
            "Rewrite with portable SQL functions, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
}
