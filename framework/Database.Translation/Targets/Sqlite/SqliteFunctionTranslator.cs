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
        "abs", "avg", "coalesce", "count", "floor", "length", "lower", "ltrim",
        "max", "min", "nullif", "replace", "rtrim", "sign", "sum", "trim", "upper",
        "row_number", "rank", "dense_rank", "ntile", "lag", "lead", "first_value",
        "last_value", "nth_value", "cume_dist", "percent_rank",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> RenamedFunctions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["char_length"] = "length",
            ["character_length"] = "length",
            ["strpos"] = "instr",
            ["ceil"] = "ceil",
            ["ceiling"] = "ceil",
            ["btrim"] = "trim",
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
            context.Fail(name, "PostgreSQL advisory locks are not supported in SQLite.",
                "Remove the advisory lock, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
            return new TranslatedExpr("NULL", SqlValueType.Unknown);
        }

        var result = TranslateCoreCall(name, call, context);
        var sql = result.Sql;
        if (call.AggFilter is not null)
            sql = $"{sql} FILTER (WHERE {SqliteExpressionTranslator.Translate(call.AggFilter, context).Sql})";
        if (call.Over is not null)
            sql = $"{sql} OVER {TranslateWindowDef(call.Over, context)}";
        return result with { Sql = sql };
    }

    internal static string TranslateWindowDef(WindowDef window, SqliteTranslationContext context)
    {
        SqliteFieldGuard.Verify(window, context);
        if (!string.IsNullOrEmpty(window.Name)
            && string.IsNullOrEmpty(window.Refname)
            && window.PartitionClause.Count == 0
            && window.OrderClause.Count == 0)
        {
            return SqliteIdentifierHelper.QuoteIdentifier(window.Name);
        }

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(window.Refname))
            parts.Add(SqliteIdentifierHelper.QuoteIdentifier(window.Refname));
        if (window.PartitionClause.Count > 0)
            parts.Add($"PARTITION BY {string.Join(", ", window.PartitionClause.Select(n => SqliteExpressionTranslator.Translate(n, context).Sql))}");
        if (window.OrderClause.Count > 0)
            parts.Add($"ORDER BY {SqliteSelectTranslator.TranslateSortClause(window.OrderClause, context)}");
        if ((window.FrameOptions & 1) != 0)
        {
            context.Fail("window frame clause",
                "Custom window frame clauses require explicit SQLite frame translation.",
                "Use default window frames or write a handwritten SQLite query.");
        }
        return $"({string.Join(' ', parts)})";
    }

    private static readonly FrozenDictionary<string, SqlValueType> FixedReturnTypes =
        new Dictionary<string, SqlValueType>(StringComparer.OrdinalIgnoreCase)
        {
            ["count"] = SqlValueType.BigInt,
            ["row_number"] = SqlValueType.BigInt,
            ["rank"] = SqlValueType.BigInt,
            ["dense_rank"] = SqlValueType.BigInt,
            ["length"] = SqlValueType.Integer,
            ["sign"] = SqlValueType.Integer,
            ["ntile"] = SqlValueType.Integer,
            ["avg"] = SqlValueType.Double,
            ["cume_dist"] = SqlValueType.Double,
            ["percent_rank"] = SqlValueType.Double,
            ["lower"] = SqlValueType.Text,
            ["upper"] = SqlValueType.Text,
            ["trim"] = SqlValueType.Text,
            ["ltrim"] = SqlValueType.Text,
            ["rtrim"] = SqlValueType.Text,
            ["replace"] = SqlValueType.Text,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<FuncCall, SqliteTranslationContext, TranslatedExpr>> SpecialHandlers =
        new Dictionary<string, Func<FuncCall, SqliteTranslationContext, TranslatedExpr>>(StringComparer.OrdinalIgnoreCase)
        {
            ["now"] = static (_, _) => new(SqliteNowExpression, SqlValueType.Timestamptz),
            ["current_timestamp"] = static (_, _) => new(SqliteNowExpression, SqlValueType.Timestamptz),
            ["clock_timestamp"] = static (_, _) => new(SqliteNowExpression, SqlValueType.Timestamptz),
            ["statement_timestamp"] = static (_, _) => new(SqliteNowExpression, SqlValueType.Timestamptz),
            ["gen_random_uuid"] = static (_, _) => new(SqliteUuidV4Expression, SqlValueType.Uuid),
            ["mod"] = TranslateMod,
            ["left"] = TranslateLeft,
            ["substr"] = TranslateSubstr,
            ["substring"] = TranslateSubstr,
            ["round"] = TranslateRound,
            ["concat"] = TranslateConcat,
            ["string_agg"] = TranslateStringAgg,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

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
        ValidateDirectArgs(name, args, context);

        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var argsSql = string.Join(", ", args.Select(static a => a.Sql));
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteSelectTranslator.TranslateSortClause(call.AggOrder, context)}"
            : string.Empty;
        return new TranslatedExpr($"{name.ToUpperInvariant()}({distinct}{argsSql}{order})", InferDirectReturnType(name, args));
    }

    private static void ValidateDirectArgs(string name, TranslatedExpr[] args, SqliteTranslationContext context)
    {
        if (name is "lower" or "upper" && args.Length > 0 && args[0].StringLiteral is { } lit && !SqliteTypeRules.IsAsciiOnly(lit))
        {
            context.Fail($"{name}() on non-ASCII literal",
                $"SQLite {name}() only folds ASCII letters and differs from PostgreSQL Unicode case folding.",
                "Normalize non-ASCII text in application code.");
        }
        if (name is "min" or "max" && args.Length > 0)
            SqliteTypeRules.EnsureOrderable(args[0].Type, $"{name}()", context);
    }

    private static SqlValueType InferDirectReturnType(string name, TranslatedExpr[] args)
    {
        if (FixedReturnTypes.TryGetValue(name, out var fixedType))
            return fixedType;
        if (string.Equals(name, "sum", StringComparison.OrdinalIgnoreCase))
            return args.Length > 0 && SqliteTypeRules.IsInteger(args[0].Type) ? SqlValueType.BigInt : (args.Length > 0 ? args[0].Type : SqlValueType.Double);
        return args.Length > 0 ? args[0].Type : SqlValueType.Unknown;
    }

    private static TranslatedExpr TranslateRenamed(string renamed, FuncCall call, SqliteTranslationContext context)
    {
        var args = call.Args.Select(a => SqliteExpressionTranslator.Translate(a, context)).ToArray();
        var retType = renamed switch
        {
            "length" or "instr" => SqlValueType.Integer,
            "trim" => SqlValueType.Text,
            "ceil" => args.Length > 0 ? args[0].Type : SqlValueType.Double,
            _ => SqlValueType.Unknown,
        };
        return new TranslatedExpr($"{renamed}({string.Join(", ", args.Select(static a => a.Sql))})", retType);
    }

    private static TranslatedExpr TranslateMod(FuncCall call, SqliteTranslationContext context)
    {
        var a = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var b = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!SqliteTypeRules.IsInteger(a.Type) || !SqliteTypeRules.IsInteger(b.Type))
        {
            context.Fail("mod()", "SQLite % only matches PostgreSQL mod() on integer operands.", "Use integer operands.");
            return new TranslatedExpr("NULL", SqlValueType.Unknown);
        }
        return new TranslatedExpr($"({a.Sql} % {b.Sql})", SqliteTypeRules.PromoteNumeric(a.Type, b.Type));
    }

    private static TranslatedExpr TranslateLeft(FuncCall call, SqliteTranslationContext context)
    {
        var str = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var count = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (count.IntLiteral is null or < 0)
        {
            context.Fail("left(s, n)",
                "SQLite substr(s, 1, n) differs from PostgreSQL left(s, n) when n is negative or dynamic.",
                "Pass a non-negative integer literal for n or compute in application code.");
            return new TranslatedExpr("NULL", SqlValueType.Text);
        }
        return new TranslatedExpr($"substr({str.Sql}, 1, {count.Sql})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateSubstr(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count is < 2 or > 3)
            return FailUnsupportedFunction("substring", context);

        var str = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var start = SqliteExpressionTranslator.Translate(call.Args[1], context);
        if (!SqliteTypeRules.IsInteger(start.Type) || start.IntLiteral is null or < 1)
        {
            context.Fail("substr/substring",
                "Only substr(text, start[, len]) with a positive integer literal start >= 1 (and non-negative length) matches SQLite substr(). Regex substring(s FROM pattern) and start <= 0 are not supported.",
                "Use a positive literal start >= 1 or write a handwritten SQLite query.");
            return new TranslatedExpr("NULL", SqlValueType.Text);
        }
        if (call.Args.Count == 2)
            return new TranslatedExpr($"substr({str.Sql}, {start.Sql})", SqlValueType.Text);

        var len = SqliteExpressionTranslator.Translate(call.Args[2], context);
        if (len.IntLiteral is null or < 0)
        {
            context.Fail("substr/substring",
                "substr/substring length must be a non-negative integer literal to match PostgreSQL semantics.",
                "Pass a non-negative integer literal length.");
            return new TranslatedExpr("NULL", SqlValueType.Text);
        }
        return new TranslatedExpr($"substr({str.Sql}, {start.Sql}, {len.Sql})", SqlValueType.Text);
    }

    private static TranslatedExpr TranslateRound(FuncCall call, SqliteTranslationContext context)
    {
        context.Fail("round()",
            "PostgreSQL round() uses half-to-even for double precision and half-away-from-zero for numeric, and accepts negative scales, which differs from SQLite round().",
            "Round in application code or write a handwritten SQLite query.");
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }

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

    private static TranslatedExpr TranslateStringAgg(FuncCall call, SqliteTranslationContext context)
    {
        context.RejectIf(call.AggDistinct, "string_agg(DISTINCT ...)",
            "SQLite group_concat(DISTINCT ...) does not accept a custom separator.",
            "Remove DISTINCT or write a handwritten SQLite query.");
        if (call.Args.Count != 2)
        {
            context.Fail("string_agg", "Expected 2 arguments to string_agg(value, delimiter).", "Pass value and delimiter arguments.");
            return new TranslatedExpr("NULL", SqlValueType.Text);
        }
        var value = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var delimiter = SqliteExpressionTranslator.Translate(call.Args[1], context);
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteSelectTranslator.TranslateSortClause(call.AggOrder, context)}"
            : string.Empty;
        return new TranslatedExpr($"group_concat({value.Sql}, {delimiter.Sql}{order})", SqlValueType.Text);
    }

    private static TranslatedExpr FailUnsupportedFunction(string name, SqliteTranslationContext context)
    {
        context.Fail(
            $"function '{name}'",
            $"PostgreSQL function '{name}' is not in the supported SQLite translation set.",
            "Rewrite with portable SQL functions, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        return new TranslatedExpr("NULL", SqlValueType.Unknown);
    }
}
