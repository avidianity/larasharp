using Larasharp.Framework.Validation.Contracts;
using Larasharp.Framework.Validation.Rules;
using System.Globalization;

namespace Larasharp.Framework.Validation;

/// <summary>Parses structured options for <c>email:</c>, <c>dimensions:</c>, <c>exists:</c>, and <c>unique:</c> string rules.</summary>
internal static class RuleOptionParser
{
    private static readonly HashSet<string> ValidEmailModes = new(
        ["rfc", "strict", "filter", "filter_unicode", "dns", "spoof"],
        StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, Action<DimensionsRule, int>> PixelSetters = new(StringComparer.Ordinal)
    {
        ["width"] = static (d, p) => d.Width(p),
        ["height"] = static (d, p) => d.Height(p),
        ["min_width"] = static (d, p) => d.MinWidth(p),
        ["max_width"] = static (d, p) => d.MaxWidth(p),
        ["min_height"] = static (d, p) => d.MinHeight(p),
        ["max_height"] = static (d, p) => d.MaxHeight(p),
    };

    public static (bool Strict, bool AsciiFilter, bool FilterUnicode, bool ValidateDns, bool SpoofCheck) ParseEmailModes(
        NamedRule rule,
        string fieldKey)
    {
        var strict = false;
        var asciiFilter = false;
        var filterUnicode = false;
        var validateDns = false;
        var spoofCheck = false;
        foreach (var arg in rule.Arguments)
        {
            var mode = arg?.ToString()?.Trim() ?? string.Empty;
            if (mode.Length == 0) continue;
            if (!ValidEmailModes.Contains(mode))
                throw new ArgumentException($"Rule 'email' on field '{fieldKey}' has unknown mode '{mode}'.");

            strict |= mode.Equals("strict", StringComparison.OrdinalIgnoreCase);
            asciiFilter |= mode.Equals("filter", StringComparison.OrdinalIgnoreCase);
            filterUnicode |= mode.Equals("filter_unicode", StringComparison.OrdinalIgnoreCase);
            validateDns |= mode.Equals("dns", StringComparison.OrdinalIgnoreCase);
            spoofCheck |= mode.Equals("spoof", StringComparison.OrdinalIgnoreCase);
        }

        return (strict, asciiFilter, filterUnicode, validateDns, spoofCheck);
    }

    public static (string Table, string Column, object? IgnoreValue, string? IgnoreColumn, IReadOnlyList<DatabaseRuleClause> Clauses) ParseDatabaseRule(
        NamedRule rule,
        string fieldKey,
        bool isUnique)
    {
        var table = DatabaseRule<ExistsRule>.ValidateTableName(
            RuleArgumentValidator.ParseRequiredString(rule, 0, fieldKey), "table");
        var rawCol = OptionalArg(rule, 1);
        var column = rawCol is null || rawCol.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            ? DefaultColumnName(fieldKey)
            : DatabaseRule<ExistsRule>.ValidateColumnName(rawCol, "column");

        if (!isUnique)
        {
            return (table, column, null, null, ParseExtraClauses(rule, startIndex: 2, fieldKey));
        }

        var rawExcept = OptionalArg(rule, 2);
        object? ignoreValue = rawExcept is null || rawExcept.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            ? null
            : rawExcept;
        var rawIdCol = OptionalArg(rule, 3);
        var ignoreColumn = ignoreValue is null
            ? null
            : rawIdCol is null || rawIdCol.Equals("NULL", StringComparison.OrdinalIgnoreCase)
                ? "id"
                : DatabaseRule<ExistsRule>.ValidateColumnName(rawIdCol, "idColumn");

        return (table, column, ignoreValue, ignoreColumn, ParseExtraClauses(rule, startIndex: 4, fieldKey));
    }

    public static string DefaultColumnName(string fieldKey)
    {
        var segments = fieldKey.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            var segment = segments[i];
            if (segment != "*" && !IsNumericIndex(segment))
            {
                return DatabaseRule<ExistsRule>.ValidateColumnName(segment, "column");
            }
        }

        throw new ArgumentException($"Cannot infer SQL column name from field '{fieldKey}'.");
    }

    public static DimensionsRule ParseDimensions(NamedRule rule, string fieldKey)
    {
        if (rule.Arguments.Count == 0)
        {
            throw new ArgumentException($"Rule 'dimensions' on field '{fieldKey}' requires at least one constraint.");
        }

        var dims = new DimensionsRule();
        foreach (var arg in rule.Arguments)
        {
            ApplyDimensionPair(dims, arg?.ToString() ?? string.Empty, fieldKey);
        }

        return dims;
    }

    private static string? OptionalArg(NamedRule rule, int index)
    {
        if (rule.Arguments.Count <= index) return null;
        var text = rule.Arguments[index]?.ToString()?.Trim();
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    private static bool IsNumericIndex(string segment) =>
        segment.Length > 0 && segment.All(char.IsAsciiDigit);

    private static DatabaseRuleClause[] ParseExtraClauses(NamedRule rule, int startIndex, string fieldKey)
    {
        var remaining = rule.Arguments.Count - startIndex;
        if (remaining <= 0)
        {
            return [];
        }

        if (remaining % 2 != 0)
        {
            throw new ArgumentException($"Rule '{rule.Name}' on field '{fieldKey}' requires extra conditions as column,value pairs.");
        }

        var clauses = new DatabaseRuleClause[remaining / 2];
        for (var i = 0; i < clauses.Length; i++)
        {
            var col = DatabaseRule<ExistsRule>.ValidateColumnName(
                RuleArgumentValidator.ParseRequiredString(rule, startIndex + (i * 2), fieldKey), "column");
            var val = rule.Arguments[startIndex + (i * 2) + 1]?.ToString()?.Trim() ?? string.Empty;
            clauses[i] = BuildExtraClause(col, val);
        }

        return clauses;
    }

    private static DatabaseRuleClause BuildExtraClause(string column, string value) =>
        value.Equals("NULL", StringComparison.OrdinalIgnoreCase)
            ? new DatabaseRuleClause(DatabaseRuleClauseKind.IsNull, column)
            : value.Equals("NOT_NULL", StringComparison.OrdinalIgnoreCase)
                ? new DatabaseRuleClause(DatabaseRuleClauseKind.IsNotNull, column)
                : value.StartsWith('!', StringComparison.Ordinal)
                    ? new DatabaseRuleClause(DatabaseRuleClauseKind.NotEquals, column, value[1..])
                    : new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, column, value);

    private static void ApplyDimensionPair(DimensionsRule dims, string pair, string fieldKey)
    {
        var eq = pair.IndexOf('=', StringComparison.Ordinal);
        if (eq <= 0 || eq == pair.Length - 1)
        {
            throw new ArgumentException($"Rule 'dimensions' on field '{fieldKey}' has invalid constraint '{pair}'.");
        }

        var key = pair[..eq].Trim();
        var raw = pair[(eq + 1)..].Trim();
        if (key == "ratio")
        {
            dims.Ratio(ParseRatio(raw, fieldKey));
            return;
        }

        if (!PixelSetters.TryGetValue(key, out var setter))
        {
            throw new ArgumentException($"Rule 'dimensions' on field '{fieldKey}' has unknown constraint '{key}'.");
        }

        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pixels) || pixels <= 0)
        {
            throw new ArgumentException($"Rule 'dimensions' on field '{fieldKey}' has invalid pixel value '{raw}' for '{key}'.");
        }

        setter(dims, pixels);
    }

    private static double ParseRatio(string raw, string fieldKey)
    {
        var slash = raw.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0 && slash < raw.Length - 1
            && double.TryParse(raw[..slash], NumberStyles.Float, CultureInfo.InvariantCulture, out var num)
            && double.TryParse(raw[(slash + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var den)
            && den > 0)
        {
            return num / den;
        }

        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var ratio) && double.IsFinite(ratio) && ratio > 0)
        {
            return ratio;
        }

        throw new ArgumentException($"Rule 'dimensions' on field '{fieldKey}' has invalid ratio '{raw}'.");
    }
}
