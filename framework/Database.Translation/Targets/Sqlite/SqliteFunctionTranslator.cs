using PgSqlParser;
using System.Collections.Frozen;

namespace Larasharp.Framework.Database.Targets.Sqlite;

/// <summary>Translates PostgreSQL function calls, aggregates, and window specifications to SQLite.</summary>
internal static class SqliteFunctionTranslator
{
    internal const string SqliteNowExpression = "strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')";
    internal const string SqliteUuidV4Expression =
        "(lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) "
        + "|| '-' || substr('89ab', abs(random()) % 4 + 1, 1) || substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6))))";

    private static readonly int[] FuncFields =
    [
        FuncCall.FuncnameFieldNumber, FuncCall.ArgsFieldNumber, FuncCall.AggOrderFieldNumber,
        FuncCall.AggFilterFieldNumber, FuncCall.OverFieldNumber, FuncCall.AggWithinGroupFieldNumber,
        FuncCall.AggStarFieldNumber, FuncCall.AggDistinctFieldNumber, FuncCall.FuncVariadicFieldNumber,
        FuncCall.FuncformatFieldNumber,
    ];

    private static readonly FrozenSet<string> DirectFunctions = new[]
    {
        "abs", "avg", "coalesce", "count", "floor", "length", "lower", "ltrim",
        "max", "min", "nullif", "replace", "round", "rtrim", "sign", "substr",
        "sum", "trim", "upper", "row_number", "rank", "dense_rank", "ntile",
        "lag", "lead", "first_value", "last_value", "nth_value", "cume_dist", "percent_rank",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, string> RenamedFunctions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["char_length"] = "length",
            ["character_length"] = "length",
            ["substring"] = "substr",
            ["strpos"] = "instr",
            ["ceil"] = "ceil",
            ["ceiling"] = "ceil",
            ["btrim"] = "trim",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenDictionary<string, Func<FuncCall, SqliteTranslationContext, string>> SpecialFunctions =
        new Dictionary<string, Func<FuncCall, SqliteTranslationContext, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["now"] = static (_, _) => SqliteNowExpression,
            ["current_timestamp"] = static (_, _) => SqliteNowExpression,
            ["clock_timestamp"] = static (_, _) => SqliteNowExpression,
            ["statement_timestamp"] = static (_, _) => SqliteNowExpression,
            ["gen_random_uuid"] = static (_, _) => SqliteUuidV4Expression,
            ["mod"] = static (c, ctx) => $"({SqliteExpressionTranslator.Translate(c.Args[0], ctx)} % {SqliteExpressionTranslator.Translate(c.Args[1], ctx)})",
            ["left"] = static (c, ctx) => $"substr({SqliteExpressionTranslator.Translate(c.Args[0], ctx)}, 1, {SqliteExpressionTranslator.Translate(c.Args[1], ctx)})",
            ["concat"] = TranslateConcat,
            ["string_agg"] = TranslateStringAgg,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    internal static string Translate(FuncCall call, SqliteTranslationContext context)
    {
        SqliteFieldGuard.EnsureOnlyHandledFields(call, FuncFields, context);
        context.RejectIf(call.AggWithinGroup, "WITHIN GROUP",
            "Ordered-set aggregates (WITHIN GROUP) are not supported in SQLite.",
            "Rewrite without WITHIN GROUP or write a handwritten SQLite query.");
        context.RejectIf(call.FuncVariadic, "VARIADIC",
            "VARIADIC function calls are not supported in SQLite.",
            "Pass arguments directly or write a handwritten SQLite query.");

        var name = SqliteIdentifierHelper.ExtractCatalogOrPublicName(
            call.Funcname, context, "function", "Use a standard SQL function or write a handwritten SQLite query.");
        if (string.IsNullOrEmpty(name))
            return "NULL";

        if (name.StartsWith("pg_advisory", StringComparison.OrdinalIgnoreCase))
        {
            context.Fail(name, "PostgreSQL advisory locks are not supported in SQLite.",
                "Remove the advisory lock, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
            return "NULL";
        }

        var baseCall = TranslateCoreCall(name, call, context);
        if (call.AggFilter is not null)
            baseCall = $"{baseCall} FILTER (WHERE {SqliteExpressionTranslator.Translate(call.AggFilter, context)})";
        if (call.Over is not null)
            baseCall = $"{baseCall} OVER {TranslateWindowDef(call.Over, context)}";
        return baseCall;
    }

    internal static string TranslateWindowDef(WindowDef window, SqliteTranslationContext context)
    {
        if (!string.IsNullOrEmpty(window.Name) && window.PartitionClause.Count == 0 && window.OrderClause.Count == 0 && window.FrameOptions == 0)
            return SqliteIdentifierHelper.QuoteIdentifier(window.Name);

        var parts = new List<string>();
        if (!string.IsNullOrEmpty(window.Refname))
            parts.Add(SqliteIdentifierHelper.QuoteIdentifier(window.Refname));
        if (window.PartitionClause.Count > 0)
            parts.Add($"PARTITION BY {string.Join(", ", window.PartitionClause.Select(n => SqliteExpressionTranslator.Translate(n, context)))}");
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

    private static string TranslateCoreCall(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (SpecialFunctions.TryGetValue(name, out var special))
            return special(call, context);
        if (RenamedFunctions.TryGetValue(name, out var renamed))
            return $"{renamed}({TranslateArgs(call, context)})";
        if (DirectFunctions.Contains(name))
            return TranslateDirect(name, call, context);

        context.Fail(
            $"function '{name}'",
            $"PostgreSQL function '{name}' is not in the supported SQLite translation set.",
            "Rewrite with portable SQL functions, skip with '-- +translate skip sqlite: <reason>', or write a handwritten SQLite query.");
        return "NULL";
    }

    private static string TranslateDirect(string name, FuncCall call, SqliteTranslationContext context)
    {
        if (call.AggStar)
            return $"{name.ToUpperInvariant()}(*)";
        var distinct = call.AggDistinct ? "DISTINCT " : string.Empty;
        var args = TranslateArgs(call, context);
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteSelectTranslator.TranslateSortClause(call.AggOrder, context)}"
            : string.Empty;
        return $"{name.ToUpperInvariant()}({distinct}{args}{order})";
    }

    private static string TranslateConcat(FuncCall call, SqliteTranslationContext context)
    {
        if (call.Args.Count == 0)
            return "''";
        var parts = call.Args.Select(arg => $"COALESCE(CAST({SqliteExpressionTranslator.Translate(arg, context)} AS TEXT), '')");
        return $"({string.Join(" || ", parts)})";
    }

    private static string TranslateStringAgg(FuncCall call, SqliteTranslationContext context)
    {
        context.RejectIf(call.AggDistinct, "string_agg(DISTINCT ...)",
            "SQLite group_concat(DISTINCT ...) does not accept a custom separator.",
            "Remove DISTINCT or write a handwritten SQLite query.");
        if (call.Args.Count != 2)
        {
            context.Fail("string_agg", "Expected 2 arguments to string_agg(value, delimiter).", "Pass value and delimiter arguments.");
            return "NULL";
        }
        var value = SqliteExpressionTranslator.Translate(call.Args[0], context);
        var delimiter = SqliteExpressionTranslator.Translate(call.Args[1], context);
        var order = call.AggOrder.Count > 0
            ? $" ORDER BY {SqliteSelectTranslator.TranslateSortClause(call.AggOrder, context)}"
            : string.Empty;
        return $"group_concat({value}, {delimiter}{order})";
    }

    private static string TranslateArgs(FuncCall call, SqliteTranslationContext context) =>
        string.Join(", ", call.Args.Select(arg => SqliteExpressionTranslator.Translate(arg, context)));
}
